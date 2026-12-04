using System;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;
using UChat.Crypto.Protocol;

namespace UChat.App.Services;

public sealed partial class EncryptionApiClient
{
    public Task<EncryptionDeviceResponse> RegisterDeviceAsync(
        RegisterEncryptionDeviceRequest request,
        CancellationToken ct = default) =>
        ReadAsync<EncryptionDeviceResponse>(
            HttpMethod.Post, "devices", request, ct);

    public Task<EncryptionDeviceResponse[]> GetDevicesAsync(
        string accountId,
        CancellationToken ct = default) =>
        ReadAsync<EncryptionDeviceResponse[]>(
            HttpMethod.Get,
            $"devices/{Uri.EscapeDataString(accountId)}",
            null, ct);

    public Task<PreKeyStatusResponse> GetPreKeyStatusAsync(
        Guid deviceId,
        CancellationToken ct = default) =>
        ReadAsync<PreKeyStatusResponse>(
            HttpMethod.Get,
            $"devices/{deviceId:D}/prekeys/status",
            null, ct);

    public Task PublishPreKeysAsync(
        Guid deviceId,
        PublishPreKeyRequest[] keys,
        CancellationToken ct = default) =>
        SendAsync(
            HttpMethod.Post,
            $"devices/{deviceId:D}/prekeys",
            new PublishPreKeysRequest(keys), ct);

    public Task<PreKeyBundleResponse> ClaimBundleAsync(
        string accountId,
        Guid deviceId,
        CancellationToken ct = default) =>
        ReadAsync<PreKeyBundleResponse>(
            HttpMethod.Post,
            $"bundles/{Uri.EscapeDataString(accountId)}/{deviceId:D}",
            null, ct);

    public Task RevokeDeviceAsync(
        Guid deviceId,
        CancellationToken ct = default) =>
        SendAsync(
            HttpMethod.Delete,
            $"devices/{deviceId:D}",
            null, ct);

    private static async Task<T> ReadAsync<T>(
        HttpMethod method,
        string path,
        object? body,
        CancellationToken ct)
    {
        using var response =
            await RequestAsync(method, path, body, ct);

        response.EnsureSuccessStatusCode();

        return await response.Content.ReadFromJsonAsync<T>(
            cancellationToken: ct)
            ?? throw new InvalidOperationException(
                "Empty encryption API response.");
    }

    private static async Task SendAsync(
        HttpMethod method,
        string path,
        object? body,
        CancellationToken ct)
    {
        using var response =
            await RequestAsync(method, path, body, ct);

        response.EnsureSuccessStatusCode();
    }

    private static async Task<HttpResponseMessage> RequestAsync(
        HttpMethod method,
        string path,
        object? body,
        CancellationToken ct)
    {
        var token = AuthSession.AccessToken;

        if (string.IsNullOrWhiteSpace(token))
            throw new InvalidOperationException(
                "Not authenticated.");

        using var request = new HttpRequestMessage(
            method,
            NetworkConfig.GetApiUri($"api/e2ee/{path}"));

        request.Headers.Authorization =
            new AuthenticationHeaderValue("Bearer", token);

        if (body is not null)
            request.Content = JsonContent.Create(body);

        return await NetworkConfig.Http.SendAsync(request, ct);
    }
}

