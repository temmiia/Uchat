using System;
using System.Collections.Generic;

namespace UChat.App.Models;

public enum MessageDeliveryState
{
    Sent = 0,
    Delivered = 1,
    Read = 2
}

public static class MessageDeliveryStates
{
    public static MessageDeliveryState Parse(string? status) =>
        status?.Trim().ToLowerInvariant() switch
        {
            "read" => MessageDeliveryState.Read,
            "delivered" => MessageDeliveryState.Delivered,
            _ => MessageDeliveryState.Sent
        };
}

// Server -> client: "MessageStatusChanged"
public sealed class MessageStatusChangedEvent
{
    public Guid ConversationId { get; set; }
    public Guid MessageId { get; set; }
    public string Status { get; set; } = "";
    public DateTime TimestampUtc { get; set; }
    public string ActorAccountId { get; set; } = "";
}

// Server -> client: "MessagesRead"
public sealed class MessagesReadEvent
{
    public Guid ConversationId { get; set; }
    public string ReaderAccountId { get; set; } = "";
    public Guid? LastReadMessageId { get; set; }
    public DateTime ReadAtUtc { get; set; }
    public List<Guid> MessageIds { get; set; } = new();
}

// Server -> client: "UnreadCountChanged"
public sealed class UnreadCountChangedEvent
{
    public Guid ConversationId { get; set; }
    public int UnreadCount { get; set; }
}

// Server -> client: "UserTyping"
public sealed class UserTypingEvent
{
    public Guid ConversationId { get; set; }
    public string AccountId { get; set; } = "";
    public string Username { get; set; } = "";
    public string? DisplayName { get; set; }
    public bool IsTyping { get; set; }
    public DateTime TimestampUtc { get; set; }
}

// Server -> client: "UserPresenceUpdated" (also returned by hub GetUserPresence)
public sealed class UserPresenceEvent
{
    public string AccountId { get; set; } = "";
    public string Username { get; set; } = "";
    public bool IsOnline { get; set; }
    public DateTime? LastSeenAtUtc { get; set; }
}

// REST: GET api/conversations/{id}/messages/statuses
public sealed class MessageStatusSummary
{
    public Guid MessageId { get; set; }
    public string Status { get; set; } = "";
    public DateTime? DeliveredAtUtc { get; set; }
    public DateTime? ReadAtUtc { get; set; }
}
