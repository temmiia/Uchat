using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using UChat.App.Models;

namespace UChat.App.Services;

public sealed class PinnedMessagesApiClient
{
    private static readonly HttpClient Http = new()
    {
        BaseAddress = new Uri("http://localhost:5049/")
    };

    private static readonly JsonSerializerOptions JsonOptions =
        new(JsonSerializerDefaults.Web);

    private static HttpRequestMessage CreateRequest(HttpMethod method, string url)
    {
        var request = new HttpRequestMessage(method, url);

        if (!string.IsNullOrWhiteSpace(AuthSession.AccessToken))
        {
            request.Headers.Authorization =
                new AuthenticationHeaderValue("Bearer", AuthSession.AccessToken);
        }

        return request;
    }

    public async Task<IReadOnlyList<PinnedMessageResponse>> GetPinnedMessagesAsync(
        Guid conversationId,
        CancellationToken cancellationToken = default)
    {
        using var request = CreateRequest(
            HttpMethod.Get,
            $"api/conversations/{conversationId}/pins");

        using var response = await Http.SendAsync(request, cancellationToken);
        await EnsureSuccessAsync(response);

        return await response.Content.ReadFromJsonAsync<List<PinnedMessageResponse>>(
            JsonOptions,
            cancellationToken)
            ?? [];
    }

    public async Task<PinnedMessageResponse?> PinMessageAsync(
        Guid conversationId,
        Guid messageId,
        CancellationToken cancellationToken = default)
    {
        using var request = CreateRequest(
            HttpMethod.Post,
            $"api/conversations/{conversationId}/pins/{messageId}");

        using var response = await Http.SendAsync(request, cancellationToken);
        await EnsureSuccessAsync(response);

        if (response.Content.Headers.ContentLength == 0)
            return null;

        try
        {
            return await response.Content.ReadFromJsonAsync<PinnedMessageResponse>(
                JsonOptions,
                cancellationToken);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public async Task UnpinMessageAsync(
        Guid conversationId,
        Guid messageId,
        CancellationToken cancellationToken = default)
    {
        using var request = CreateRequest(
            HttpMethod.Delete,
            $"api/conversations/{conversationId}/pins/{messageId}");

        using var response = await Http.SendAsync(request, cancellationToken);
        await EnsureSuccessAsync(response);
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage response)
    {
        if (response.IsSuccessStatusCode)
            return;

        var message = $"Request failed ({(int)response.StatusCode}).";

        try
        {
            var error = await response.Content.ReadFromJsonAsync<ApiError>(JsonOptions);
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
