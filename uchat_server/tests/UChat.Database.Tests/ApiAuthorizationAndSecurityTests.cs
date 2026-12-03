using System.IdentityModel.Tokens.Jwt;
using System.Reflection;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using UChat.Domain.Entities;
using UChat.Domain.Enums;
using UChat.Infrastructure.Data;
using UChat.Server.Controllers;
using UChat.Server.Hubs;
using UChat.Server.Services;

namespace UChat.Database.Tests;

public class ApiAuthorizationAndSecurityTests
{
    [Fact]
    public void All_ApiControllers_Except_Auth_Are_Protected_With_AuthorizeAttribute()
    {
        var serverAssembly = typeof(ConversationsController).Assembly;
        var allControllers = serverAssembly.GetTypes()
            .Where(t => typeof(ControllerBase).IsAssignableFrom(t) && !t.IsAbstract)
            .ToList();

        Assert.NotEmpty(allControllers);

        foreach (var controller in allControllers)
        {
            if (controller.Name == "AuthController")
            {
                continue;
            }

            var hasAuthorize = controller.GetCustomAttribute<AuthorizeAttribute>(inherit: true) is not null;
            Assert.True(hasAuthorize, $"Security breach: {controller.Name} is missing [Authorize] attribute.");
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task ConversationsController_Rejects_Missing_Or_Blank_Sub_Claim(string? subValue)
    {
        var ct = TestContext.Current.CancellationToken;
        var (db, connection) = TestDbContextFactory.CreateInMemoryDbContext();
        await using var _ = connection;
        await using var __ = db;

        using var services = CreateServices();

        var claims = subValue is null
            ? Array.Empty<Claim>()
            : new[] { new Claim(JwtRegisteredClaimNames.Sub, subValue) };

        var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, "Bearer"));
        var controller = CreateConversationsController(db, principal, services);

        Assert.IsType<UnauthorizedResult>(await controller.GetMyConversations(ct));
        Assert.IsType<UnauthorizedResult>(await controller.GetConversation(Guid.NewGuid(), ct));
        Assert.IsType<UnauthorizedResult>(await controller.CreateDirect(new("bob"), ct));
        Assert.IsType<UnauthorizedResult>(await controller.CreateGroup(new("Team", new[] { "bob" }), ct));
    }

    [Fact]
    public async Task ConversationsController_Blocks_ThirdParty_From_Viewing_Private_Chats()
    {
        var ct = TestContext.Current.CancellationToken;
        var (db, connection) = TestDbContextFactory.CreateInMemoryDbContext();
        await using var _ = connection;
        await using var __ = db;

        using var services = CreateServices();

        var alice = new User("acc_alice", "alice", "Alice", "hash1");
        var bob = new User("acc_bob", "bob", "Bob", "hash2");
        var eve = new User("acc_eve", "eve", "Eve", "hash3");
        db.Users.AddRange(alice, bob, eve);

        var directChat = new Conversation(ConversationType.Direct);
        db.Conversations.Add(directChat);
        db.Members.AddRange(
            new ConversationMember(directChat.ConversationId, alice.AccountId, MemberRole.Member),
            new ConversationMember(directChat.ConversationId, bob.AccountId, MemberRole.Member));
        await db.SaveChangesAsync(ct);

        var eveController = CreateConversationsController(db, CreatePrincipal("acc_eve"), services);

        Assert.IsType<NotFoundResult>(await eveController.GetConversation(directChat.ConversationId, ct));

        var myChatsOk = Assert.IsType<OkObjectResult>(await eveController.GetMyConversations(ct));
        var myChats = Assert.IsAssignableFrom<IEnumerable<ConversationsController.ConversationResponse>>(myChatsOk.Value);
        Assert.Empty(myChats);
    }

    private static ServiceProvider CreateServices()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSignalR();
        return services.BuildServiceProvider();
    }

    private static ClaimsPrincipal CreatePrincipal(string accountId) =>
        new(new ClaimsIdentity([new Claim(JwtRegisteredClaimNames.Sub, accountId)], "Bearer"));

    private static ConversationsController CreateConversationsController(
        AppDbContext db,
        ClaimsPrincipal principal,
        IServiceProvider services)
    {
        var hubContext = services.GetRequiredService<IHubContext<ChatHub>>();
        var publisher = new ChatEventPublisher(hubContext);

        return new ConversationsController(db, publisher)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext { User = principal }
            }
        };
    }
}
