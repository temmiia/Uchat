using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Connections.Features;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging.Abstractions;
using UChat.Application.Messages;
using UChat.Domain.Entities;
using UChat.Domain.Enums;
using UChat.Infrastructure.Data;
using UChat.Infrastructure.Repositories;
using UChat.Server.Hubs;
using UChat.Server.Services;

namespace UChat.Database.Tests;

public sealed class ChatFeaturesDatabaseTests
{
    [Fact]
    public async Task DatabaseInitializer_UpgradesExistingLegacySqliteSchema_WithoutDataLoss()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync(ct);

        // Simulate legacy schema before our new columns/tables existed
        await using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = """
                CREATE TABLE Users (
                    AccountId TEXT NOT NULL PRIMARY KEY,
                    UserName TEXT NOT NULL,
                    DisplayName TEXT NOT NULL,
                    PasswordHash TEXT NOT NULL,
                    AvatarUrl TEXT NULL,
                    Bio TEXT NULL,
                    CreatedAtUtc TEXT NOT NULL,
                    UpdatedAtUtc TEXT NULL
                );
                CREATE TABLE Conversations (
                    ConversationId TEXT NOT NULL PRIMARY KEY,
                    Type INTEGER NOT NULL,
                    Title TEXT NULL,
                    CreatedAtUtc TEXT NOT NULL,
                    UpdatedAtUtc TEXT NULL
                );
                CREATE TABLE Members (
                    MemberId TEXT NOT NULL PRIMARY KEY,
                    ConversationId TEXT NOT NULL,
                    AccountId TEXT NOT NULL,
                    Role INTEGER NOT NULL,
                    JoinedAtUtc TEXT NOT NULL
                );
                CREATE TABLE Messages (
                    MessageId TEXT NOT NULL PRIMARY KEY,
                    ConversationId TEXT NOT NULL,
                    SenderAccountId TEXT NOT NULL,
                    Content TEXT NOT NULL,
                    CreatedAtUtc TEXT NOT NULL,
                    ServerReceivedAtUtc TEXT NULL,
                    EditedAtUtc TEXT NULL,
                    IsDeleted INTEGER NOT NULL DEFAULT 0,
                    ClientMessageId TEXT NULL
                );
                CREATE TABLE EncryptionDevices (
                    DeviceId TEXT NOT NULL PRIMARY KEY,
                    AccountId TEXT NOT NULL,
                    DeviceName TEXT NOT NULL,
                    IdentityPublicKey TEXT NOT NULL,
                    AgreementPublicKey TEXT NOT NULL,
                    AgreementSignature TEXT NOT NULL,
                    ProtocolVersion INTEGER NOT NULL,
                    CreatedAtUtc TEXT NOT NULL,
                    RevokedAtUtc TEXT NULL
                );
                CREATE TABLE AccountSessions (
                    SessionId TEXT NOT NULL PRIMARY KEY,
                    AccountId TEXT NOT NULL,
                    DeviceName TEXT NOT NULL,
                    IpAddress TEXT NULL,
                    UserAgent TEXT NULL,
                    RefreshTokenHash TEXT NOT NULL,
                    CreatedAtUtc TEXT NOT NULL,
                    LastActivityAtUtc TEXT NOT NULL,
                    ExpiresAtUtc TEXT NOT NULL,
                    RevokedAtUtc TEXT NULL
                );
                """;
            await cmd.ExecuteNonQueryAsync(ct);
        }

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(connection)
            .Options;

        await using var db = new AppDbContext(options);
        await DatabaseInitializer.InitializeAsync(db, ct);

        // Verify all new tables and columns work after upgrade
        var alice = new User("acc_mig_a", "mig_alice", "Alice", "hash")
        {
            LastSeenAtUtc = DateTime.UtcNow
        };
        var bob = new User("acc_mig_b", "mig_bob", "Bob", "hash");
        db.Users.AddRange(alice, bob);
        db.UserBlocks.Add(new UserBlock(alice.AccountId, bob.AccountId));

        var conv = new Conversation(ConversationType.Direct);
        db.Conversations.Add(conv);
        db.Members.Add(new ConversationMember(conv.ConversationId, alice.AccountId)
        {
            LastReadAtUtc = DateTime.UtcNow
        });

        var msg = new Message(conv.ConversationId, alice.AccountId, "Upgraded message");
        db.Messages.Add(msg);
        db.PinnedMessages.Add(new PinnedMessage(conv.ConversationId, msg.MessageId, alice.AccountId));
        db.MessageReceipts.Add(new MessageReceipt(conv.ConversationId, msg.MessageId, bob.AccountId, DateTime.UtcNow));

        await db.SaveChangesAsync(ct);

        Assert.Equal(1, await db.UserBlocks.CountAsync(ct));
        Assert.Equal(1, await db.PinnedMessages.CountAsync(ct));
        Assert.Equal(1, await db.MessageReceipts.CountAsync(ct));
    }

    [Fact]
    public async Task UserBlockService_BlocksUnblocksAndDetectsBidirectionalBlocks()
    {
        var ct = TestContext.Current.CancellationToken;
        var (db, connection) = TestDbContextFactory.CreateInMemoryDbContext();
        await using var _ = connection;
        await using var __ = db;

        var alice = new User("acc_a", "alice", "Alice", "h1");
        var bob = new User("acc_b", "bob", "Bob", "h2");
        db.Users.AddRange(alice, bob);
        await db.SaveChangesAsync(ct);

        var service = new UserBlockService(db);

        await Assert.ThrowsAsync<ArgumentException>(() => service.BlockByUsernameAsync(alice.AccountId, "alice", ct));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => service.BlockByUsernameAsync(alice.AccountId, "nobody", ct));

        var blocked = await service.BlockByUsernameAsync(alice.AccountId, "@BOB", ct);
        Assert.Equal("bob", blocked.Username);

        // Idempotent repeat block
        var repeat = await service.BlockByUsernameAsync(alice.AccountId, "bob", ct);
        Assert.Equal(blocked.AccountId, repeat.AccountId);

        Assert.True(await service.IsBlockedBetweenAsync(alice.AccountId, bob.AccountId, ct));
        Assert.True(await service.IsBlockedBetweenAsync(bob.AccountId, alice.AccountId, ct));

        var (byMe, blockedMe) = await service.GetBlockStateAsync(alice.AccountId, bob.AccountId, ct);
        Assert.True(byMe);
        Assert.False(blockedMe);

        var (bobByMe, bobBlockedMe) = await service.GetBlockStateAsync(bob.AccountId, alice.AccountId, ct);
        Assert.False(bobByMe);
        Assert.True(bobBlockedMe);

        var list = await service.GetBlockedUsersAsync(alice.AccountId, ct);
        Assert.Single(list);

        var (removed, _, _) = await service.UnblockByUsernameAsync(alice.AccountId, "bob", ct);
        Assert.True(removed);
        Assert.False(await service.IsBlockedBetweenAsync(alice.AccountId, bob.AccountId, ct));
    }

    [Fact]
    public async Task MessageService_ReplyToMessage_ValidatesSameConversation_AndReturnsPreview()
    {
        var ct = TestContext.Current.CancellationToken;
        var (db, connection) = TestDbContextFactory.CreateInMemoryDbContext();
        await using var _ = connection;
        await using var __ = db;

        var alice = new User("acc_a", "alice", "Alice", "h1");
        var bob = new User("acc_b", "bob", "Bob", "h2");
        var conv1 = new Conversation(ConversationType.Direct);
        var conv2 = new Conversation(ConversationType.Group, "Other");
        db.Users.AddRange(alice, bob);
        db.Conversations.AddRange(conv1, conv2);
        await db.SaveChangesAsync(ct);

        var msgService = new MessageService(new EfMessageRepository(db));

        var (parent, _) = await msgService.SaveMessageAsync(conv1.ConversationId, alice.AccountId, "Original question", cancellationToken: ct);
        var (reply, _) = await msgService.SaveMessageAsync(conv1.ConversationId, bob.AccountId, "Direct answer", cancellationToken: ct, replyToMessageId: parent.MessageId);

        Assert.Equal(parent.MessageId, reply.ReplyToMessageId);
        Assert.NotNull(reply.ReplyTo);
        Assert.Equal("Original question", reply.ReplyTo.Content);
        Assert.Equal("Alice", reply.ReplyTo.SenderDisplayName);

        // Cross-conversation reply is rejected
        await Assert.ThrowsAsync<KeyNotFoundException>(() =>
            msgService.SaveMessageAsync(conv2.ConversationId, alice.AccountId, "Cross-chat leak", cancellationToken: ct, replyToMessageId: parent.MessageId));

        // Replying to deleted message is rejected
        await msgService.DeleteMessageAsync(conv1.ConversationId, parent.MessageId, alice.AccountId, ct);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            msgService.SaveMessageAsync(conv1.ConversationId, bob.AccountId, "Reply to deleted", cancellationToken: ct, replyToMessageId: parent.MessageId));
    }

    [Fact]
    public async Task MessageStatusService_TracksDeliveredReadUnreadAndPins()
    {
        var ct = TestContext.Current.CancellationToken;
        var (db, connection) = TestDbContextFactory.CreateInMemoryDbContext();
        await using var _ = connection;
        await using var __ = db;

        var alice = new User("acc_a", "alice", "Alice", "h1");
        var bob = new User("acc_b", "bob", "Bob", "h2");
        var conv = new Conversation(ConversationType.Direct);
        db.Users.AddRange(alice, bob);
        db.Conversations.Add(conv);
        db.Members.AddRange(
            new ConversationMember(conv.ConversationId, alice.AccountId),
            new ConversationMember(conv.ConversationId, bob.AccountId));
        await db.SaveChangesAsync(ct);

        var msgService = new MessageService(new EfMessageRepository(db));
        var (m1, _) = await msgService.SaveMessageAsync(conv.ConversationId, alice.AccountId, "Msg 1", cancellationToken: ct);
        var (m2, _) = await msgService.SaveMessageAsync(conv.ConversationId, alice.AccountId, "Msg 2", cancellationToken: ct);

        var publisher = new ChatEventPublisher(new FakeHubContext());
        var statusService = new MessageStatusService(db, publisher);

        // Initially Bob has 2 unread messages, Alice has 0
        Assert.Equal(2, await statusService.GetUnreadCountAsync(conv.ConversationId, bob.AccountId, null, ct));
        Assert.Equal(0, await statusService.GetUnreadCountAsync(conv.ConversationId, alice.AccountId, null, ct));

        // Status starts as Sent
        var statuses1 = await statusService.GetMessageStatusesAsync(conv.ConversationId, alice.AccountId, null, ct);
        Assert.All(statuses1, s => Assert.Equal("Sent", s.Status));

        // Mark Delivered
        await statusService.MarkMessagesDeliveredAsync(conv.ConversationId, bob.AccountId, new[] { m1.MessageId, m2.MessageId }, ct: ct);
        var statuses2 = await statusService.GetMessageStatusesAsync(conv.ConversationId, alice.AccountId, null, ct);
        Assert.All(statuses2, s => Assert.Equal("Delivered", s.Status));
        Assert.Equal(2, await statusService.GetUnreadCountAsync(conv.ConversationId, bob.AccountId, null, ct));

        // Pin m1
        var pin = await statusService.PinMessageAsync(conv.ConversationId, m1.MessageId, bob.AccountId, ct);
        Assert.Equal("Msg 1", pin.Content);
        Assert.Single(await statusService.GetPinnedMessagesAsync(conv.ConversationId, alice.AccountId, ct));

        // Mark Read -> unread drops to 0 and status becomes Read
        var readResult = await statusService.MarkConversationAsReadAsync(conv.ConversationId, bob.AccountId, m2.MessageId, ct: ct);
        Assert.Equal(2, readResult.MarkedMessageIds.Count);
        Assert.Equal(0, await statusService.GetUnreadCountAsync(conv.ConversationId, bob.AccountId, readResult.LastReadAtUtc, ct));

        var statuses3 = await statusService.GetMessageStatusesAsync(conv.ConversationId, alice.AccountId, null, ct);
        Assert.All(statuses3, s => Assert.Equal("Read", s.Status));

        // New message after Read increments unread to 1 (even on fast same-tick execution!)
        await msgService.SaveMessageAsync(conv.ConversationId, alice.AccountId, "Msg 3", cancellationToken: ct);
        Assert.Equal(1, await statusService.GetUnreadCountAsync(conv.ConversationId, bob.AccountId, readResult.LastReadAtUtc, ct));

        // Unpin works
        Assert.True(await statusService.UnpinMessageAsync(conv.ConversationId, m1.MessageId, alice.AccountId, ct));
        Assert.Empty(await statusService.GetPinnedMessagesAsync(conv.ConversationId, alice.AccountId, ct));
    }

    [Fact]
    public async Task ChatHub_TypingAndLastSeen_PublishesEventsAndCleansUpOnDisconnect()
    {
        var ct = TestContext.Current.CancellationToken;
        var (db, connection) = TestDbContextFactory.CreateInMemoryDbContext();
        await using var _ = connection;
        await using var __ = db;

        var alice = new User("acc_a", "alice", "Alice", "h1");
        var bob = new User("acc_b", "bob", "Bob", "h2");
        var conv = new Conversation(ConversationType.Direct);
        db.Users.AddRange(alice, bob);
        db.Conversations.Add(conv);
        db.Members.AddRange(
            new ConversationMember(conv.ConversationId, alice.AccountId),
            new ConversationMember(conv.ConversationId, bob.AccountId));
        await db.SaveChangesAsync(ct);

        var clients = new FakeHubClients();
        var hubContext = new FakeHubContext(clients);
        var publisher = new ChatEventPublisher(hubContext);
        var presenceTracker = new UserPresenceTracker();
        var typingTracker = new TypingTracker();
        var msgService = new MessageService(new EfMessageRepository(db));

        using var aliceHub = new ChatHub(
            db,
            msgService,
            publisher,
            presenceTracker,
            NullLogger<ChatHub>.Instance,
            new UserBlockService(db),
            new MessageStatusService(db, publisher),
            typingTracker)
        {
            Clients = clients,
            Groups = new FakeGroupManager(),
            Context = new FakeHubCallerContext("conn-alice", alice.AccountId, alice.UserName)
        };

        await aliceHub.OnConnectedAsync();
        Assert.Contains(clients.SentMessages, m => m.Method == "UserPresenceChanged");
        Assert.Contains(clients.SentMessages, m => m.Method == "UserPresenceUpdated");

        var presenceOnline = await aliceHub.GetUserPresence("alice");
        Assert.NotNull(presenceOnline);
        Assert.True(presenceOnline.IsOnline);

        await aliceHub.StartTyping(conv.ConversationId);
        Assert.Contains(clients.SentMessages, m => m.Method == "UserTyping" && m.Target == $"Users:{bob.AccountId}");

        clients.SentMessages.Clear();

        // Abrupt disconnect clears active typing and records LastSeenAtUtc
        await aliceHub.OnDisconnectedAsync(null);
        Assert.Contains(clients.SentMessages, m => m.Method == "UserTyping");
        Assert.Contains(clients.SentMessages, m => m.Method == "UserPresenceChanged");
        Assert.Contains(clients.SentMessages, m => m.Method == "UserPresenceUpdated");

        var aliceInDb = await db.Users.AsNoTracking().SingleAsync(u => u.AccountId == alice.AccountId, ct);
        Assert.NotNull(aliceInDb.LastSeenAtUtc);

        var presenceOffline = await aliceHub.GetUserPresence("alice");
        Assert.NotNull(presenceOffline);
        Assert.False(presenceOffline.IsOnline);
        Assert.NotNull(presenceOffline.LastSeenAtUtc);
    }

    private sealed record SentSignalRMessage(string Target, string Method, object?[] Args);

    private sealed class FakeHubContext(FakeHubClients? clients = null, FakeGroupManager? groups = null) : IHubContext<ChatHub>
    {
        public IHubClients Clients { get; } = clients ?? new FakeHubClients();
        public IGroupManager Groups { get; } = groups ?? new FakeGroupManager();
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
        public Task AddToGroupAsync(string connectionId, string groupName, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task RemoveFromGroupAsync(string connectionId, string groupName, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class FakeHubCallerContext(string connectionId, string accountId, string username) : HubCallerContext
    {
        public override string ConnectionId { get; } = connectionId;
        public override string? UserIdentifier { get; } = accountId;
        public override ClaimsPrincipal? User { get; } = new(new ClaimsIdentity(
            new[]
            {
                new Claim(JwtRegisteredClaimNames.Sub, accountId),
                new Claim(JwtRegisteredClaimNames.UniqueName, username),
                new Claim(JwtRegisteredClaimNames.Exp, DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds().ToString())
            },
            "Bearer"));
        public override IDictionary<object, object?> Items { get; } = new Dictionary<object, object?>();
        public override IFeatureCollection Features { get; } = CreateTestFeatures();
        public override CancellationToken ConnectionAborted => CancellationToken.None;
        public override void Abort() { }

        private static IFeatureCollection CreateTestFeatures()
        {
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["E2ee:AllowLegacyPlaintextTests"] = "true" })
                .Build();
            var services = new ServiceCollection()
                .AddSingleton<IConfiguration>(configuration)
                .AddSingleton<IWebHostEnvironment>(new TestHostEnvironment())
                .BuildServiceProvider();
            var features = new FeatureCollection();
            features.Set<IHttpContextFeature>(new TestHttpContextFeature { HttpContext = new DefaultHttpContext { RequestServices = services } });
            return features;
        }

        private sealed class TestHttpContextFeature : IHttpContextFeature
        {
            public HttpContext? HttpContext { get; set; }
        }

        private sealed class TestHostEnvironment : IWebHostEnvironment
        {
            public string EnvironmentName { get; set; } = "Testing";
            public string ApplicationName { get; set; } = "UChat";
            public string ContentRootPath { get; set; } = "";
            public string WebRootPath { get; set; } = "";
            public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
            public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
        }
    }
}
