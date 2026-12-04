using UChat.Application.Users;
using UChat.Domain.Entities;
using UChat.Infrastructure.Repositories;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using UChat.Server.Controllers;
using UChat.Server.Hubs;
using UChat.Server.Services;

namespace UChat.Database.Tests;

public class UserSearchTests
{
    [Fact]
    public async Task SearchByUsernameAsync_Finds_Users_Matching_Query_Case_Insensitive()
    {
        var (context, connection) = TestDbContextFactory.CreateInMemoryDbContext();
        await using var _ = connection;
        await using var __ = context;

        var user1 = new User("acc_1", "alex_dev", "Alex Developer", "hash1");
        var user2 = new User("acc_2", "alexander_p", "Alexander P", "hash2");
        var user3 = new User("acc_3", "bob_ross", "Bob Ross", "hash3");

        context.Users.AddRange(user1, user2, user3);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        var repo = new EfUserRepository(context);
        var searchService = new SearchUsersService(repo);

        // Search for "ALEX" in uppercase - should match both alex_dev and alexander_p
        var results = await searchService.SearchAsync("ALEX", limit: 10, TestContext.Current.CancellationToken);

        Assert.Equal(2, results.Count);
        Assert.Contains(results, r => r.UserName == "alex_dev");
        Assert.Contains(results, r => r.UserName == "alexander_p");
        Assert.DoesNotContain(results, r => r.UserName == "bob_ross");
    }

    [Fact]
    public async Task SearchByUsernameAsync_Handles_At_Prefix_Correctly()
    {
        var (context, connection) = TestDbContextFactory.CreateInMemoryDbContext();
        await using var _ = connection;
        await using var __ = context;

        var user = new User("acc_4", "charlie", "Charlie", "hash");
        context.Users.Add(user);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        var repo = new EfUserRepository(context);
        var searchService = new SearchUsersService(repo);

        // Search with "@charlie" prefix should resolve to "charlie"
        var results = await searchService.SearchAsync("@charlie", limit: 10, TestContext.Current.CancellationToken);

        Assert.Single(results);
        Assert.Equal("charlie", results[0].UserName);
        Assert.Equal("acc_4", results[0].AccountId);
    }

    [Fact]
    public async Task SearchByUsernameAsync_Respects_Limit()
    {
        var (context, connection) = TestDbContextFactory.CreateInMemoryDbContext();
        await using var _ = connection;
        await using var __ = context;

        for (int i = 1; i <= 10; i++)
        {
            context.Users.Add(new User($"acc_{i}", $"testuser_{i:D2}", $"User {i}", "hash"));
        }
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        var repo = new EfUserRepository(context);
        var searchService = new SearchUsersService(repo);

        var results = await searchService.SearchAsync("testuser", limit: 3, TestContext.Current.CancellationToken);

        Assert.Equal(3, results.Count);
    }

    [Fact]
    public async Task SearchByUsernameAsync_Returns_Empty_For_Empty_Or_Whitespace_Query()
    {
        var (context, connection) = TestDbContextFactory.CreateInMemoryDbContext();
        await using var _ = connection;
        await using var __ = context;

        var repo = new EfUserRepository(context);
        var searchService = new SearchUsersService(repo);

        var resultsEmpty = await searchService.SearchAsync("", limit: 10, TestContext.Current.CancellationToken);
        var resultsSpaces = await searchService.SearchAsync("   ", limit: 10, TestContext.Current.CancellationToken);
        var resultsAtOnly = await searchService.SearchAsync("@", limit: 10, TestContext.Current.CancellationToken);

        Assert.Empty(resultsEmpty);
        Assert.Empty(resultsSpaces);
        Assert.Empty(resultsAtOnly);
    }

    [Theory]
    [InlineData("%")]
    [InlineData("_")]
    [InlineData("%%__")]
    public async Task SearchByUsernameAsync_Does_Not_Treat_Sql_Wildcards_As_MatchAll(string wildcardQuery)
    {
        var ct = TestContext.Current.CancellationToken;
        var (context, connection) = TestDbContextFactory.CreateInMemoryDbContext();
        await using var _ = connection;
        await using var __ = context;

        context.Users.AddRange(
            new User("acc_1", "alice", "Alice", "hash1"),
            new User("acc_2", "bobdev", "Bob", "hash2"));
        await context.SaveChangesAsync(ct);

        var searchService = new SearchUsersService(new EfUserRepository(context));
        var results = await searchService.SearchAsync(wildcardQuery, limit: 10, ct);

        Assert.Empty(results);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("@@@")]
    [InlineData("   @   ")]
    public async Task SearchByUsernameAsync_Handles_Null_And_Multiple_At_Prefixes(string? query)
    {
        var ct = TestContext.Current.CancellationToken;
        var (context, connection) = TestDbContextFactory.CreateInMemoryDbContext();
        await using var _ = connection;
        await using var __ = context;

        context.Users.Add(new User("acc_1", "charlie", "Charlie", "hash1"));
        await context.SaveChangesAsync(ct);

        var searchService = new SearchUsersService(new EfUserRepository(context));
        var results = await searchService.SearchAsync(query!, limit: 10, ct);

        Assert.Empty(results);
    }

    [Fact]
    public async Task SearchByUsernameAsync_Trims_Spaces_Around_At_Prefix()
    {
        var ct = TestContext.Current.CancellationToken;
        var (context, connection) = TestDbContextFactory.CreateInMemoryDbContext();
        await using var _ = connection;
        await using var __ = context;

        context.Users.Add(new User("acc_1", "charlie", "Charlie", "hash1"));
        await context.SaveChangesAsync(ct);

        var searchService = new SearchUsersService(new EfUserRepository(context));
        var results = await searchService.SearchAsync("   @CHARLIE   ", limit: 10, ct);

        Assert.Single(results);
        Assert.Equal("charlie", results[0].UserName);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task SearchByUsernameAsync_NonPositiveLimit_ReturnsEmptyOrThrows(int invalidLimit)
    {
        var ct = TestContext.Current.CancellationToken;
        var (context, connection) = TestDbContextFactory.CreateInMemoryDbContext();
        await using var _ = connection;
        await using var __ = context;

        context.Users.Add(new User("acc_1", "alice", "Alice", "hash1"));
        await context.SaveChangesAsync(ct);

        var searchService = new SearchUsersService(new EfUserRepository(context));

        try
        {
            var results = await searchService.SearchAsync("alice", limit: invalidLimit, ct);
            Assert.Empty(results);
        }
        catch (ArgumentOutOfRangeException)
        {
            // A contract is also valid with a negative or zero limit
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(101)]
    public async Task UsersController_Search_OutOfRangeLimit_DefaultsTo20(
    int outOfRangeLimit)
    {
        var ct = TestContext.Current.CancellationToken;
        var (context, connection) =
            TestDbContextFactory.CreateInMemoryDbContext();

        await using var _ = connection;
        await using var __ = context;

        for (int i = 1; i <= 25; i++)
        {
            context.Users.Add(new User(
                $"acc_{i:D2}",
                $"dev_user_{i:D2}",
                $"Dev {i}",
                "hash"));
        }

        await context.SaveChangesAsync(ct);

        var repository = new EfUserRepository(context);
        var searchService = new SearchUsersService(repository);
        var profileService = new UserProfileService(repository);

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSignalR();

        await using var provider = services.BuildServiceProvider();

        var hubContext =
            provider.GetRequiredService<IHubContext<ChatHub>>();

        var publisher = new ChatEventPublisher(hubContext);

        var controller = new UsersController(
            searchService,
            profileService,
            publisher,
            NullLogger<UsersController>.Instance);

        var actionResult = await controller.Search(
            "dev_user",
            limit: outOfRangeLimit,
            ct);

        var okResult =
            Assert.IsType<Microsoft.AspNetCore.Mvc.OkObjectResult>(
                actionResult.Result);

        var users =
            Assert.IsAssignableFrom<IReadOnlyList<UserSearchResult>>(
                okResult.Value);

        Assert.Equal(20, users.Count);
    }
}
