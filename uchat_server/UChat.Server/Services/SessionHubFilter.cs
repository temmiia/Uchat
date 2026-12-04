using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;

namespace UChat.Server.Services;

public sealed class SessionHubFilter : IHubFilter
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly SessionConnectionRegistry _registry;

    public SessionHubFilter(
        IServiceScopeFactory scopeFactory,
        SessionConnectionRegistry registry)
    {
        _scopeFactory = scopeFactory;
        _registry = registry;
    }

    private static (string AccountId, Guid SessionId)?
        GetSession(HubCallerContext context)
    {
        var accountId = context.User?.FindFirstValue(
            JwtRegisteredClaimNames.Sub);

        var rawSessionId =
            context.User?.FindFirstValue("sid");

        if (string.IsNullOrWhiteSpace(accountId) ||
            !Guid.TryParse(rawSessionId, out var sessionId) ||
            sessionId == Guid.Empty)
        {
            return null;
        }

        return (accountId, sessionId);
    }

    private async Task ValidateAsync(
        HubCallerContext context)
    {
        var identity = GetSession(context);

        if (identity is null)
        {
            context.Abort();
            throw new HubException("Invalid session.");
        }

        var (accountId, sessionId) = identity.Value;

        await using var scope =
            _scopeFactory.CreateAsyncScope();

        var sessions = scope.ServiceProvider
            .GetRequiredService<AccountSessionService>();

        var ct = context.ConnectionAborted;

        if (!await sessions.IsActiveAsync(
                accountId, sessionId, ct))
        {
            context.Abort();

            throw new HubException(
                "Session expired or revoked.");
        }

        await sessions.TouchAsync(
            accountId, sessionId, ct);
    }

    public async ValueTask<object?> InvokeMethodAsync(
        HubInvocationContext invocationContext,
        Func<HubInvocationContext,
            ValueTask<object?>> next)
    {
        await ValidateAsync(invocationContext.Context);

        return await next(invocationContext);
    }

    public async Task OnConnectedAsync(
        HubLifetimeContext context,
        Func<HubLifetimeContext, Task> next)
    {
        var caller = context.Context;
        var identity = GetSession(caller);

        if (identity is null)
        {
            caller.Abort();
            throw new HubException("Invalid session.");
        }

        var (accountId, sessionId) = identity.Value;

        _registry.Register(
            accountId,
            sessionId,
            caller.ConnectionId,
            caller.Abort);

        try
        {
            await ValidateAsync(caller);
            await next(context);
        }
        catch
        {
            _registry.Unregister(caller.ConnectionId);
            caller.Abort();
            throw;
        }
    }

    public async Task OnDisconnectedAsync(
        HubLifetimeContext context,
        Exception? exception,
        Func<HubLifetimeContext, Exception?, Task> next)
    {
        _registry.Unregister(
            context.Context.ConnectionId);

        await next(context, exception);
    }
}
