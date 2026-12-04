using System.IdentityModel.Tokens.Jwt;
using System.Reflection;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using UChat.Application.Messages;
using UChat.Domain.Entities;
using UChat.Domain.Enums;
using UChat.Infrastructure.Data;
using UChat.Infrastructure.Repositories;
using UChat.Server.Controllers;
using UChat.Server.Hubs;
using UChat.Server.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace UChat.Database.Tests;

public class SignalRHubAndEventDeliveryTests
{
    [Fact]
    public void ChatHub_Requires_Authorization()
    {
        var authorizeAttr = typeof(ChatHub).GetCustomAttribute<AuthorizeAttribute>(inherit: true);
        Assert.NotNull(authorizeAttr);
    }

    [Fact]
    public async Task ChatHub_OnConnectedAsync_SubscribesOnlyToUsersOwnConversations()
    {
        var ct = TestContext.Current.CancellationToken;
        var (db, connection) = TestDbContextFactory.CreateInMemoryDbContext();
        await using var _ = connection;
        await using var __ = db;

        var alice = new User("acc_alice", "alice", "Alice", "hash");
        var chat1 = new Conversation(ConversationType.Direct);
        var chat2 = new Conversation(ConversationType.Group, "Dev Chat");
        var foreignChat = new Conversation(ConversationType.Group, "Secret Chat");

        db.Users.Add(alice);
        db.Conversations.AddRange(chat1, chat2, foreignChat);
        db.Members.AddRange(
            new ConversationMember(chat1.ConversationId, alice.AccountId, MemberRole.Member),
            new ConversationMember(chat2.ConversationId, alice.AccountId, MemberRole.Owner));
        await db.SaveChangesAsync(ct);

        var fakeGroups = new FakeGroupManager();
        using var hub = CreateHub(
            db,
            groups: fakeGroups,
            callerContext: new FakeHubCallerContext("conn-alice-1", "acc_alice"));

        await hub.OnConnectedAsync();

        var group = Assert.Single(fakeGroups.AddedGroups);
        Assert.Equal("conn-alice-1", group.ConnectionId);
        Assert.Equal("account:acc_alice", group.GroupName);
    }

    [Fact]
    public async Task ChatHub_OnConnectedAsync_WithoutSubClaim_DoesNotThrowOrSubscribeToAnyGroups()
    {
        var (db, connection) = TestDbContextFactory.CreateInMemoryDbContext();
        await using var _ = connection;
        await using var __ = db;

        var fakeGroups = new FakeGroupManager();
        using var hub = CreateHub(
            db,
            groups: fakeGroups,
            callerContext: new FakeHubCallerContext("conn-anon", accountId: null));

        await hub.OnConnectedAsync();

        Assert.Empty(fakeGroups.AddedGroups);
    }

    [Fact]
    public async Task ChatHub_OnDisconnectedAsync_Handles_Graceful_And_Abrupt_Disconnects()
    {
        var (db, connection) = TestDbContextFactory.CreateInMemoryDbContext();
        await using var _ = connection;
        await using var __ = db;

        using var hub = CreateHub(
            db,
            callerContext: new FakeHubCallerContext("conn-drop", "acc_alice"));

        await hub.OnDisconnectedAsync(null);
        await hub.OnDisconnectedAsync(new IOException("Client network connection lost"));
    }

    [Fact]
    public async Task CreateDirect_And_CreateGroup_Publish_SignalR_Events_To_Members()
    {
        var ct = TestContext.Current.CancellationToken;
        var (db, connection) = TestDbContextFactory.CreateInMemoryDbContext();
        await using var _ = connection;
        await using var __ = db;

        db.Users.AddRange(
            new User("acc_alice", "alice", "Alice", "hash1"),
            new User("acc_bob", "bob", "Bob", "hash2"),
            new User("acc_charlie", "charlie", "Charlie", "hash3"));
        await db.SaveChangesAsync(ct);

        var fakeHubContext = new FakeHubContext();
        var publisher = new ChatEventPublisher(fakeHubContext);

        var controller = new ConversationsController(db, publisher)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(
                        new ClaimsIdentity([new Claim(JwtRegisteredClaimNames.Sub, "acc_alice")], "Test"))
                }
            }
        };

        // 1. Створення особистого чату
        var directResult = await controller.CreateDirect(new("bob"), ct);
        Assert.Equal(StatusCodes.Status201Created, Assert.IsType<ObjectResult>(directResult).StatusCode);
        Assert.Contains(fakeHubContext.FakeClients.SentMessages, m => m.Target.Contains("acc_bob"));

        fakeHubContext.FakeClients.SentMessages.Clear();

        // 2. Створення групового чату
        var groupResult = await controller.CreateGroup(new("Project X", new[] { "bob", "charlie" }), ct);
        Assert.Equal(StatusCodes.Status201Created, Assert.IsType<ObjectResult>(groupResult).StatusCode);
        Assert.Contains(fakeHubContext.FakeClients.SentMessages, m => m.Target.Contains("acc_bob"));
        Assert.Contains(fakeHubContext.FakeClients.SentMessages, m => m.Target.Contains("acc_charlie"));
    }

    private static ChatHub CreateHub(
    AppDbContext db,
    FakeHubClients? clients = null,
    FakeGroupManager? groups = null,
    HubCallerContext? callerContext = null)
    {
        var fakeClients = clients ?? new FakeHubClients();
        var fakeGroups = groups ?? new FakeGroupManager();

        var fakeHubContext = new FakeHubContext(
            fakeClients,
            fakeGroups);

        var messageService =
            new MessageService(new EfMessageRepository(db));

        var publisher = new ChatEventPublisher(fakeHubContext);
        var presenceTracker = new UserPresenceTracker();

        return new ChatHub(
            db,
            messageService,
            publisher,
            presenceTracker,
            NullLogger<ChatHub>.Instance)
        {
            Clients = fakeClients,
            Groups = fakeGroups,
            Context = callerContext ??
                new FakeHubCallerContext(
                    "conn-default",
                    "acc_alice")
        };
    }

    #region Lightweight SignalR Test Doubles

    private sealed record SentSignalRMessage(string Target, string Method, object?[] Args);

    private sealed class FakeHubContext(FakeHubClients? clients = null, FakeGroupManager? groups = null)
        : IHubContext<ChatHub>
    {
        public FakeHubClients FakeClients { get; } = clients ?? new();
        public FakeGroupManager FakeGroups { get; } = groups ?? new();

        public IHubClients Clients => FakeClients;
        public IGroupManager Groups => FakeGroups;
    }

    private sealed class FakeHubClients : IHubCallerClients, IHubClients
    {
        public List<SentSignalRMessage> SentMessages { get; } = [];

        public IClientProxy All => new RecordingClientProxy("All", SentMessages);
        public IClientProxy Caller => new RecordingClientProxy("Caller", SentMessages);
        public IClientProxy Others => new RecordingClientProxy("Others", SentMessages);
        public IClientProxy AllExcept(IReadOnlyList<string> excludedConnectionIds) => new RecordingClientProxy("AllExcept", SentMessages);
        public IClientProxy Client(string connectionId) => new RecordingClientProxy($"Client:{connectionId}", SentMessages);
        public IClientProxy Clients(IReadOnlyList<string> connectionIds) => new RecordingClientProxy($"Clients:{string.Join(',', connectionIds)}", SentMessages);
        public IClientProxy Group(string groupName) => new RecordingClientProxy($"Group:{groupName}", SentMessages);
        public IClientProxy GroupExcept(string groupName, IReadOnlyList<string> excludedConnectionIds) => new RecordingClientProxy($"GroupExcept:{groupName}", SentMessages);
        public IClientProxy Groups(IReadOnlyList<string> groupNames) => new RecordingClientProxy($"Groups:{string.Join(',', groupNames)}", SentMessages);
        public IClientProxy OthersInGroup(string groupName) => new RecordingClientProxy($"OthersInGroup:{groupName}", SentMessages);
        public IClientProxy User(string userId) => new RecordingClientProxy($"User:{userId}", SentMessages);
        public IClientProxy Users(IReadOnlyList<string> userIds) => new RecordingClientProxy($"Users:{string.Join(',', userIds)}", SentMessages);
    }

    private sealed class RecordingClientProxy(string target, List<SentSignalRMessage> sink) : IClientProxy
    {
        public Task SendCoreAsync(string method, object?[] args, CancellationToken cancellationToken = default)
        {
            sink.Add(new SentSignalRMessage(target, method, args));
            return Task.CompletedTask;
        }
    }

    private sealed class FakeGroupManager : IGroupManager
    {
        public List<(string ConnectionId, string GroupName)> AddedGroups { get; } = [];
        public List<(string ConnectionId, string GroupName)> RemovedGroups { get; } = [];

        public Task AddToGroupAsync(string connectionId, string groupName, CancellationToken cancellationToken = default)
        {
            AddedGroups.Add((connectionId, groupName));
            return Task.CompletedTask;
        }

        public Task RemoveFromGroupAsync(string connectionId, string groupName, CancellationToken cancellationToken = default)
        {
            RemovedGroups.Add((connectionId, groupName));
            return Task.CompletedTask;
        }
    }

    private sealed class FakeHubCallerContext(
    string connectionId,
    string? accountId) : HubCallerContext
    {
        public bool WasAborted { get; private set; }

        public override string ConnectionId { get; } =
            connectionId;

        public override string? UserIdentifier { get; } =
            accountId;

        public override ClaimsPrincipal? User { get; } =
            CreatePrincipal(accountId);

        public override IDictionary<object, object?> Items { get; } =
            new Dictionary<object, object?>();

        public override IFeatureCollection Features { get; } =
            new FeatureCollection();

        public override CancellationToken ConnectionAborted =>
            CancellationToken.None;

        public override void Abort() => WasAborted = true;

        private static ClaimsPrincipal CreatePrincipal(
            string? accountId)
        {
            var claims = new List<Claim>
        {
            new Claim(
                JwtRegisteredClaimNames.Exp,
                DateTimeOffset.UtcNow
                    .AddHours(1)
                    .ToUnixTimeSeconds()
                    .ToString(
                        System.Globalization.CultureInfo.InvariantCulture))
        };

            if (accountId is not null)
            {
                claims.Add(new Claim(
                    JwtRegisteredClaimNames.Sub,
                    accountId));
            }

            return new ClaimsPrincipal(
                new ClaimsIdentity(claims, "Bearer"));
        }
    }

    #endregion
}
