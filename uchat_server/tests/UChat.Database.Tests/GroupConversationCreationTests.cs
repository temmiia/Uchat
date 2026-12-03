using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using UChat.Domain.Entities;
using UChat.Domain.Enums;
using UChat.Infrastructure.Data;
using UChat.Server.Controllers;
using UChat.Server.Hubs;
using UChat.Server.Services;

namespace UChat.Database.Tests;

public class GroupConversationCreationTests
{
    [Fact]
    public async Task CreateGroup_CreatesOwnerAndMembers()
    {
        var ct = TestContext.Current.CancellationToken;

        var (db, connection) =
            TestDbContextFactory.CreateInMemoryDbContext();

        await using var connectionScope = connection;
        await using var dbScope = db;

        using var services = CreateServices();

        await AddUsersAsync(db, ct);

        var controller = CreateController(
            db,
            "acc_alice",
            services);

        var result = await controller.CreateGroup(
            new ConversationsController.CreateGroupRequest(
                "Developers",
                new[] { "bob", "charlie" }),
            ct);

        var created = Assert.IsType<ObjectResult>(result);

        Assert.Equal(
            StatusCodes.Status201Created,
            created.StatusCode);

        var response = Assert.IsType<
            ConversationsController.ConversationResponse>(
                created.Value);

        Assert.Equal("Group", response.Type);
        Assert.Equal("Developers", response.DisplayName);
        Assert.Equal("Owner", response.MyRole);

        var conversation = await db.Conversations
            .AsNoTracking()
            .Include(c => c.Members)
            .SingleAsync(ct);

        Assert.Equal(
            ConversationType.Group,
            conversation.Type);

        Assert.Equal(
            response.ConversationId,
            conversation.ConversationId);

        Assert.Equal(3, conversation.Members.Count);

        var owner = Assert.Single(
    conversation.Members,
    m => m.Role == MemberRole.Owner);

        Assert.Equal("acc_alice", owner.AccountId);

        Assert.Contains(
            conversation.Members,
            m => m.AccountId == "acc_bob"
                 && m.Role == MemberRole.Member);

        Assert.Contains(
            conversation.Members,
            m => m.AccountId == "acc_charlie"
                 && m.Role == MemberRole.Member);
    }

    [Fact]
    public async Task CreateGroup_IgnoresDuplicateMembers()
    {
        var ct = TestContext.Current.CancellationToken;

        var (db, connection) =
            TestDbContextFactory.CreateInMemoryDbContext();

        await using var connectionScope = connection;
        await using var dbScope = db;

        using var services = CreateServices();

        await AddUsersAsync(db, ct);

        var controller = CreateController(
            db,
            "acc_alice",
            services);

        var result = await controller.CreateGroup(
            new ConversationsController.CreateGroupRequest(
                "Test group",
                new[]
                {
                    "bob",
                    "BOB",
                    " bob ",
                    "alice",
                    "ALICE"
                }),
            ct);

        var created = Assert.IsType<ObjectResult>(result);

        Assert.Equal(
            StatusCodes.Status201Created,
            created.StatusCode);

        var members = await db.Members
            .AsNoTracking()
            .ToListAsync(ct);

        Assert.Equal(2, members.Count);

        Assert.Single(
    members,
    m => m.Role == MemberRole.Owner);

        Assert.Single(
            members,
            m => m.AccountId == "acc_bob");

        Assert.Single(
            members,
            m => m.AccountId == "acc_alice");
    }

    [Fact]
    public async Task CreateGroup_UnknownUser_DoesNotSaveGroup()
    {
        var ct = TestContext.Current.CancellationToken;

        var (db, connection) =
            TestDbContextFactory.CreateInMemoryDbContext();

        await using var connectionScope = connection;
        await using var dbScope = db;

        using var services = CreateServices();

        await AddUsersAsync(db, ct);

        var controller = CreateController(
            db,
            "acc_alice",
            services);

        var result = await controller.CreateGroup(
            new ConversationsController.CreateGroupRequest(
                "Invalid group",
                new[] { "bob", "unknown_user" }),
            ct);

        Assert.IsType<NotFoundObjectResult>(result);

        Assert.False(
            await db.Conversations.AnyAsync(ct));

        Assert.False(
            await db.Members.AnyAsync(ct));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task CreateGroup_EmptyTitle_IsRejected(
        string title)
    {
        var ct = TestContext.Current.CancellationToken;

        var (db, connection) =
            TestDbContextFactory.CreateInMemoryDbContext();

        await using var connectionScope = connection;
        await using var dbScope = db;

        using var services = CreateServices();

        await AddUsersAsync(db, ct);

        var controller = CreateController(
            db,
            "acc_alice",
            services);

        var result = await controller.CreateGroup(
            new ConversationsController.CreateGroupRequest(
                title,
                new[] { "bob" }),
            ct);

        Assert.IsType<BadRequestObjectResult>(result);

        Assert.False(
            await db.Conversations.AnyAsync(ct));

        Assert.False(
            await db.Members.AnyAsync(ct));
    }

    [Fact]
    public async Task CreateGroup_WithoutMembers_IsRejected()
    {
        var ct = TestContext.Current.CancellationToken;

        var (db, connection) =
            TestDbContextFactory.CreateInMemoryDbContext();

        await using var connectionScope = connection;
        await using var dbScope = db;

        using var services = CreateServices();

        await AddUsersAsync(db, ct);

        var controller = CreateController(
            db,
            "acc_alice",
            services);

        var result = await controller.CreateGroup(
            new ConversationsController.CreateGroupRequest(
                "Empty group",
                Array.Empty<string>()),
            ct);

        Assert.IsType<BadRequestObjectResult>(result);

        Assert.False(
            await db.Conversations.AnyAsync(ct));

        Assert.False(
            await db.Members.AnyAsync(ct));
    }

    [Fact]
    public async Task GetConversation_ReturnsCorrectRole()
    {
        var ct = TestContext.Current.CancellationToken;

        var (db, connection) =
            TestDbContextFactory.CreateInMemoryDbContext();

        await using var connectionScope = connection;
        await using var dbScope = db;

        using var services = CreateServices();

        await AddUsersAsync(db, ct);

        var ownerController = CreateController(
            db,
            "acc_alice",
            services);

        var result = await ownerController.CreateGroup(
            new ConversationsController.CreateGroupRequest(
                "Developers",
                new[] { "bob" }),
            ct);

        var created = Assert.IsType<ObjectResult>(result);

        var group = Assert.IsType<
            ConversationsController.ConversationResponse>(
                created.Value);

        var memberController = CreateController(
            db,
            "acc_bob",
            services);

        var memberResult =
            await memberController.GetConversation(
                group.ConversationId,
                ct);

        var memberOk =
            Assert.IsType<OkObjectResult>(memberResult);

        var memberResponse = Assert.IsType<
            ConversationsController.ConversationResponse>(
                memberOk.Value);

        Assert.Equal("Member", memberResponse.MyRole);

        var ownerResult =
            await ownerController.GetConversation(
                group.ConversationId,
                ct);

        var ownerOk =
            Assert.IsType<OkObjectResult>(ownerResult);

        var ownerResponse = Assert.IsType<
            ConversationsController.ConversationResponse>(
                ownerOk.Value);

        Assert.Equal("Owner", ownerResponse.MyRole);
    }

    [Fact]
    public async Task GetConversation_NonMember_CannotAccessGroup()
    {
        var ct = TestContext.Current.CancellationToken;

        var (db, connection) =
            TestDbContextFactory.CreateInMemoryDbContext();

        await using var connectionScope = connection;
        await using var dbScope = db;

        using var services = CreateServices();

        await AddUsersAsync(db, ct);

        var ownerController = CreateController(
            db,
            "acc_alice",
            services);

        var result = await ownerController.CreateGroup(
            new ConversationsController.CreateGroupRequest(
                "Private group",
                new[] { "bob" }),
            ct);

        var created = Assert.IsType<ObjectResult>(result);

        var group = Assert.IsType<
            ConversationsController.ConversationResponse>(
                created.Value);

        var outsiderController = CreateController(
            db,
            "acc_charlie",
            services);

        var outsiderResult =
            await outsiderController.GetConversation(
                group.ConversationId,
                ct);

        Assert.IsType<NotFoundResult>(outsiderResult);

        var listResult =
            await outsiderController.GetMyConversations(ct);

        var listOk =
            Assert.IsType<OkObjectResult>(listResult);

        var conversations = Assert.IsAssignableFrom<
            IEnumerable<
                ConversationsController.ConversationResponse>>(
                    listOk.Value);

        Assert.Empty(conversations);
    }

    private static ServiceProvider CreateServices()
    {
        var services = new ServiceCollection();

        services.AddLogging();
        services.AddSignalR();

        return services.BuildServiceProvider();
    }

    private static ConversationsController CreateController(
        AppDbContext db,
        string accountId,
        IServiceProvider services)
    {
        var hubContext =
            services.GetRequiredService<IHubContext<ChatHub>>();

        var publisher =
            new ChatEventPublisher(hubContext);

        return new ConversationsController(db, publisher)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(
                        new ClaimsIdentity(
                            new[]
                            {
                                new Claim(
                                    JwtRegisteredClaimNames.Sub,
                                    accountId)
                            },
                            "Test"))
                }
            }
        };
    }

    private static async Task AddUsersAsync(
        AppDbContext db,
        CancellationToken cancellationToken)
    {
        db.Users.AddRange(
            new User(
                "acc_alice",
                "alice",
                "Alice",
                "hash"),

            new User(
                "acc_bob",
                "bob",
                "Bob",
                "hash"),

            new User(
                "acc_charlie",
                "charlie",
                "Charlie",
                "hash"));

        await db.SaveChangesAsync(cancellationToken);
    }

    [Fact]
    public async Task CreateGroup_WithOnlyCreatorInMembersList_IsRejected()
    {
        var ct = TestContext.Current.CancellationToken;
        var (db, connection) = TestDbContextFactory.CreateInMemoryDbContext();
        await using var _ = connection;
        await using var __ = db;

        using var services = CreateServices();
        await AddUsersAsync(db, ct);

        var controller = CreateController(db, "acc_alice", services);

        var result = await controller.CreateGroup(
            new ConversationsController.CreateGroupRequest("Solo group", new[] { "alice", "  ALICE  " }),
            ct);

        Assert.IsType<BadRequestObjectResult>(result);
        Assert.False(await db.Conversations.AnyAsync(ct));
    }

    [Fact]
    public async Task CreateGroup_NullTitleOrNullMembers_IsRejected()
    {
        var ct = TestContext.Current.CancellationToken;
        var (db, connection) = TestDbContextFactory.CreateInMemoryDbContext();
        await using var _ = connection;
        await using var __ = db;

        using var services = CreateServices();
        await AddUsersAsync(db, ct);

        var controller = CreateController(db, "acc_alice", services);

        var nullTitleResult = await controller.CreateGroup(
            new ConversationsController.CreateGroupRequest(null!, new[] { "bob" }),
            ct);
        var nullMembersResult = await controller.CreateGroup(
            new ConversationsController.CreateGroupRequest("Valid Title", null!),
            ct);

        Assert.IsType<BadRequestObjectResult>(nullTitleResult);
        Assert.IsType<BadRequestObjectResult>(nullMembersResult);
        Assert.False(await db.Conversations.AnyAsync(ct));
    }

    [Fact]
    public async Task CreateGroup_TitleLengthBoundary_128Succeeds_129Rejected()
    {
        var ct = TestContext.Current.CancellationToken;
        var (db, connection) = TestDbContextFactory.CreateInMemoryDbContext();
        await using var _ = connection;
        await using var __ = db;

        using var services = CreateServices();
        await AddUsersAsync(db, ct);
        var controller = CreateController(db, "acc_alice", services);

        var maxTitle = new string('T', 128);
        var okResult = await controller.CreateGroup(new(maxTitle, new[] { "bob" }), ct);
        Assert.Equal(StatusCodes.Status201Created, Assert.IsType<ObjectResult>(okResult).StatusCode);

        var tooLongTitle = new string('T', 129);
        var badResult = await controller.CreateGroup(new(tooLongTitle, new[] { "bob" }), ct);
        Assert.IsType<BadRequestObjectResult>(badResult);
    }

    [Fact]
    public async Task CreateGroup_MemberLimitBoundary_100TotalSucceeds_101TotalRejected()
    {
        var ct = TestContext.Current.CancellationToken;
        var (db, connection) = TestDbContextFactory.CreateInMemoryDbContext();
        await using var _ = connection;
        await using var __ = db;

        using var services = CreateServices();
        db.Users.Add(new User("acc_owner", "owner", "Owner", "hash"));

        var usernames = new List<string>();
        for (int i = 1; i <= 100; i++)
        {
            var uname = $"member_{i:D3}";
            usernames.Add(uname);
            db.Users.Add(new User($"acc_m_{i:D3}", uname, $"Member {i}", "hash"));
        }
        await db.SaveChangesAsync(ct);

        var controller = CreateController(db, "acc_owner", services);

        // 100 invitees + 1 owner = 101 participants -> rejected
        var overLimitResult = await controller.CreateGroup(new("Too Big Group", usernames.ToArray()), ct);
        Assert.IsType<BadRequestObjectResult>(overLimitResult);
        Assert.False(await db.Conversations.AnyAsync(ct));

        // 99 invitees + 1 owner = 100 participants -> allowed
        var exactLimitResult = await controller.CreateGroup(new("Max Size Group", usernames.Take(99).ToArray()), ct);
        Assert.Equal(StatusCodes.Status201Created, Assert.IsType<ObjectResult>(exactLimitResult).StatusCode);
        Assert.Equal(100, await db.Members.CountAsync(ct));
    }

    [Fact]
    public async Task CreateGroup_DeletedOwnerAccountInToken_ReturnsUnauthorized()
    {
        var ct = TestContext.Current.CancellationToken;
        var (db, connection) = TestDbContextFactory.CreateInMemoryDbContext();
        await using var _ = connection;
        await using var __ = db;

        using var services = CreateServices();
        await AddUsersAsync(db, ct);

        // The token contains a user ID that is not in the database
        var ghostController = CreateController(db, "acc_deleted_ghost", services);
        var result = await ghostController.CreateGroup(new("Ghost Group", new[] { "bob" }), ct);

        Assert.IsType<UnauthorizedResult>(result);
        Assert.False(await db.Conversations.AnyAsync(ct));
    }

    [Fact]
    public async Task CreateGroup_FiltersNullAndBlankEntries_AlongsideValidUsernames()
    {
        var ct = TestContext.Current.CancellationToken;
        var (db, connection) = TestDbContextFactory.CreateInMemoryDbContext();
        await using var _ = connection;
        await using var __ = db;

        using var services = CreateServices();
        await AddUsersAsync(db, ct);
        var controller = CreateController(db, "acc_alice", services);

        var result = await controller.CreateGroup(
            new("Clean Group", new[] { null!, "", "   ", "bob", "  CHARLIE  " }),
            ct);

        Assert.Equal(StatusCodes.Status201Created, Assert.IsType<ObjectResult>(result).StatusCode);
        Assert.Equal(3, await db.Members.CountAsync(ct));
    }

    [Fact]
    public async Task GetMyConversations_ReturnsMixedDirectAndGroupChats_OrderedByNewestFirst()
    {
        var ct = TestContext.Current.CancellationToken;
        var (db, connection) = TestDbContextFactory.CreateInMemoryDbContext();
        await using var _ = connection;
        await using var __ = db;

        using var services = CreateServices();
        await AddUsersAsync(db, ct);
        var aliceController = CreateController(db, "acc_alice", services);

        var directRes = await aliceController.CreateDirect(new("bob"), ct);
        var directId = Assert.IsType<ConversationsController.ConversationResponse>(
            Assert.IsType<ObjectResult>(directRes).Value).ConversationId;

        await Task.Delay(15, ct);

        var groupRes = await aliceController.CreateGroup(new("Dev Chat", new[] { "bob", "charlie" }), ct);
        var groupId = Assert.IsType<ConversationsController.ConversationResponse>(
            Assert.IsType<ObjectResult>(groupRes).Value).ConversationId;

        var listOk = Assert.IsType<OkObjectResult>(await aliceController.GetMyConversations(ct));
        var chats = Assert.IsAssignableFrom<IEnumerable<ConversationsController.ConversationResponse>>(listOk.Value).ToList();

        Assert.Equal(2, chats.Count);
        Assert.Equal(groupId, chats[0].ConversationId);
        Assert.Equal("Group", chats[0].Type);
        Assert.Equal("Dev Chat", chats[0].DisplayName);
        Assert.Null(chats[0].TargetUsername);
        Assert.Equal("Owner", chats[0].MyRole);

        Assert.Equal(directId, chats[1].ConversationId);
        Assert.Equal("Direct", chats[1].Type);
        Assert.Equal("Bob", chats[1].DisplayName);
        Assert.Equal("bob", chats[1].TargetUsername);
        Assert.Equal("Member", chats[1].MyRole);
    }
}
