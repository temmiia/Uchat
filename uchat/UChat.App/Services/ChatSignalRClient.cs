using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.SignalR.Client;
using UChat.App.Models;
using System.Text.Json;

namespace UChat.App.Services;

public sealed class ChatSignalRClient : IAsyncDisposable
{
    private readonly HubConnection _connection;
    private readonly SemaphoreSlim _connectLock = new(1, 1);

    public event Action<ChatMessage>? MessageReceived;
    public event Action<ChatMessage>? MessageEdited;
    public event Action<MessageDeletedEvent>? MessageDeleted;
    public event Action? ConversationCreated;
    public event Action? Reconnected;
    public event Action? EncryptedDeliveryAvailable;
    public event Action<string, bool>? UserPresenceChanged;
    public event Action<PinnedMessageResponse>? MessagePinned;
    public event Action<Guid, Guid>? MessageUnpinned;
    public event Action<MessageStatusChangedEvent>? MessageStatusChanged;
    public event Action<MessagesReadEvent>? MessagesRead;
    public event Action<UnreadCountChangedEvent>? UnreadCountChanged;
    public event Action<UserTypingEvent>? UserTyping;
    public event Action<UserPresenceEvent>? UserPresenceUpdated;

    public ChatSignalRClient()
    {
        _connection = new HubConnectionBuilder()
            .WithUrl(NetworkConfig.HubUrl, options =>
            {
                options.AccessTokenProvider =
    () => SessionRefreshService.GetAccessTokenAsync();
            })
            .WithAutomaticReconnect()
            .Build();

        _connection.On<ChatMessage>("MessageCreated", message =>
        {
            MessageReceived?.Invoke(message);
        });

        _connection.On<ChatMessage>("MessageEdited", message =>
        {
            MessageEdited?.Invoke(message);
        });

        _connection.On<MessageDeletedEvent>("MessageDeleted", message =>
        {
            MessageDeleted?.Invoke(message);
        });
        
        _connection.On<PinnedMessageResponse>("MessagePinned", pin =>
        {
            MessagePinned?.Invoke(pin);
        });

        _connection.On<JsonElement>("MessageUnpinned", payload =>
        {
            if (payload.TryGetProperty("conversationId", out var convProp) &&
                payload.TryGetProperty("messageId", out var msgProp) &&
                Guid.TryParse(convProp.GetString(), out var conversationId) &&
                Guid.TryParse(msgProp.GetString(), out var messageId))
            {
                MessageUnpinned?.Invoke(conversationId, messageId);
            }
        });

        _connection.On<Guid>("ConversationCreated", _ =>
        {
            ConversationCreated?.Invoke();
        });

        _connection.On<string, bool>("UserPresenceChanged", (username, isOnline) =>
        {
            UserPresenceChanged?.Invoke(username, isOnline);
        });

        _connection.On("EncryptedDeliveryAvailable", () =>
        {
            EncryptedDeliveryAvailable?.Invoke();
        });

        _connection.On<MessageStatusChangedEvent>("MessageStatusChanged", evt =>
        {
            MessageStatusChanged?.Invoke(evt);
        });

        _connection.On<MessagesReadEvent>("MessagesRead", evt =>
        {
            MessagesRead?.Invoke(evt);
        });

        _connection.On<UnreadCountChangedEvent>("UnreadCountChanged", evt =>
        {
            UnreadCountChanged?.Invoke(evt);
        });

        _connection.On<UserTypingEvent>("UserTyping", evt =>
        {
            UserTyping?.Invoke(evt);
        });

        _connection.On<UserPresenceEvent>("UserPresenceUpdated", evt =>
        {
            UserPresenceUpdated?.Invoke(evt);
        });

        _connection.Reconnected += connectionId =>
        {
            Reconnected?.Invoke();
            return Task.CompletedTask;
        };

        _connection.Closed += _ =>
        {
            return Task.CompletedTask;
        };
    }

    public bool IsConnected =>
        _connection.State == HubConnectionState.Connected;

    public async Task ConnectAsync()
    {
        await _connectLock.WaitAsync();

        try
        {
            if (_connection.State == HubConnectionState.Disconnected)
            {
                await _connection.StartAsync();
            }
        }
        finally
        {
            _connectLock.Release();
        }
    }

    public Task JoinConversationAsync(Guid conversationId) =>
        _connection.InvokeAsync(
            "JoinConversation",
            conversationId);

    public Task LeaveConversationAsync(Guid conversationId) =>
        _connection.InvokeAsync(
            "LeaveConversation",
            conversationId);

    public Task<IReadOnlyList<string>> GetOnlineUsersAsync() =>
        _connection.InvokeAsync<IReadOnlyList<string>>("GetOnlineUsers");

    public Task MarkConversationReadAsync(
        Guid conversationId,
        Guid? upToMessageId) =>
        _connection.InvokeAsync(
            "MarkConversationAsRead",
            conversationId,
            upToMessageId);

    public Task StartTypingAsync(Guid conversationId) =>
        _connection.InvokeAsync(
            "StartTyping",
            conversationId);

    public Task StopTypingAsync(Guid conversationId) =>
        _connection.InvokeAsync(
            "StopTyping",
            conversationId);

    public Task SendMessageAsync(
        Guid conversationId,
        string content) =>
        _connection.InvokeAsync(
            "SendMessage",
            conversationId,
            content,
            Guid.NewGuid().ToString("N"),
            DateTime.UtcNow);

    public Task<List<MessageDateGroup>> GetGroupedMessagesAsync(
        Guid conversationId,
        string? timeZoneId = null,
        int limit = 50,
        DateTime? beforeUtc = null,
        DateTime? afterUtc = null) =>
        _connection.InvokeAsync<List<MessageDateGroup>>(
            "GetGroupedMessages",
            conversationId,
            timeZoneId ?? MessagesApiClient.GetLocalIanaTimeZoneId(),
            limit,
            beforeUtc,
            afterUtc);

    public async ValueTask DisposeAsync()
    {
        await _connectLock.WaitAsync();

        try
        {
            await _connection.DisposeAsync();
        }
        finally
        {
            _connectLock.Release();
        }
    }
}
