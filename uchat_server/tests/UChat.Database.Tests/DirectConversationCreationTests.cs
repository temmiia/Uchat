using System.Data.Common;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using UChat.Domain.Entities;
using UChat.Domain.Enums;
using UChat.Infrastructure.Data;
using UChat.Server.Controllers;
using UChat.Server.Hubs;
using UChat.Server.Services;

namespace UChat.Database.Tests;

public class DirectConversationCreationTests
{
    private static ServiceProvider CreateServices()
    {
        var services = new ServiceCollection();

        services.AddLogging();
        services.AddSignalR();

        return services.BuildServiceProvider();
    }

    [Fact]
    public async Task CreateDirect_CreatesTwoMemberships_AndReturnsExistingChatOnRepeat()
    {
        var cancellationToken = TestContext.Current.CancellationToken;

        using var services = CreateServices();

        var (context, connection) =
            TestDbContextFactory.CreateInMemoryDbContext();

        await using var dbConnection = connection;
        await using var db = context;

        await AddUsersAsync(db, cancellationToken);

        var created = await CreateController(db, "alice-id", services)
            .CreateDirect(new("  BOB  "), cancellationToken);

        var createdId = GetConversationId(
            created,
            StatusCodes.Status201Created);

        var repeated = await CreateController(db, "bob-id", services)
            .CreateDirect(new("alice"), cancellationToken);

        Assert.Equal(
            createdId,
            GetConversationId(repeated, StatusCodes.Status200OK));

        await AssertSingleDirectChatAsync(
            db,
            createdId,
            cancellationToken);
    }

    [Fact]
    public async Task CreateDirect_And_GetMyConversations_ReturnsTargetAvatarUrl()
    {
        var cancellationToken = TestContext.Current.CancellationToken;

        using var services = CreateServices();

        var (context, connection) =
            TestDbContextFactory.CreateInMemoryDbContext();

        await using var dbConnection = connection;
        await using var db = context;

        var alice = new User("alice-id", "alice", "Alice", "hash")
        {
            AvatarUrl = "http://localhost:5049/api/users/avatars/alice.png"
        };
        var bob = new User("bob-id", "bob", "Bob", "hash")
        {
            AvatarUrl = "http://localhost:5049/api/users/avatars/bob.png"
        };
        db.Users.AddRange(alice, bob);
        await db.SaveChangesAsync(cancellationToken);

        var controller = CreateController(db, "alice-id", services);
        var created = await controller.CreateDirect(new("bob"), cancellationToken);
        var response = Assert.IsType<ConversationsController.ConversationResponse>(
            Assert.IsAssignableFrom<ObjectResult>(created).Value);

        Assert.Equal("bob", response.TargetUsername);
        Assert.Equal("http://localhost:5049/api/users/avatars/bob.png", response.AvatarUrl);
        Assert.Equal("http://localhost:5049/api/users/avatars/bob.png", response.TargetAvatarUrl);

        var listResult = await controller.GetMyConversations(cancellationToken);
        var okResult = Assert.IsType<OkObjectResult>(listResult);
        var conversations = Assert.IsAssignableFrom<List<ConversationsController.ConversationResponse>>(okResult.Value);
        var chat = Assert.Single(conversations);
        Assert.Equal("bob", chat.TargetUsername);
        Assert.Equal("http://localhost:5049/api/users/avatars/bob.png", chat.AvatarUrl);
        Assert.Equal("http://localhost:5049/api/users/avatars/bob.png", chat.TargetAvatarUrl);
    }

    [Theory]
    [InlineData("   ", StatusCodes.Status400BadRequest)]
    [InlineData("ALICE", StatusCodes.Status400BadRequest)]
    [InlineData("unknown", StatusCodes.Status404NotFound)]
    public async Task CreateDirect_InvalidTarget_DoesNotWriteAnything(
        string username,
        int statusCode)
    {
        var cancellationToken = TestContext.Current.CancellationToken;

        using var services = CreateServices();

        var (context, connection) =
            TestDbContextFactory.CreateInMemoryDbContext();

        await using var dbConnection = connection;
        await using var db = context;

        await AddUsersAsync(db, cancellationToken);

        var result = await CreateController(db, "alice-id", services)
            .CreateDirect(new(username), cancellationToken);

        Assert.Equal(
            statusCode,
            Assert.IsAssignableFrom<ObjectResult>(result).StatusCode);

        Assert.False(
            await db.Conversations.AnyAsync(cancellationToken));

        Assert.False(
            await db.Members.AnyAsync(cancellationToken));
    }

    [Fact]
    public async Task CreateDirect_ConcurrentRequestsInOppositeDirections_ReturnTheSameChat()
    {
        var cancellationToken = TestContext.Current.CancellationToken;

        using var services = CreateServices();

        var directory =
            Directory.CreateTempSubdirectory("uchat-direct-");

        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(directory.FullName, "uchat.db"),
            Pooling = false
        }.ToString();

        try
        {
            await using var verifyDb = OpenContext();

            await DatabaseInitializer.InitializeAsync(
                verifyDb,
                cancellationToken);

            await AddUsersAsync(verifyDb, cancellationToken);

            var firstSave = new PauseBeforeSave();
            var secondTransaction = new ObserveTransactionStart();

            var first = RunRequestAsync(
                "alice-id",
                "bob",
                firstSave);

            Task<IActionResult> second;

            try
            {
                await firstSave.Reached.Task.WaitAsync(
                    TimeSpan.FromSeconds(10),
                    cancellationToken);

                second = RunRequestAsync(
                    "bob-id",
                    "alice",
                    secondTransaction);

                await secondTransaction.Reached.Task.WaitAsync(
                    TimeSpan.FromSeconds(10),
                    cancellationToken);
            }
            finally
            {
                firstSave.Resume.TrySetResult();
            }

            var results = await Task.WhenAll(first, second);

            var conversationId = GetConversationId(
                results[0],
                StatusCodes.Status201Created);

            Assert.Equal(
                conversationId,
                GetConversationId(
                    results[1],
                    StatusCodes.Status200OK));

            await AssertSingleDirectChatAsync(
                verifyDb,
                conversationId,
                cancellationToken);
        }
        finally
        {
            directory.Delete(recursive: true);
        }

        AppDbContext OpenContext(params IInterceptor[] interceptors) =>
            new(new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(connectionString)
                .AddInterceptors(interceptors)
                .Options);

        Task<IActionResult> RunRequestAsync(
            string accountId,
            string username,
            IInterceptor interceptor) =>
            Task.Run(async () =>
            {
                await using var db = OpenContext(interceptor);

                return await CreateController(db, accountId, services)
                    .CreateDirect(new(username), cancellationToken);

            }, cancellationToken);
    }

    private static ConversationsController CreateController(
        AppDbContext db,
        string accountId,
        IServiceProvider services)
    {
        var hubContext =
            services.GetRequiredService<IHubContext<ChatHub>>();

        var publisher = new ChatEventPublisher(hubContext);

        return new ConversationsController(db, publisher)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(
                        new ClaimsIdentity(
                            [
                                new Claim(
                                    JwtRegisteredClaimNames.Sub,
                                    accountId)
                            ],
                            "Test"))
                }
            }
        };
    }

    private static Task AddUsersAsync(
        AppDbContext db,
        CancellationToken cancellationToken)
    {
        db.Users.AddRange(
            new User("alice-id", "alice", "Alice", "hash"),
            new User("bob-id", "bob", "Bob", "hash"));

        return db.SaveChangesAsync(cancellationToken);
    }

    private static Guid GetConversationId(
        IActionResult result,
        int statusCode)
    {
        var response = Assert.IsAssignableFrom<ObjectResult>(result);

        Assert.Equal(statusCode, response.StatusCode);

        return Assert
            .IsType<ConversationsController.ConversationResponse>(
                response.Value)
            .ConversationId;
    }

    private static async Task AssertSingleDirectChatAsync(
        AppDbContext db,
        Guid conversationId,
        CancellationToken cancellationToken)
    {
        var conversation = Assert.Single(
            await db.Conversations
                .AsNoTracking()
                .Include(c => c.Members)
                .ToListAsync(cancellationToken));

        Assert.Equal(
            conversationId,
            conversation.ConversationId);

        Assert.Equal(
            ConversationType.Direct,
            conversation.Type);

        Assert.Equal(
            new[] { "alice-id", "bob-id" },
            conversation.Members
                .Select(m => m.AccountId)
                .Order());
    }

    private sealed class PauseBeforeSave : SaveChangesInterceptor
    {
        public TaskCompletionSource Reached { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Resume { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<InterceptionResult<int>>
            SavingChangesAsync(
                DbContextEventData eventData,
                InterceptionResult<int> result,
                CancellationToken cancellationToken = default)
        {
            Reached.TrySetResult();

            await Resume.Task.WaitAsync(cancellationToken);

            return result;
        }
    }

    private sealed class ObserveTransactionStart
        : DbTransactionInterceptor
    {
        public TaskCompletionSource Reached { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override ValueTask<InterceptionResult<DbTransaction>>
            TransactionStartingAsync(
                DbConnection connection,
                TransactionStartingEventData eventData,
                InterceptionResult<DbTransaction> result,
                CancellationToken cancellationToken = default)
        {
            Reached.TrySetResult();

            return ValueTask.FromResult(result);
        }
    }

    [Fact]
    public async Task CreateDirect_Handles_AtPrefix_And_SameInitiatorRepeat_Idempotently()
    {
        var ct = TestContext.Current.CancellationToken;
        using var services = CreateServices();

        var (db, connection) = TestDbContextFactory.CreateInMemoryDbContext();
        await using var _ = connection;
        await using var __ = db;

        await AddUsersAsync(db, ct);

        var aliceController = CreateController(db, "alice-id", services);

        var first = await aliceController.CreateDirect(new("  @BOB  "), ct);
        var firstId = GetConversationId(first, StatusCodes.Status201Created);

        var second = await aliceController.CreateDirect(new("bob"), ct);
        var secondId = GetConversationId(second, StatusCodes.Status200OK);

        Assert.Equal(firstId, secondId);
        await AssertSingleDirectChatAsync(db, firstId, ct);
    }

    [Fact]
    public async Task CreateDirect_NullTargetUsername_ReturnsBadRequest()
    {
        var ct = TestContext.Current.CancellationToken;
        using var services = CreateServices();
        var (db, connection) = TestDbContextFactory.CreateInMemoryDbContext();
        await using var _ = connection;
        await using var __ = db;

        var controller = CreateController(db, "alice-id", services);
        var result = await controller.CreateDirect(new(null!), ct);

        Assert.IsType<BadRequestObjectResult>(result);
    }

    [Fact]
    public async Task CreateDirect_Supports_NameIdentifierClaim_And_MixedCaseUsername()
    {
        var ct = TestContext.Current.CancellationToken;
        using var services = CreateServices();
        var (db, connection) = TestDbContextFactory.CreateInMemoryDbContext();
        await using var _ = connection;
        await using var __ = db;

        await AddUsersAsync(db, ct);

        var hubContext = services.GetRequiredService<IHubContext<ChatHub>>();
        var controller = new ConversationsController(db, new ChatEventPublisher(hubContext))
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(
                        new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "alice-id")], "Bearer"))
                }
            }
        };

        var result = await controller.CreateDirect(new("  bOb  "), ct);
        var conversationId = GetConversationId(result, StatusCodes.Status201Created);
        await AssertSingleDirectChatAsync(db, conversationId, ct);
    }
}
