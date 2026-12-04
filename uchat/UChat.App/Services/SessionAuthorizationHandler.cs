using System;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;

namespace UChat.App.Services;

public sealed class SessionAuthorizationHandler
    : DelegatingHandler
{
    public SessionAuthorizationHandler()
        : base(new HttpClientHandler())
    {
    }

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        var authorization = request.Headers.Authorization;

        if (authorization is not null &&
            string.Equals(
                authorization.Scheme,
                "Bearer",
                StringComparison.OrdinalIgnoreCase))
        {
            var originalSession = AuthSession.SessionId;

            var token =
                await SessionRefreshService.GetAccessTokenAsync(
                    cancellationToken);

            if (string.IsNullOrWhiteSpace(token) ||
                originalSession != AuthSession.SessionId)
            {
                throw new InvalidOperationException(
                    "Session expired. Please sign in again.");
            }

            request.Headers.Authorization =
                new AuthenticationHeaderValue(
                    "Bearer", token);
        }

        return await base.SendAsync(
            request, cancellationToken);
    }
}
