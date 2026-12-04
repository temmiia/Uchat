using System;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;

namespace UChat.App.Services;

public static class SessionRefreshService
{
    private static readonly SemaphoreSlim Gate = new(1, 1);

    public static async Task<string?> GetAccessTokenAsync(
        CancellationToken ct = default)
    {
        await Gate.WaitAsync(ct);

        try
        {
            var accessToken = AuthSession.AccessToken;
            var refreshToken = AuthSession.RefreshToken;
            var sessionId = AuthSession.SessionId;

            if (string.IsNullOrWhiteSpace(accessToken))
                return null;

            // Compatibility with existing token-only tests.
            if (sessionId is null ||
                string.IsNullOrWhiteSpace(refreshToken))
            {
                return accessToken;
            }

            if (AuthSession.AccessTokenExpiresAtUtc >
                DateTime.UtcNow.AddMinutes(1))
            {
                return accessToken;
            }

            using var response = await NetworkConfig.Http
                .PostAsJsonAsync(
                    NetworkConfig.GetApiUri("api/auth/refresh"),
                    new
                    {
                        SessionId = sessionId.Value,
                        RefreshToken = refreshToken
                    },
                    ct);

            // Account changed while the request was running.
            if (AuthSession.SessionId != sessionId ||
                AuthSession.RefreshToken != refreshToken)
            {
                return null;
            }

            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                AuthSession.Clear();
                return null;
            }

            response.EnsureSuccessStatusCode();

            var result = await response.Content
                .ReadFromJsonAsync<RefreshResponse>(
                    cancellationToken: ct);

            if (result is null ||
                string.IsNullOrWhiteSpace(result.AccessToken) ||
                string.IsNullOrWhiteSpace(result.RefreshToken) ||
                result.SessionId != sessionId ||
                result.ExpiresIn <= 0)
            {
                throw new InvalidOperationException(
                    "Invalid refresh response.");
            }

            if (AuthSession.SessionId != sessionId ||
                AuthSession.RefreshToken != refreshToken)
            {
                return null;
            }

            AuthSession.SetSession(
                result.AccessToken,
                result.RefreshToken,
                result.SessionId,
                result.ExpiresIn,
                result.RefreshTokenExpiresAtUtc);

            return result.AccessToken;
        }
        finally
        {
            Gate.Release();
        }
    }

    private sealed record RefreshResponse(
        string AccessToken,
        string TokenType,
        int ExpiresIn,
        string RefreshToken,
        Guid SessionId,
        DateTime? RefreshTokenExpiresAtUtc);
}
