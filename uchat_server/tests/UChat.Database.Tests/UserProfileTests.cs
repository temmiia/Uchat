using UChat.Application.Users;
using UChat.Domain.Entities;
using UChat.Infrastructure.Repositories;

namespace UChat.Database.Tests;

public class UserProfileTests
{
    [Fact]
    public async Task GetProfileByAccountId_WhenUserExists_ReturnsProfile()
    {
        var ct = TestContext.Current.CancellationToken;
        var (context, connection) = TestDbContextFactory.CreateInMemoryDbContext();
        await using var _ = connection;
        await using var __ = context;

        var user = new User("acc_profile_1", "profile_alice", "Alice P", "hash123")
        {
            Bio = "Hello world",
            AvatarUrl = "https://example.com/alice.png"
        };
        context.Users.Add(user);
        await context.SaveChangesAsync(ct);

        var repo = new EfUserRepository(context);
        var service = new UserProfileService(repo);

        var profile = await service.GetProfileByAccountIdAsync("acc_profile_1", ct);

        Assert.NotNull(profile);
        Assert.Equal("acc_profile_1", profile.AccountId);
        Assert.Equal("profile_alice", profile.Username);
        Assert.Equal("Alice P", profile.DisplayName);
        Assert.Equal("Hello world", profile.Bio);
        Assert.Equal("https://example.com/alice.png", profile.AvatarUrl);
    }

    [Fact]
    public async Task GetProfileByAccountId_WhenUserNotFound_ReturnsNull()
    {
        var ct = TestContext.Current.CancellationToken;
        var (context, connection) = TestDbContextFactory.CreateInMemoryDbContext();
        await using var _ = connection;
        await using var __ = context;

        var repo = new EfUserRepository(context);
        var service = new UserProfileService(repo);

        var profile = await service.GetProfileByAccountIdAsync("non_existent", ct);
        Assert.Null(profile);
    }

    [Fact]
    public async Task GetProfileByUsername_StripsAtSymbol_CaseInsensitive()
    {
        var ct = TestContext.Current.CancellationToken;
        var (context, connection) = TestDbContextFactory.CreateInMemoryDbContext();
        await using var _ = connection;
        await using var __ = context;

        var user = new User("acc_profile_2", "bob_ross", "Bob R", "hash456");
        context.Users.Add(user);
        await context.SaveChangesAsync(ct);

        var repo = new EfUserRepository(context);
        var service = new UserProfileService(repo);

        var profile = await service.GetProfileByUsernameAsync("@BOB_ROSS", ct);

        Assert.NotNull(profile);
        Assert.Equal("acc_profile_2", profile.AccountId);
        Assert.Equal("bob_ross", profile.Username);
    }

    [Fact]
    public async Task UpdateProfile_UpdatesDisplayName_Bio_AndAvatarUrl()
    {
        var ct = TestContext.Current.CancellationToken;
        var (context, connection) = TestDbContextFactory.CreateInMemoryDbContext();
        await using var _ = connection;
        await using var __ = context;

        var user = new User("acc_update_1", "update_user", "Old Name", "hash789");
        context.Users.Add(user);
        await context.SaveChangesAsync(ct);

        var repo = new EfUserRepository(context);
        var service = new UserProfileService(repo);

        var request = new UpdateProfileRequest(
            DisplayName: "New Name",
            Bio: "Updated Bio information",
            AvatarUrl: "/avatars/acc_update_1_123.png");

        var updated = await service.UpdateProfileAsync("acc_update_1", request, ct);

        Assert.Equal("New Name", updated.DisplayName);
        Assert.Equal("Updated Bio information", updated.Bio);
        Assert.Equal("/avatars/acc_update_1_123.png", updated.AvatarUrl);
        Assert.NotNull(updated.UpdatedAtUtc);

        // Verify database persistence
        var userInDb = await repo.GetByAccountIdAsync("acc_update_1", ct);
        Assert.NotNull(userInDb);
        Assert.Equal("New Name", userInDb.DisplayName);
        Assert.Equal("Updated Bio information", userInDb.Bio);
        Assert.Equal("/avatars/acc_update_1_123.png", userInDb.AvatarUrl);
    }

    [Fact]
    public async Task UpdateProfile_WhenUserNotFound_ThrowsKeyNotFoundException()
    {
        var ct = TestContext.Current.CancellationToken;
        var (context, connection) = TestDbContextFactory.CreateInMemoryDbContext();
        await using var _ = connection;
        await using var __ = context;

        var repo = new EfUserRepository(context);
        var service = new UserProfileService(repo);

        await Assert.ThrowsAsync<KeyNotFoundException>(async () =>
        {
            await service.UpdateProfileAsync("missing_acc", new UpdateProfileRequest(DisplayName: "Test"), ct);
        });
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task UpdateProfile_WithEmptyDisplayName_ThrowsArgumentException(string invalidName)
    {
        var ct = TestContext.Current.CancellationToken;
        var (context, connection) = TestDbContextFactory.CreateInMemoryDbContext();
        await using var _ = connection;
        await using var __ = context;

        var user = new User("acc_val_1", "val_user", "Original", "hash");
        context.Users.Add(user);
        await context.SaveChangesAsync(ct);

        var repo = new EfUserRepository(context);
        var service = new UserProfileService(repo);

        await Assert.ThrowsAsync<ArgumentException>(async () =>
        {
            await service.UpdateProfileAsync("acc_val_1", new UpdateProfileRequest(DisplayName: invalidName), ct);
        });
    }

    [Fact]
    public async Task UpdateProfile_WithTooLongBio_ThrowsArgumentException()
    {
        var ct = TestContext.Current.CancellationToken;
        var (context, connection) = TestDbContextFactory.CreateInMemoryDbContext();
        await using var _ = connection;
        await using var __ = context;

        var user = new User("acc_val_2", "bio_user", "Original", "hash");
        context.Users.Add(user);
        await context.SaveChangesAsync(ct);

        var repo = new EfUserRepository(context);
        var service = new UserProfileService(repo);

        var tooLongBio = new string('x', 257);

        await Assert.ThrowsAsync<ArgumentException>(async () =>
        {
            await service.UpdateProfileAsync("acc_val_2", new UpdateProfileRequest(Bio: tooLongBio), ct);
        });
    }

    [Fact]
    public async Task UpdateAvatarUrl_PersistsNewAvatarUrl()
    {
        var ct = TestContext.Current.CancellationToken;
        var (context, connection) = TestDbContextFactory.CreateInMemoryDbContext();
        await using var _ = connection;
        await using var __ = context;

        var user = new User("acc_avatar_1", "avatar_user", "Avatar User", "hash");
        context.Users.Add(user);
        await context.SaveChangesAsync(ct);

        var repo = new EfUserRepository(context);
        var service = new UserProfileService(repo);

        var result = await service.UpdateAvatarUrlAsync("acc_avatar_1", "/api/users/avatars/avatar_1.png", ct);

        Assert.Equal("/api/users/avatars/avatar_1.png", result.AvatarUrl);

        var inDb = await repo.GetByAccountIdAsync("acc_avatar_1", ct);
        Assert.NotNull(inDb);
        Assert.Equal("/api/users/avatars/avatar_1.png", inDb.AvatarUrl);
    }
}
