using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Threading.Tasks;

namespace UChat.App.Services;

public sealed class SecurityApiClient
{
    public sealed record SessionInfo(
        Guid SessionId,
        string DeviceName,
        string? IpAddress,
        string? UserAgent,
        DateTime CreatedAtUtc,
        DateTime LastActivityAtUtc,
        DateTime ExpiresAtUtc,
        bool IsCurrent);

    public sealed record TwoFactorStatus(
        bool Enabled,
        int RemainingRecoveryCodes);

    public sealed record TwoFactorSetup(
        string Secret,
        string OtpauthUri);

    public sealed record RecoveryResult(
        string[] RecoveryCodes);

    public async Task<List<SessionInfo>> GetSessionsAsync()
    {
        return await ReadAsync<List<SessionInfo>>(
            HttpMethod.Get, "sessions");
    }

    public Task RevokeSessionAsync(Guid sessionId) =>
        SendAsync(
            HttpMethod.Delete,
            $"sessions/{sessionId:D}");

    public Task RevokeOthersAsync() =>
        SendAsync(
            HttpMethod.Post,
            "sessions/revoke-others");

    public async Task LogoutAsync()
    {
        await SendAsync(HttpMethod.Post, "logout");
        AuthSession.Clear();
    }

    public Task<TwoFactorStatus> GetTwoFactorStatusAsync() =>
        ReadAsync<TwoFactorStatus>(
            HttpMethod.Get, "2fa/status");

    public Task<TwoFactorSetup> SetupTwoFactorAsync(
        string password) =>
        ReadAsync<TwoFactorSetup>(
            HttpMethod.Post,
            "2fa/setup",
            new { Password = password });

    public Task<RecoveryResult> ConfirmTwoFactorAsync(
        string password,
        string code) =>
        ReadAsync<RecoveryResult>(
            HttpMethod.Post,
            "2fa/confirm",
            new { Password = password, Code = code });

    public Task DisableTwoFactorAsync(
        string password,
        string code) =>
        SendAsync(
            HttpMethod.Post,
            "2fa/disable",
            new { Password = password, Code = code });

    public Task<RecoveryResult> RegenerateCodesAsync(
        string password,
        string code) =>
        ReadAsync<RecoveryResult>(
            HttpMethod.Post,
            "2fa/recovery-codes",
            new { Password = password, Code = code });

    public Task ChangePasswordAsync(
        string currentPassword,
        string newPassword,
        string? twoFactorCode = null) =>
        SendAsync(
            HttpMethod.Post,
            "change-password",
            new
            {
                CurrentPassword = currentPassword,
                NewPassword = newPassword,
                TwoFactorCode = twoFactorCode
            });

    private static async Task SendAsync(
        HttpMethod method,
        string path,
        object? body = null)
    {
        using var response =
            await RequestAsync(method, path, body);

        response.EnsureSuccessStatusCode();
    }

    private static async Task<T> ReadAsync<T>(
        HttpMethod method,
        string path,
        object? body = null)
    {
        using var response =
            await RequestAsync(method, path, body);

        response.EnsureSuccessStatusCode();

        return await response.Content
            .ReadFromJsonAsync<T>()
            ?? throw new InvalidOperationException(
                "Empty server response.");
    }

    private static async Task<HttpResponseMessage> RequestAsync(
        HttpMethod method,
        string path,
        object? body)
    {
        var token = AuthSession.AccessToken;

        if (string.IsNullOrWhiteSpace(token))
            throw new InvalidOperationException(
                "Not authenticated.");

        using var request = new HttpRequestMessage(
            method,
            NetworkConfig.GetApiUri($"api/auth/{path}"));

        request.Headers.Authorization =
            new AuthenticationHeaderValue("Bearer", token);

        if (body is not null)
            request.Content = JsonContent.Create(body);

        return await NetworkConfig.Http.SendAsync(request);
    }
}
