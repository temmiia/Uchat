using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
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

public sealed class MessageDateIntegrationTests
{
    private static CancellationToken Ct =>
        TestContext.Current.CancellationToken;

    private static DateTime Utc(
        int day,
        int hour = 0,
        int minute = 0)
    {
        return new DateTime(
            2025, 12, day, hour, minute, 0,
            DateTimeKind.Utc);
    }

    private static async Task<Guid> SeedAsync(
        AppDbContext db)
    {
        var alice = new User(
            "alice-id", "alice", "Alice", "hash");

        var bob = new User(
            "bob-id", "bob", "Bob", "hash");

        var stranger = new User(
            "stranger-id", "stranger", "Stranger", "hash");

        var conversation = new Conversation(
            ConversationType.Direct);

        db.Users.AddRange(alice, bob, stranger);
        db.Conversations.Add(conversation);

        var id = conversation.ConversationId;

        db.Members.AddRange(
            new ConversationMember(
                id, alice.AccountId, MemberRole.Owner),

            new ConversationMember(
                id, bob.AccountId, MemberRole.Member));

        db.Messages.AddRange(
            new Message(
                id, alice.AccountId, "Message 1",
                createdAtUtc: Utc(1, 10)),

            new Message(
                id, bob.AccountId, "Message 2",
                createdAtUtc: Utc(2, 10)),

            new Message(
                id, alice.AccountId, "Message 3",
                createdAtUtc: Utc(2, 23, 30)),

            new Message(
                id, bob.AccountId, "Message 4",
                createdAtUtc: Utc(3, 0, 30)),

            new Message(
                id, alice.AccountId, "Message 5",
                createdAtUtc: Utc(3, 12)));

        var deleted = new Message(
            id,
            alice.AccountId,
            "Deleted message",
            createdAtUtc: Utc(4, 10));

        deleted.MarkAsDeleted();

        db.Messages.Add(deleted);

        await db.SaveChangesAsync(Ct);

        db.ChangeTracker.Clear();

        return id;
    }

    private static MessageService CreateService(
        AppDbContext db)
    {
        return new MessageService(
            new EfMessageRepository(db));
    }

    private static ServiceProvider CreateServices()
    {
        var services = new ServiceCollection();

        services.AddLogging();
        services.AddSignalR();

        return services.BuildServiceProvider();
    }

    private static MessagesController CreateController(
        AppDbContext db,
        IServiceProvider services,
        string? accountId)
    {
        var hubContext = services
            .GetRequiredService<IHubContext<ChatHub>>();

        var publisher = new ChatEventPublisher(
            hubContext);

        var identity = accountId is null
            ? new ClaimsIdentity()
            : new ClaimsIdentity(
                new[]
                {
                    new Claim(
                        JwtRegisteredClaimNames.Sub,
                        accountId)
                },
                "Test");

        return new MessagesController(
    db,
    CreateService(db),
    publisher,
    NullLogger<MessagesController>.Instance)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(identity)
                }
            }
        };
    }

    [Fact]
    public async Task GetGroupedMessages_GroupsDatabaseHistory()
    {
        var (db, connection) =
            TestDbContextFactory.CreateInMemoryDbContext();

        await using var dbConnection = connection;
        await using var context = db;

        var id = await SeedAsync(db);

        var groups = await CreateService(db)
            .GetGroupedMessagesAsync(
                id,
                "UTC",
                cancellationToken: Ct);

        Assert.Equal(3, groups.Count);

        Assert.Equal(
            new DateOnly(2025, 12, 1),
            groups[0].Date);

        Assert.Equal(
            new DateOnly(2025, 12, 2),
            groups[1].Date);

        Assert.Equal(
            new DateOnly(2025, 12, 3),
            groups[2].Date);

        Assert.Single(groups[0].Messages);
        Assert.Equal(2, groups[1].Messages.Count);
        Assert.Equal(2, groups[2].Messages.Count);
    }

    [Fact]
    public async Task GetGroupedMessages_UsesRequestedTimeZone()
    {
        var (db, connection) =
            TestDbContextFactory.CreateInMemoryDbContext();

        await using var dbConnection = connection;
        await using var context = db;

        var id = await SeedAsync(db);

        var groups = await CreateService(db)
            .GetGroupedMessagesAsync(
                id,
                "Europe/Riga",
                cancellationToken: Ct);

        Assert.Equal(3, groups.Count);

        Assert.Single(groups[0].Messages);
        Assert.Single(groups[1].Messages);

        Assert.Equal(3, groups[2].Messages.Count);

        Assert.Equal(
            "Message 3",
            groups[2].Messages[0].Content);

        Assert.Equal(
            new DateOnly(2025, 12, 3),
            groups[2].Date);
    }

    [Fact]
    public async Task GetGroupedMessages_ExcludesDeletedMessages()
    {
        var (db, connection) =
            TestDbContextFactory.CreateInMemoryDbContext();

        await using var dbConnection = connection;
        await using var context = db;

        var id = await SeedAsync(db);

        var groups = await CreateService(db)
            .GetGroupedMessagesAsync(
                id,
                "UTC",
                cancellationToken: Ct);

        var messages = groups
            .SelectMany(group => group.Messages)
            .ToArray();

        Assert.Equal(5, messages.Length);

        Assert.DoesNotContain(
            groups,
            group => group.Date ==
                new DateOnly(2025, 12, 4));

        Assert.DoesNotContain(
            messages,
            message => message.Content ==
                "Deleted message");
    }

    [Fact]
    public async Task GetGroupedMessages_SupportsBeforePagination()
    {
        var (db, connection) =
            TestDbContextFactory.CreateInMemoryDbContext();

        await using var dbConnection = connection;
        await using var context = db;

        var id = await SeedAsync(db);

        var groups = await CreateService(db)
            .GetGroupedMessagesAsync(
                id,
                "UTC",
                limit: 2,
                beforeUtc: Utc(3),
                cancellationToken: Ct);

        var messages = groups
            .SelectMany(group => group.Messages)
            .ToArray();

        Assert.Equal(2, messages.Length);

        Assert.Equal(
            "Message 2",
            messages[0].Content);

        Assert.Equal(
            "Message 3",
            messages[1].Content);

        Assert.Single(groups);
    }

    [Fact]
    public async Task GetGroupedMessages_SupportsAfterPagination()
    {
        var (db, connection) =
            TestDbContextFactory.CreateInMemoryDbContext();

        await using var dbConnection = connection;
        await using var context = db;

        var id = await SeedAsync(db);

        var groups = await CreateService(db)
            .GetGroupedMessagesAsync(
                id,
                "UTC",
                limit: 2,
                afterUtc: Utc(2, 10),
                cancellationToken: Ct);

        var messages = groups
            .SelectMany(group => group.Messages)
            .ToArray();

        Assert.Equal(2, messages.Length);

        Assert.Equal(
            "Message 3",
            messages[0].Content);

        Assert.Equal(
            "Message 4",
            messages[1].Content);

        Assert.Equal(2, groups.Count);
    }

    [Fact]
    public async Task GetGroupedMessages_LimitAppliesToMessages()
    {
        var (db, connection) =
            TestDbContextFactory.CreateInMemoryDbContext();

        await using var dbConnection = connection;
        await using var context = db;

        var id = await SeedAsync(db);

        var groups = await CreateService(db)
            .GetGroupedMessagesAsync(
                id,
                "UTC",
                limit: 3,
                cancellationToken: Ct);

        var messages = groups
            .SelectMany(group => group.Messages)
            .ToArray();

        Assert.Equal(3, messages.Length);

        Assert.Equal(
            new[]
            {
                "Message 3",
                "Message 4",
                "Message 5"
            },
            messages.Select(message => message.Content));
    }

    [Fact]
    public async Task GetGroupedMessages_EmptyConversation()
    {
        var (db, connection) =
            TestDbContextFactory.CreateInMemoryDbContext();

        await using var dbConnection = connection;
        await using var context = db;

        var conversation = new Conversation(
            ConversationType.Direct);

        db.Conversations.Add(conversation);

        await db.SaveChangesAsync(Ct);

        var groups = await CreateService(db)
            .GetGroupedMessagesAsync(
                conversation.ConversationId,
                "UTC",
                cancellationToken: Ct);

        Assert.Empty(groups);
    }

    [Fact]
    public async Task Controller_Member_CanReadGroupedMessages()
    {
        using var services = CreateServices();

        var (db, connection) =
            TestDbContextFactory.CreateInMemoryDbContext();

        await using var dbConnection = connection;
        await using var context = db;

        var id = await SeedAsync(db);

        var controller = CreateController(
            db, services, "alice-id");

        var result = await controller.GetGroupedMessages(
            id,
            "UTC",
            cancellationToken: Ct);

        var ok = Assert.IsType<OkObjectResult>(
            result.Result);

        var groups = Assert.IsAssignableFrom<
            IReadOnlyList<MessageDateGroupResponse>>(
                ok.Value);

        Assert.Equal(3, groups.Count);

        Assert.Equal(
            5,
            groups.Sum(group => group.Messages.Count));
    }

    [Fact]
    public async Task Controller_NonMember_CannotReadGroupedMessages()
    {
        using var services = CreateServices();

        var (db, connection) =
            TestDbContextFactory.CreateInMemoryDbContext();

        await using var dbConnection = connection;
        await using var context = db;

        var id = await SeedAsync(db);

        var controller = CreateController(
            db, services, "stranger-id");

        var result = await controller.GetGroupedMessages(
            id,
            "UTC",
            cancellationToken: Ct);

        Assert.IsType<ForbidResult>(result.Result);
    }

    [Fact]
    public async Task Controller_Anonymous_CannotReadGroupedMessages()
    {
        using var services = CreateServices();

        var (db, connection) =
            TestDbContextFactory.CreateInMemoryDbContext();

        await using var dbConnection = connection;
        await using var context = db;

        var id = await SeedAsync(db);

        var controller = CreateController(
            db, services, null);

        var result = await controller.GetGroupedMessages(
            id,
            "UTC",
            cancellationToken: Ct);

        Assert.IsType<UnauthorizedResult>(result.Result);
    }

    [Fact]
    public async Task Controller_InvalidTimeZone_ReturnsBadRequest()
    {
        using var services = CreateServices();

        var (db, connection) =
            TestDbContextFactory.CreateInMemoryDbContext();

        await using var dbConnection = connection;
        await using var context = db;

        var id = await SeedAsync(db);

        var controller = CreateController(
            db, services, "alice-id");

        var result = await controller.GetGroupedMessages(
            id,
            "Invalid/TimeZone",
            cancellationToken: Ct);

        Assert.IsType<BadRequestObjectResult>(
            result.Result);
    }

    [Fact]
    public async Task Controller_OldEndpoint_RemainsCompatible()
    {
        using var services = CreateServices();

        var (db, connection) =
            TestDbContextFactory.CreateInMemoryDbContext();

        await using var dbConnection = connection;
        await using var context = db;

        var id = await SeedAsync(db);

        var controller = CreateController(
            db, services, "alice-id");

        var oldResult = await controller.GetMessages(
            id,
            cancellationToken: Ct);

        var groupedResult =
            await controller.GetGroupedMessages(
                id,
                "UTC",
                cancellationToken: Ct);

        var oldOk = Assert.IsType<OkObjectResult>(
            oldResult.Result);

        var groupedOk = Assert.IsType<OkObjectResult>(
            groupedResult.Result);

        var oldMessages = Assert.IsAssignableFrom<
            IReadOnlyList<MessageResponse>>(
                oldOk.Value);

        var groups = Assert.IsAssignableFrom<
            IReadOnlyList<MessageDateGroupResponse>>(
                groupedOk.Value);

        var groupedMessages = groups
            .SelectMany(group => group.Messages)
            .ToArray();

        Assert.Equal(5, oldMessages.Count);

        Assert.Equal(
            oldMessages.Select(message => message.MessageId),
            groupedMessages.Select(message => message.MessageId));
    }
}
