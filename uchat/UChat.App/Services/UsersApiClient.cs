using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using UChat.App.Models;

namespace UChat.App.Services;

public sealed class UsersApiClient
{
    private static readonly HttpClient Http = new()
    {
        BaseAddress = new Uri("http://localhost:5049/")
    };

    private static readonly JsonSerializerOptions JsonOptions =
        new(JsonSerializerDefaults.Web);

    private static HttpRequestMessage CreateRequest(
        HttpMethod method,
        string url)
    {
        var request = new HttpRequestMessage(method, url);

        if (!string.IsNullOrWhiteSpace(AuthSession.AccessToken))
        {
            request.Headers.Authorization =
                new AuthenticationHeaderValue("Bearer", AuthSession.AccessToken);
        }

        return request;
    }

    public async Task<UserProfileModel?> GetMyProfileAsync(
        CancellationToken cancellationToken = default)
    {
        using var request = CreateRequest(HttpMethod.Get, "api/users/profile");
        using var response = await Http.SendAsync(request, cancellationToken);

        if (!response.IsSuccessStatusCode)
            return null;

        return await response.Content.ReadFromJsonAsync<UserProfileModel>(
            JsonOptions,
            cancellationToken);
    }

    public async Task<UserProfileModel?> GetUserProfileAsync(
        string username,
        CancellationToken cancellationToken = default)
    {
        var clean = username.Trim().TrimStart('@');
        if (string.IsNullOrWhiteSpace(clean))
            return null;

        using var request = CreateRequest(
            HttpMethod.Get,
            $"api/users/{Uri.EscapeDataString(clean)}");

        using var response = await Http.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
            return null;

        return await response.Content.ReadFromJsonAsync<UserProfileModel>(
            JsonOptions,
            cancellationToken);
    }

    public async Task<UserProfileModel> UpdateProfileAsync(
        UpdateProfileRequestModel payload,
        CancellationToken cancellationToken = default)
    {
        using var request = CreateRequest(HttpMethod.Put, "api/users/profile");
        request.Content = JsonContent.Create(payload, options: JsonOptions);

        using var response = await Http.SendAsync(request, cancellationToken);
        await EnsureSuccessAsync(response);

        return await response.Content.ReadFromJsonAsync<UserProfileModel>(
            JsonOptions,
            cancellationToken)
            ?? throw new InvalidOperationException("Failed to read updated profile response.");
    }

    public async Task<UserProfileModel> UploadAvatarAsync(
        Stream stream,
        string fileName,
        CancellationToken cancellationToken = default)
    {
        using var request = CreateRequest(HttpMethod.Post, "api/users/avatar");

        var extension = Path.GetExtension(fileName).ToLowerInvariant();
        var mediaType = extension switch
        {
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".gif" => "image/gif",
            ".webp" => "image/webp",
            _ => "application/octet-stream"
        };

        using var multipart = new MultipartFormDataContent();
        using var streamContent = new StreamContent(stream);
        streamContent.Headers.ContentType = new MediaTypeHeaderValue(mediaType);
        multipart.Add(streamContent, "file", fileName);
        request.Content = multipart;

        using var response = await Http.SendAsync(request, cancellationToken);
        await EnsureSuccessAsync(response);

        return await response.Content.ReadFromJsonAsync<UserProfileModel>(
            JsonOptions,
            cancellationToken)
            ?? throw new InvalidOperationException("Failed to read user profile response.");
    }
    public async Task<IReadOnlyList<BlockedUserModel>> GetBlockedUsersAsync(
        CancellationToken cancellationToken = default)
    {
        using var request = CreateRequest(HttpMethod.Get, "api/users/blocks");
        using var response = await Http.SendAsync(request, cancellationToken);
        await EnsureSuccessAsync(response);

        return await response.Content.ReadFromJsonAsync<List<BlockedUserModel>>(
            JsonOptions,
            cancellationToken)
            ?? [];
    }

    public async Task BlockUserAsync(
        string username,
        CancellationToken cancellationToken = default)
    {
        var clean = username.Trim().TrimStart('@');
        if (string.IsNullOrWhiteSpace(clean))
            throw new ArgumentException("Username is required.", nameof(username));

        using var request = CreateRequest(
            HttpMethod.Post,
            $"api/users/{Uri.EscapeDataString(clean)}/block");

        using var response = await Http.SendAsync(request, cancellationToken);
        await EnsureSuccessAsync(response);
    }

    public async Task UnblockUserAsync(
        string username,
        CancellationToken cancellationToken = default)
    {
        var clean = username.Trim().TrimStart('@');
        if (string.IsNullOrWhiteSpace(clean))
            throw new ArgumentException("Username is required.", nameof(username));

        using var request = CreateRequest(
            HttpMethod.Delete,
            $"api/users/{Uri.EscapeDataString(clean)}/block");

        using var response = await Http.SendAsync(request, cancellationToken);
        await EnsureSuccessAsync(response);
    }

    public async Task<byte[]?> DownloadAvatarBytesAsync(
        string avatarUrl,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(avatarUrl))
            return null;

        var fullUrl = avatarUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase)
            ? avatarUrl
            : new Uri(Http.BaseAddress!, avatarUrl.TrimStart('/')).ToString();

        using var response = await Http.GetAsync(fullUrl, cancellationToken);
        if (!response.IsSuccessStatusCode)
            return null;

        return await response.Content.ReadAsByteArrayAsync(cancellationToken);
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage response)
    {
        if (response.IsSuccessStatusCode)
            return;

        string message = $"Request failed ({(int)response.StatusCode}).";

        try
        {
            var error = await response.Content.ReadFromJsonAsync<ApiError>(
                JsonOptions);

            if (!string.IsNullOrWhiteSpace(error?.Error))
                message = error.Error;
        }
        catch (JsonException)
        {
        }

        throw new HttpRequestException(message);
    }

    private sealed record ApiError(string Error);
}
