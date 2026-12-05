using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using UChat.App.Models;
using UChat.App.Services;

namespace UChat.App.ViewModels;

// Message statuses (Sent / Delivered / Read), unread counters,
// "last seen" and the "user is typing..." indicator.
//
// The server already implements all of it (ChatHub, MessageStatusService,
// ChatEventPublisher). This file only wires the client to those events.
public partial class MainViewModel
{
    private static readonly TimeSpan TypingResendInterval = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan LocalTypingIdleTimeout = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan RemoteTypingTimeout = TimeSpan.FromSeconds(7);
    private static readonly TimeSpan MarkReadDelay = TimeSpan.FromMilliseconds(350);

    private sealed record StatusInfo(
        MessageDeliveryState State,
        DateTime? DeliveredAtUtc,
        DateTime? ReadAtUtc);

    private readonly record struct TypingEntry(string Name, DateTime ExpiresUtc);

    // Single source of truth for statuses: ChatMessage objects can be re-created
    // (edit, history restore), so the status is re-applied from here in Prepare().
    private readonly Dictionary<Guid, StatusInfo> _messageStatuses = new();

    // conversationId -> (accountId -> who is typing now)
    private readonly Dictionary<Guid, Dictionary<string, TypingEntry>> _remoteTypers = new();

    // conversationId -> last incoming message we already reported as read
    private readonly Dictionary<Guid, Guid> _lastReportedRead = new();

    private DispatcherTimer? _socialTimer;
    private int _socialTick;
    private bool _socialEventsSubscribed;
    private Guid? _typingConversationId;
    private DateTime _lastTypingSentUtc = DateTime.MinValue;
    private DateTime _lastLocalKeystrokeUtc = DateTime.MinValue;
    private bool _isWindowActive = true;
    private int _readRequestVersion;

    // ============ UNREAD TOTALS / WINDOW TITLE ============

    public int TotalUnreadCount => Conversations.Sum(c => c.UnreadCount);

    public bool HasTotalUnread => TotalUnreadCount > 0;

    public string WindowTitle => TotalUnreadCount > 0
        ? $"({TotalUnreadCount}) UChat"
        : "UChat";

    private void NotifyUnreadTotals()
    {
        OnPropertyChanged(nameof(TotalUnreadCount));
        OnPropertyChanged(nameof(HasTotalUnread));
        OnPropertyChanged(nameof(WindowTitle));
    }

    // ============ SUBSCRIPTIONS / TIMER ============

    private void SubscribeSocialEvents()
    {
        if (_socialEventsSubscribed)
            return;

        _signalR.MessageStatusChanged += OnMessageStatusChanged;
        _signalR.MessagesRead += OnMessagesRead;
        _signalR.UnreadCountChanged += OnUnreadCountChanged;
        _signalR.UserTyping += OnUserTyping;
        _signalR.UserPresenceUpdated += OnUserPresenceUpdated;
        _signalR.Reconnected += OnSocialReconnected;
        _socialEventsSubscribed = true;
    }

    private void UnsubscribeSocialEvents()
    {
        if (!_socialEventsSubscribed)
            return;

        _signalR.MessageStatusChanged -= OnMessageStatusChanged;
        _signalR.MessagesRead -= OnMessagesRead;
        _signalR.UnreadCountChanged -= OnUnreadCountChanged;
        _signalR.UserTyping -= OnUserTyping;
        _signalR.UserPresenceUpdated -= OnUserPresenceUpdated;
        _signalR.Reconnected -= OnSocialReconnected;
        _socialEventsSubscribed = false;

        StopSocialTimer();
    }

    // Started from InitializeAsync (needs a running Avalonia dispatcher).
    private void StartSocialTimer()
    {
        if (_socialTimer is not null)
            return;

        _socialTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _socialTimer.Tick += OnSocialTick;
        _socialTimer.Start();
    }

    private void StopSocialTimer()
    {
        if (_socialTimer is null)
            return;

        _socialTimer.Stop();
        _socialTimer.Tick -= OnSocialTick;
        _socialTimer = null;
    }

    private void OnSocialTick(object? sender, EventArgs e)
    {
        var now = DateTime.UtcNow;
        _socialTick++;

        // 1) Drop remote typing indicators that were never followed by "stop"
        foreach (var (conversationId, typers) in _remoteTypers.ToArray())
        {
            var expired = typers
                .Where(kv => kv.Value.ExpiresUtc <= now)
                .Select(kv => kv.Key)
                .ToList();

            if (expired.Count == 0)
                continue;

            foreach (var accountId in expired)
                typers.Remove(accountId);

            if (Conversations.FirstOrDefault(c => c.ConversationId == conversationId) is { } chat)
                UpdateTypingText(chat);
        }

        // 2) Stop our own typing indicator after a pause in typing
        if (_typingConversationId.HasValue &&
            now - _lastLocalKeystrokeUtc > LocalTypingIdleTimeout)
        {
            _ = StopLocalTypingAsync();
        }

        // 3) Refresh relative "last seen 5 min ago" texts every 30 s
        if (_socialTick % 30 == 0)
        {
            foreach (var chat in Conversations)
                chat.RefreshLastSeenText();
        }
    }

    /// <summary>Called by the window: reading only counts while the window is active.</summary>
    public void SetWindowActive(bool isActive)
    {
        _isWindowActive = isActive;

        if (isActive)
            RequestMarkRead();
        else
            _ = StopLocalTypingAsync();
    }

    // ============ MESSAGE STATUSES (Sent / Delivered / Read) ============

    private void RecordStatus(
        Guid messageId,
        MessageDeliveryState state,
        DateTime? deliveredAtUtc,
        DateTime? readAtUtc)
    {
        if (messageId == Guid.Empty)
            return;

        if (_messageStatuses.Count > 5000)
            _messageStatuses.Clear();

        if (_messageStatuses.TryGetValue(messageId, out var old))
        {
            // Status only moves forward: Sent -> Delivered -> Read
            if (state < old.State)
                return;

            _messageStatuses[messageId] = new StatusInfo(
                state,
                old.DeliveredAtUtc ?? deliveredAtUtc,
                old.ReadAtUtc ?? readAtUtc);
            return;
        }

        _messageStatuses[messageId] = new StatusInfo(state, deliveredAtUtc, readAtUtc);
    }

    // Called from Prepare(): re-applies the known status to a (re-created) message.
    private void ApplyStoredStatus(ChatMessage message)
    {
        if (!message.IsOwnMessage)
            return;

        if (_messageStatuses.TryGetValue(message.MessageId, out var info))
            message.ApplyStatus(info.State, info.DeliveredAtUtc, info.ReadAtUtc);
    }

    private void ApplyStatusToVisibleMessage(Guid messageId)
    {
        if (!_messageStatuses.TryGetValue(messageId, out var info))
            return;

        foreach (var message in Messages.Where(m => m.MessageId == messageId && m.IsOwnMessage))
            message.ApplyStatus(info.State, info.DeliveredAtUtc, info.ReadAtUtc);
    }

    private void OnMessageStatusChanged(MessageStatusChangedEvent evt) =>
        Dispatcher.UIThread.Post(() =>
        {
            // Our own acknowledgements are not a status of our messages
            if (string.Equals(evt.ActorAccountId, AuthSession.AccountId, StringComparison.Ordinal))
                return;

            var state = MessageDeliveryStates.Parse(evt.Status);

            RecordStatus(
                evt.MessageId,
                state,
                state == MessageDeliveryState.Delivered ? evt.TimestampUtc : null,
                state == MessageDeliveryState.Read ? evt.TimestampUtc : null);

            ApplyStatusToVisibleMessage(evt.MessageId);
        });

    private void OnMessagesRead(MessagesReadEvent evt) =>
        Dispatcher.UIThread.Post(() =>
        {
            if (string.Equals(evt.ReaderAccountId, AuthSession.AccountId, StringComparison.Ordinal))
                return;

            var ids = new HashSet<Guid>(evt.MessageIds);

            // Direct chat: everything we sent up to the last message the
            // other person read is read too.
            if (evt.LastReadMessageId is { } lastReadId &&
                SelectedConversation is { IsGroup: false } selected &&
                selected.ConversationId == evt.ConversationId &&
                Messages.FirstOrDefault(m => m.MessageId == lastReadId) is { } lastRead)
            {
                foreach (var own in Messages.Where(m =>
                    m.IsOwnMessage && m.CreatedAtUtc <= lastRead.CreatedAtUtc))
                {
                    ids.Add(own.MessageId);
                }
            }

            foreach (var id in ids)
            {
                RecordStatus(id, MessageDeliveryState.Read, null, evt.ReadAtUtc);
                ApplyStatusToVisibleMessage(id);
            }
        });

    // Restores the ticks for messages loaded from local history (after restart / reconnect).
    private async Task RefreshMessageStatusesAsync(Guid conversationId)
    {
        var ownIds = Messages
            .Where(m => m.IsOwnMessage && m.DeliveryState != MessageDeliveryState.Read)
            .OrderByDescending(m => m.CreatedAtUtc)
            .Select(m => m.MessageId)
            .Take(100)
            .ToList();

        if (ownIds.Count == 0)
            return;

        var statuses = await _messagesApi.GetStatusesAsync(conversationId, ownIds);

        foreach (var summary in statuses)
        {
            RecordStatus(
                summary.MessageId,
                MessageDeliveryStates.Parse(summary.Status),
                summary.DeliveredAtUtc,
                summary.ReadAtUtc);

            ApplyStatusToVisibleMessage(summary.MessageId);
        }
    }

    // Hook: conversation history was loaded (or the connection came back).
    private async Task AfterConversationLoadedAsync(Guid conversationId)
    {
        try
        {
            await RefreshMessageStatusesAsync(conversationId);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Social] Failed to load message statuses: {ex.Message}");
        }

        RequestMarkRead();
    }

    // ============ UNREAD COUNTER / MARK AS READ ============

    private bool IsConversationBeingViewed(ChatConversation chat) =>
        _isWindowActive &&
        !IsProfileTabOpen &&
        SelectedConversation?.ConversationId == chat.ConversationId;

    private void OnUnreadCountChanged(UnreadCountChangedEvent evt) =>
        Dispatcher.UIThread.Post(() =>
        {
            var chat = Conversations.FirstOrDefault(c => c.ConversationId == evt.ConversationId);
            if (chat is null)
                return;

            if (IsConversationBeingViewed(chat))
            {
                // The user is looking at this chat: nothing stays unread.
                chat.UnreadCount = 0;

                // Do not answer our own "0" with another read request (no ping-pong).
                if (evt.UnreadCount > 0)
                    RequestMarkRead();
            }
            else
            {
                chat.UnreadCount = Math.Max(0, evt.UnreadCount);
            }

            NotifyUnreadTotals();
        });

    // Debounced: many messages in a row produce a single "read" call.
    private void RequestMarkRead()
    {
        var chat = SelectedConversation;
        if (chat is null || !IsConversationBeingViewed(chat))
            return;

        var version = ++_readRequestVersion;
        _ = MarkReadAfterDelayAsync(chat.ConversationId, version);
    }

    private async Task MarkReadAfterDelayAsync(Guid conversationId, int version)
    {
        await Task.Delay(MarkReadDelay);

        if (version != _readRequestVersion)
            return;

        await MarkSelectedConversationReadAsync(conversationId);
    }

    private async Task MarkSelectedConversationReadAsync(Guid conversationId)
    {
        var chat = SelectedConversation;
        if (chat is null ||
            chat.ConversationId != conversationId ||
            !IsConversationBeingViewed(chat) ||
            !_signalR.IsConnected)
        {
            return;
        }

        // Only messages that are really displayed can be reported as read.
        var lastIncoming = Messages
            .Where(m => !m.IsOwnMessage)
            .OrderBy(m => m.CreatedAtUtc)
            .LastOrDefault();

        if (lastIncoming is null)
            return;

        if (chat.UnreadCount == 0 &&
            _lastReportedRead.TryGetValue(conversationId, out var reported) &&
            reported == lastIncoming.MessageId)
        {
            return;
        }

        try
        {
            try
            {
                await _signalR.MarkConversationReadAsync(conversationId, lastIncoming.MessageId);
            }
            catch (Exception)
            {
                // Unknown message id on the server: fall back to "everything so far".
                await _signalR.MarkConversationReadAsync(conversationId, null);
            }

            _lastReportedRead[conversationId] = lastIncoming.MessageId;
            chat.UnreadCount = 0;
            NotifyUnreadTotals();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Social] Failed to mark conversation as read: {ex.Message}");
        }
    }

    partial void OnIsProfileTabOpenChanged(bool value)
    {
        // Leaving the profile tab shows the chat again.
        if (!value)
            RequestMarkRead();
    }

    // ============ TYPING INDICATOR ============

    // Outgoing: every change of the input text.
    partial void OnMessageTextChanged(string value)
    {
        // Editing an existing message is not "typing"
        if (EditingMessage is not null)
            return;

        var chat = SelectedConversation;
        if (chat is null)
            return;

        if (string.IsNullOrWhiteSpace(value))
        {
            _ = StopLocalTypingAsync();
            return;
        }

        var now = DateTime.UtcNow;
        _lastLocalKeystrokeUtc = now;

        // Tell the server once, then repeat every few seconds while typing
        if (_typingConversationId != chat.ConversationId ||
            now - _lastTypingSentUtc >= TypingResendInterval)
        {
            _typingConversationId = chat.ConversationId;
            _lastTypingSentUtc = now;

            var conversationId = chat.ConversationId;
            _ = SendTypingSafeAsync(conversationId);
        }
    }

    private async Task SendTypingSafeAsync(Guid conversationId)
    {
        try
        {
            await _signalR.StartTypingAsync(conversationId);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Social] Failed to send typing: {ex.Message}");
        }
    }

    private async Task StopLocalTypingAsync()
    {
        var conversationId = _typingConversationId;
        if (conversationId is null)
            return;

        _typingConversationId = null;
        _lastTypingSentUtc = DateTime.MinValue;

        try
        {
            await _signalR.StopTypingAsync(conversationId.Value);
        }
        catch
        {
            // Best effort: the server also clears typing on disconnect.
        }
    }

    // Incoming: somebody else is typing in one of our conversations.
    private void OnUserTyping(UserTypingEvent evt) =>
        Dispatcher.UIThread.Post(() =>
        {
            if (string.Equals(evt.AccountId, AuthSession.AccountId, StringComparison.Ordinal))
                return;

            var chat = Conversations.FirstOrDefault(c => c.ConversationId == evt.ConversationId);
            if (chat is null)
                return;

            if (!_remoteTypers.TryGetValue(evt.ConversationId, out var typers))
            {
                typers = new Dictionary<string, TypingEntry>();
                _remoteTypers[evt.ConversationId] = typers;
            }

            if (evt.IsTyping)
            {
                var name = !string.IsNullOrWhiteSpace(evt.DisplayName)
                    ? evt.DisplayName!
                    : evt.Username;

                typers[evt.AccountId] = new TypingEntry(name, DateTime.UtcNow + RemoteTypingTimeout);
            }
            else
            {
                typers.Remove(evt.AccountId);
            }

            UpdateTypingText(chat);
        });

    private void UpdateTypingText(ChatConversation chat)
    {
        if (!_remoteTypers.TryGetValue(chat.ConversationId, out var typers) || typers.Count == 0)
        {
            chat.SetTyping(Array.Empty<string>());
            return;
        }

        chat.SetTyping(typers.Values
            .Select(t => t.Name)
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToList());
    }

    // ============ PRESENCE / LAST SEEN ============

    private void OnUserPresenceUpdated(UserPresenceEvent evt) =>
        Dispatcher.UIThread.Post(() =>
        {
            var chats = Conversations.Where(c =>
                !c.IsGroup &&
                string.Equals(c.TargetUsername, evt.Username, StringComparison.OrdinalIgnoreCase));

            foreach (var chat in chats)
            {
                chat.IsOnline = evt.IsOnline;

                if (evt.LastSeenAtUtc.HasValue)
                    chat.LastSeenAtUtc = evt.LastSeenAtUtc;
            }
        });

    // ============ RECONNECT ============

    private void OnSocialReconnected() =>
        Dispatcher.UIThread.Post(() =>
        {
            // Events (typing, read receipts) may have been missed while offline.
            _remoteTypers.Clear();
            _typingConversationId = null;

            foreach (var chat in Conversations)
                chat.SetTyping(Array.Empty<string>());

            if (SelectedConversation is { } current)
                _ = AfterConversationLoadedAsync(current.ConversationId);
        });
}
