using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Configuration;
using Microsoft.AspNetCore.Http.Connections.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Hosting;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using UChat.Application.Messages;
using UChat.Domain.Entities;
using UChat.Domain.Enums;
using UChat.Infrastructure.Data;
using UChat.Infrastructure.Repositories;
using UChat.Server.Hubs;
using UChat.Server.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace UChat.Database.Tests;

public class ChatHubTests
{
    #region Connection & Group Subscriptions

    [Fact]
    public async Task OnConnectedAsync_WithSubClaim_SubscribesToAccountGroup()
    {
        var (db, connection) = TestDbContextFactory.CreateInMemoryDbContext();
        await using var _ = connection;
        await using var __ = db;

        var groups = new FakeGroupManager();
        var context = new FakeHubCallerContext("conn-1", "acc_alice", JwtRegisteredClaimNames.Sub);
        using var hub = CreateHub(db, groups: groups, callerContext: context);

        await hub.OnConnectedAsync();

        Assert.False(context.WasAborted);
        var added = Assert.Single(groups.AddedGroups);
        Assert.Equal("conn-1", added.ConnectionId);
        Assert.Equal("account:acc_alice", added.GroupName);
    }

    [Fact]
    public async Task OnConnectedAsync_WithNameIdentifierClaimFallback_SubscribesToAccountGroup()
    {
        var (db, connection) = TestDbContextFactory.CreateInMemoryDbContext();
        await using var _ = connection;
        await using var __ = db;

        var groups = new FakeGroupManager();
        var context = new FakeHubCallerContext("conn-2", "acc_bob", ClaimTypes.NameIdentifier);
        using var hub = CreateHub(db, groups: groups, callerContext: context);

        await hub.OnConnectedAsync();

        Assert.False(context.WasAborted);
        var added = Assert.Single(groups.AddedGroups);
        Assert.Equal("account:acc_bob", added.GroupName);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task OnConnectedAsync_MissingOrBlankAccountId_AbortsConnection(string? invalidAccountId)
    {
        var (db, connection) = TestDbContextFactory.CreateInMemoryDbContext();
        await using var _ = connection;
        await using var __ = db;

        var groups = new FakeGroupManager();
        var context = new FakeHubCallerContext("conn-bad", invalidAccountId);
        using var hub = CreateHub(db, groups: groups, callerContext: context);

        await hub.OnConnectedAsync();

        Assert.True(context.WasAborted);
        Assert.Empty(groups.AddedGroups);
    }

    [Fact]
    public async Task JoinAndLeaveConversation_MemberSucceeds_NonMemberAndEmptyGuidThrow()
    {
        var ct = TestContext.Current.CancellationToken;
        var (db, connection) = TestDbContextFactory.CreateInMemoryDbContext();
        await using var _ = connection;
        await using var __ = db;

        var alice = new User("acc_alice", "alice", "Alice", "hash1");
        var outsider = new User("acc_outsider", "outsider", "Outsider", "hash2");
        var group = new Conversation(ConversationType.Group, "Team Chat");
        db.Users.AddRange(alice, outsider);
        db.Conversations.Add(group);
        db.Members.Add(new ConversationMember(group.ConversationId, alice.AccountId, MemberRole.Owner));
        await db.SaveChangesAsync(ct);

        var groups = new FakeGroupManager();
        using var aliceHub = CreateHub(db, groups: groups, callerContext: new FakeHubCallerContext("conn-alice", "acc_alice"));

        // Valid participant connection
        await aliceHub.JoinConversation(group.ConversationId);
        Assert.Contains(groups.AddedGroups, g => g.GroupName == $"conversation:{group.ConversationId:D}");

        // Advancing from the group stage
        await aliceHub.LeaveConversation(group.ConversationId);
        Assert.Contains(groups.RemovedGroups, g => g.GroupName == $"conversation:{group.ConversationId:D}");

        // Empty GUID
        var emptyEx = await Assert.ThrowsAsync<HubException>(() => aliceHub.JoinConversation(Guid.Empty));
        Assert.Equal("Invalid conversation ID.", emptyEx.Message);

        // Unauthorized user (IDOR)
        using var outsiderHub = CreateHub(db, callerContext: new FakeHubCallerContext("conn-out", "acc_outsider"));
        var accessEx = await Assert.ThrowsAsync<HubException>(() => outsiderHub.JoinConversation(group.ConversationId));
        Assert.Equal("Access denied to this conversation.", accessEx.Message);
    }

    #endregion

    #region SendMessage, EditMessage, DeleteMessage & GetMessages

    [Fact]
    public async Task SendMessage_InGroup_PersistsMessage_And_PublishesEventsToAllMembers()
    {
        var ct = TestContext.Current.CancellationToken;
        var (db, connection) = TestDbContextFactory.CreateInMemoryDbContext();

        await using var _ = connection;
        await using var __ = db;

        var alice = new User("acc_alice", "alice", "Alice", "hash1");
        var bob = new User("acc_bob", "bob", "Bob", "hash2");
        var charlie = new User("acc_charlie", "charlie", "Charlie", "hash3");

        var group = new Conversation(ConversationType.Group, "Dev Group");

        db.Users.AddRange(alice, bob, charlie);
        db.Conversations.Add(group);

        db.Members.AddRange(
            new ConversationMember(
                group.ConversationId, alice.AccountId, MemberRole.Owner),
            new ConversationMember(
                group.ConversationId, bob.AccountId, MemberRole.Member));

        await db.SaveChangesAsync(ct);

        var clients = new FakeHubClients();

        using var hub = CreateHub(
            db,
            clients: clients,
            callerContext: new FakeHubCallerContext(
                "conn-alice", "acc_alice"));

        await hub.SendMessage(
            group.ConversationId,
            "Hello group!",
            clientMessageId: "hub-msg-1");

        var saved = await db.Messages.SingleAsync(ct);

        Assert.Equal("Hello group!", saved.Content);
        Assert.Equal("acc_alice", saved.SenderAccountId);

        var evt = Assert.Single(clients.SentMessages);

        Assert.Equal("MessageCreated", evt.Method);
        Assert.StartsWith("Users:", evt.Target);

        var recipients = evt.Target["Users:".Length..]
            .Split(',')
            .OrderBy(x => x, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(
            new[] { "acc_alice", "acc_bob" },
            recipients);

        Assert.DoesNotContain("acc_charlie", recipients);
    }

    [Fact]
    public async Task SendMessage_DuplicateClientMessageId_DoesNotDuplicateOrRepublish()
    {
        var ct = TestContext.Current.CancellationToken;
        var (db, connection) = TestDbContextFactory.CreateInMemoryDbContext();
        await using var _ = connection;
        await using var __ = db;

        var alice = new User("acc_alice", "alice", "Alice", "hash1");
        var chat = new Conversation(ConversationType.Direct);
        db.Users.Add(alice);
        db.Conversations.Add(chat);
        db.Members.Add(new ConversationMember(chat.ConversationId, alice.AccountId, MemberRole.Member));
        await db.SaveChangesAsync(ct);

        var clients = new FakeHubClients();
        using var hub = CreateHub(db, clients: clients, callerContext: new FakeHubCallerContext("conn-alice", "acc_alice"));

        await hub.SendMessage(chat.ConversationId, "Retry test", clientMessageId: "dup-hub-1");
        var initialEventsCount = clients.SentMessages.Count;

        // Resending with the same ClientMessageId
        await hub.SendMessage(chat.ConversationId, "Retry test", clientMessageId: "dup-hub-1");

        Assert.Equal(1, await db.Messages.CountAsync(ct));
        Assert.Equal(initialEventsCount, clients.SentMessages.Count);
    }

    [Fact]
    public async Task SendMessage_ValidationAndAccessControl_ThrowsHubException()
    {
        var ct = TestContext.Current.CancellationToken;
        var (db, connection) = TestDbContextFactory.CreateInMemoryDbContext();
        await using var _ = connection;
        await using var __ = db;

        var alice = new User("acc_alice", "alice", "Alice", "hash1");
        var outsider = new User("acc_out", "outsider", "Outsider", "hash2");
        var chat = new Conversation(ConversationType.Group, "Private Group");
        db.Users.AddRange(alice, outsider);
        db.Conversations.Add(chat);
        db.Members.Add(new ConversationMember(chat.ConversationId, alice.AccountId, MemberRole.Owner));
        await db.SaveChangesAsync(ct);

        using var aliceHub = CreateHub(db, callerContext: new FakeHubCallerContext("conn-a", "acc_alice"));
        using var outsiderHub = CreateHub(db, callerContext: new FakeHubCallerContext("conn-o", "acc_out"));

        // Empty message
        var emptyEx = await Assert.ThrowsAsync<HubException>(() => aliceHub.SendMessage(chat.ConversationId, "   "));
        Assert.Equal("Message cannot be empty.", emptyEx.Message);

        // Exceeded the 4,000-character limit
        var tooLongContent = new string('x', 4001);
        var lenEx = await Assert.ThrowsAsync<HubException>(() => aliceHub.SendMessage(chat.ConversationId, tooLongContent));
        Assert.Equal("Message cannot exceed 4000 characters.", lenEx.Message);

        // Exceeds the 128-character limit for ClientMessageId
        var tooLongClientId = new string('c', 129);
        var cidEx = await Assert.ThrowsAsync<HubException>(() => aliceHub.SendMessage(chat.ConversationId, "Hi", tooLongClientId));
        Assert.Equal("Client message ID is too long.", cidEx.Message);

        // Sending to another group
        var deniedEx = await Assert.ThrowsAsync<HubException>(() => outsiderHub.SendMessage(chat.ConversationId, "Hack"));
        Assert.Equal("Access denied to this conversation.", deniedEx.Message);
    }

    [Fact]
    public async Task EditAndDeleteMessage_ViaHub_EnforcesOwnershipAndPublishesEvents()
    {
        var ct = TestContext.Current.CancellationToken;
        var (db, connection) = TestDbContextFactory.CreateInMemoryDbContext();
        await using var _ = connection;
        await using var __ = db;

        var alice = new User("acc_alice", "alice", "Alice", "hash1");
        var bob = new User("acc_bob", "bob", "Bob", "hash2");
        var group = new Conversation(ConversationType.Group, "Group");
        db.Users.AddRange(alice, bob);
        db.Conversations.Add(group);
        db.Members.AddRange(
            new ConversationMember(group.ConversationId, alice.AccountId, MemberRole.Owner),
            new ConversationMember(group.ConversationId, bob.AccountId, MemberRole.Member));
        await db.SaveChangesAsync(ct);

        var clients = new FakeHubClients();
        using var aliceHub = CreateHub(db, clients: clients, callerContext: new FakeHubCallerContext("conn-a", "acc_alice"));
        using var bobHub = CreateHub(db, clients: clients, callerContext: new FakeHubCallerContext("conn-b", "acc_bob"));

        await aliceHub.SendMessage(group.ConversationId, "Original message");
        var msg = await db.Messages.SingleAsync(ct);

        // Bob (another group member) cannot edit or delete Alice's messages
        await Assert.ThrowsAsync<HubException>(() => bobHub.EditMessage(group.ConversationId, msg.MessageId, "Bob hack"));
        await Assert.ThrowsAsync<HubException>(() => bobHub.DeleteMessage(group.ConversationId, msg.MessageId));

        // Alice is editing her message
        await aliceHub.EditMessage(group.ConversationId, msg.MessageId, "Edited via Hub");
        var editedInDb = await db.Messages.AsNoTracking().SingleAsync(ct);
        Assert.Equal("Edited via Hub", editedInDb.Content);
        Assert.NotNull(editedInDb.EditedAtUtc);

        // Alice deletes her message
        await aliceHub.DeleteMessage(group.ConversationId, msg.MessageId);
        var deletedInDb = await db.Messages.AsNoTracking().SingleAsync(ct);
        Assert.True(deletedInDb.IsDeleted);
        Assert.Empty(deletedInDb.Content);

        // Editing an already deleted message is prohibited
        await Assert.ThrowsAsync<HubException>(() => aliceHub.EditMessage(group.ConversationId, msg.MessageId, "After delete"));
    }

    [Fact]
    public async Task GetMessages_ViaHub_ReturnsHistoryForMember_AndBlocksOutsider()
    {
        var ct = TestContext.Current.CancellationToken;
        var (db, connection) = TestDbContextFactory.CreateInMemoryDbContext();
        await using var _ = connection;
        await using var __ = db;

        var alice = new User("acc_alice", "alice", "Alice", "hash1");
        var outsider = new User("acc_out", "outsider", "Outsider", "hash2");
        var group = new Conversation(ConversationType.Group, "History Group");
        db.Users.AddRange(alice, outsider);
        db.Conversations.Add(group);
        db.Members.Add(new ConversationMember(group.ConversationId, alice.AccountId, MemberRole.Owner));
        await db.SaveChangesAsync(ct);

        using var aliceHub = CreateHub(db, callerContext: new FakeHubCallerContext("conn-a", "acc_alice"));
        using var outsiderHub = CreateHub(db, callerContext: new FakeHubCallerContext("conn-o", "acc_out"));

        await aliceHub.SendMessage(group.ConversationId, "Message 1");
        await aliceHub.SendMessage(group.ConversationId, "Message 2");

        var history = await aliceHub.GetMessages(group.ConversationId, limit: 10);
        Assert.Equal(2, history.Count);
        Assert.Equal("Message 1", history[0].Content);
        Assert.Equal("Message 2", history[1].Content);

        await Assert.ThrowsAsync<HubException>(() => outsiderHub.GetMessages(group.ConversationId));
    }

    #endregion

    private static ChatHub CreateHub(
    AppDbContext db,
    FakeHubClients? clients = null,
    FakeGroupManager? groups = null,
    HubCallerContext? callerContext = null)
    {
        var fakeClients = clients ?? new FakeHubClients();
        var fakeGroups = groups ?? new FakeGroupManager();

        var hubContext = new FakeHubContext(
            fakeClients,
            fakeGroups);

        var messageService =
            new MessageService(new EfMessageRepository(db));

        var publisher = new ChatEventPublisher(hubContext);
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

    [Fact]
    public async Task OnConnectedAsync_ExpiredToken_AbortsConnection()
    {
        var (db, connection) =
            TestDbContextFactory.CreateInMemoryDbContext();

        await using var _ = connection;
        await using var __ = db;

        var groups = new FakeGroupManager();
        var context = new FakeHubCallerContext(
            "conn-expired",
            "acc_alice");

        var identity = Assert.IsType<ClaimsIdentity>(
            context.User!.Identity);

        var expiration = identity.FindFirst(
            JwtRegisteredClaimNames.Exp);

        Assert.NotNull(expiration);
        identity.RemoveClaim(expiration);

        identity.AddClaim(new Claim(
            JwtRegisteredClaimNames.Exp,
            DateTimeOffset.UtcNow
                .AddMinutes(-5)
                .ToUnixTimeSeconds()
                .ToString(
                    System.Globalization.CultureInfo.InvariantCulture)));

        using var hub = CreateHub(
            db,
            groups: groups,
            callerContext: context);

        var exception = await Assert.ThrowsAsync<HubException>(
            () => hub.OnConnectedAsync());

        Assert.Equal(
            "Authentication token has expired or is invalid.",
            exception.Message);

        Assert.True(context.WasAborted);
        Assert.Empty(groups.AddedGroups);
    }

    #region Test Doubles

    private sealed record SentSignalRMessage(string Target, string Method, object?[] Args);

    private sealed class FakeHubContext(FakeHubClients clients, FakeGroupManager groups) : IHubContext<ChatHub>
    {
        public IHubClients Clients { get; } = clients;
        public IGroupManager Groups { get; } = groups;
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
    string? accountId,
    string claimType = JwtRegisteredClaimNames.Sub)
    : HubCallerContext
    {
        public bool WasAborted { get; private set; }

        public override string ConnectionId { get; } =
            connectionId;

        public override string? UserIdentifier { get; } =
            accountId;

        public override ClaimsPrincipal? User { get; } =
            CreatePrincipal(accountId, claimType);

        public override IDictionary<object, object?> Items { get; } =
            new Dictionary<object, object?>();

        public override IFeatureCollection Features { get; } =
            CreateTestFeatures();

        
        private static IFeatureCollection CreateTestFeatures()
        {
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(
                    new Dictionary<string, string?>
                    {
                        ["E2ee:AllowLegacyPlaintextTests"] = "true"
                    })
                .Build();

            var services = new ServiceCollection()
                .AddSingleton<IConfiguration>(configuration)
                .AddSingleton<IWebHostEnvironment>(
                    new TestHostEnvironment())
                .BuildServiceProvider();

            var http = new DefaultHttpContext
            {
                RequestServices = services
            };

            var features = new FeatureCollection();

            features.Set<IHttpContextFeature>(
                new TestHttpContextFeature
                {
                    HttpContext = http
                });

            return features;
        }

        private sealed class TestHttpContextFeature
            : IHttpContextFeature
        {
            public HttpContext? HttpContext { get; set; }
        }

        private sealed class TestHostEnvironment
            : IWebHostEnvironment
        {
            public string EnvironmentName { get; set; } =
                "Testing";

            public string ApplicationName { get; set; } =
                "UChat";

            public string ContentRootPath { get; set; } = "";

            public string WebRootPath { get; set; } = "";

            public IFileProvider ContentRootFileProvider
                { get; set; } = new NullFileProvider();

            public IFileProvider WebRootFileProvider
                { get; set; } = new NullFileProvider();
        }

        public override CancellationToken ConnectionAborted =>
            CancellationToken.None;

        public override void Abort() => WasAborted = true;

        private static ClaimsPrincipal CreatePrincipal(
            string? accountId,
            string claimType)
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
                claims.Add(new Claim(claimType, accountId));
            }

            return new ClaimsPrincipal(
                new ClaimsIdentity(claims, "Bearer"));
        }
    }

    #endregion
}

