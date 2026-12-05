using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Threading.Tasks;
using UChat.App.Models;

namespace UChat.App.Services;

public sealed class MessagesApiClient
{
    public static string GetLocalIanaTimeZoneId()
    {
        var local = TimeZoneInfo.Local;
        if (local.HasIanaId)
            return local.Id;

        if (TimeZoneInfo.TryConvertWindowsIdToIanaId(local.Id, out var ianaId))
            return ianaId;

        return "UTC";
    }

    public async Task<List<MessageDateGroup>> GetGroupedMessagesAsync(
        Guid conversationId,
        int limit = 50,
        DateTime? beforeUtc = null,
        DateTime? afterUtc = null,
        string? timeZoneId = null)
    {
        var tz = string.IsNullOrWhiteSpace(timeZoneId)
            ? GetLocalIanaTimeZoneId()
            : timeZoneId;

        var url = $"api/conversations/{conversationId:D}/messages/grouped" +
                  $"?timeZoneId={Uri.EscapeDataString(tz)}&limit={limit}";

        if (beforeUtc.HasValue)
        {
            var before = beforeUtc.Value
                .ToUniversalTime()
                .ToString("O", CultureInfo.InvariantCulture);

            url += $"&before={Uri.EscapeDataString(before)}";
        }

        if (afterUtc.HasValue)
        {
            var after = afterUtc.Value
                .ToUniversalTime()
                .ToString("O", CultureInfo.InvariantCulture);

            url += $"&after={Uri.EscapeDataString(after)}";
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, NetworkConfig.GetApiUri(url));

        request.Headers.Authorization =
            new AuthenticationHeaderValue(
                "Bearer", AuthSession.AccessToken);

        using var response = await NetworkConfig.Http.SendAsync(request);

        response.EnsureSuccessStatusCode();

        return await response.Content
            .ReadFromJsonAsync<List<MessageDateGroup>>() ?? new();
    }

    public async Task<List<ChatMessage>> GetMessagesAsync(
        Guid conversationId,
        int limit = 50,
        DateTime? beforeUtc = null)
    {
        var url = $"api/conversations/{conversationId:D}/messages?limit={limit}";

        if (beforeUtc.HasValue)
        {
            var before = beforeUtc.Value
                .ToUniversalTime()
                .ToString("O", CultureInfo.InvariantCulture);

            url += $"&before={Uri.EscapeDataString(before)}";
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, NetworkConfig.GetApiUri(url));

        request.Headers.Authorization =
            new AuthenticationHeaderValue(
                "Bearer", AuthSession.AccessToken);

        using var response = await NetworkConfig.Http.SendAsync(request);

        response.EnsureSuccessStatusCode();

        return await response.Content
            .ReadFromJsonAsync<List<ChatMessage>>() ?? new();
    }

    public async Task EditMessageAsync(
        Guid conversationId,
        Guid messageId,
        string content)
    {
        var url =
            $"api/conversations/{conversationId:D}/messages/{messageId:D}";

        using var request = new HttpRequestMessage(HttpMethod.Patch, NetworkConfig.GetApiUri(url));

        request.Headers.Authorization =
            new AuthenticationHeaderValue(
                "Bearer", AuthSession.AccessToken);

        request.Content = JsonContent.Create(new { Content = content });

        using var response = await NetworkConfig.Http.SendAsync(request);

        response.EnsureSuccessStatusCode();
    }

    /// <summary>
    /// Delivery/read statuses for messages of a conversation
    /// (used to restore the Sent/Delivered/Read ticks after a restart).
    /// </summary>
    public async Task<List<MessageStatusSummary>> GetStatusesAsync(
        Guid conversationId,
        IEnumerable<Guid>? messageIds = null)
    {
        var url = $"api/conversations/{conversationId:D}/messages/statuses";

        var ids = messageIds?.Distinct().Take(100).ToList();
        if (ids is { Count: > 0 })
        {
            url += "?" + string.Join("&", ids.Select(id => $"messageIds={id:D}"));
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, NetworkConfig.GetApiUri(url));

        request.Headers.Authorization =
            new AuthenticationHeaderValue(
                "Bearer", AuthSession.AccessToken);

        using var response = await NetworkConfig.Http.SendAsync(request);

        response.EnsureSuccessStatusCode();

        return await response.Content
            .ReadFromJsonAsync<List<MessageStatusSummary>>() ?? new();
    }

    public async Task DeleteMessageAsync(
        Guid conversationId,
        Guid messageId)
    {
        var url =
            $"api/conversations/{conversationId:D}/messages/{messageId:D}";

        using var request = new HttpRequestMessage(HttpMethod.Delete, NetworkConfig.GetApiUri(url));

        request.Headers.Authorization =
            new AuthenticationHeaderValue(
                "Bearer", AuthSession.AccessToken);

        using var response = await NetworkConfig.Http.SendAsync(request);

        response.EnsureSuccessStatusCode();
    }
}
