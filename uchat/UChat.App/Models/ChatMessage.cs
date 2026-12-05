using System;
using System.Text.Json.Serialization;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using UChat.App.Services;

namespace UChat.App.Models;

public sealed partial class ChatMessage : ObservableObject
{
    [JsonIgnore]
    public bool IsEncrypted { get; set; }

    [ObservableProperty]
    [property: JsonIgnore]
    private bool isPinned;

    public Guid MessageId { get; set; }
    public Guid ConversationId { get; set; }
    public string SenderAccountId { get; set; } = "";
    public string Content { get; set; } = "";
    public DateTime CreatedAtUtc { get; set; }
    public DateTime? ServerReceivedAtUtc { get; set; }
    public DateTime? EditedAtUtc { get; set; }
    public string? SenderDisplayName { get; set; }
    public string? SenderAvatarUrl { get; set; }
    public string? ClientMessageId { get; set; }

    [JsonIgnore]
    public bool IsOwnMessage => !string.IsNullOrWhiteSpace(AuthSession.AccountId)
        && string.Equals(SenderAccountId, AuthSession.AccountId, StringComparison.Ordinal);

    [JsonIgnore]
    public bool IsEdited => EditedAtUtc.HasValue;

    [ObservableProperty]
    [property: JsonIgnore]
    [NotifyPropertyChangedFor(nameof(IsSingleTick))]
    [NotifyPropertyChangedFor(nameof(IsDoubleTick))]
    [NotifyPropertyChangedFor(nameof(DeliveryToolTip))]
    [NotifyPropertyChangedFor(nameof(DeliveryBrush))]
    private MessageDeliveryState deliveryState = MessageDeliveryState.Sent;

    [ObservableProperty]
    [property: JsonIgnore]
    private DateTime? deliveredAtUtc;

    [ObservableProperty]
    [property: JsonIgnore]
    private DateTime? readAtUtc;

    [JsonIgnore]
    public bool IsSingleTick => DeliveryState == MessageDeliveryState.Sent;

    [JsonIgnore]
    public bool IsDoubleTick => DeliveryState == MessageDeliveryState.Delivered
        || DeliveryState == MessageDeliveryState.Read;

    [JsonIgnore]
    public string DeliveryToolTip => DeliveryState switch
    {
        MessageDeliveryState.Delivered => "Delivered",
        MessageDeliveryState.Read => "Read",
        _ => "Sent"
    };

    [JsonIgnore]
    public IBrush DeliveryBrush => DeliveryState == MessageDeliveryState.Read
        ? new SolidColorBrush(Color.Parse("#55B7FF"))
        : new SolidColorBrush(Color.Parse("#A6ADB6"));

    public void ApplyStatus(
        MessageDeliveryState state,
        DateTime? deliveredAt,
        DateTime? readAt)
    {
        if ((int)state >= (int)DeliveryState)
        {
            DeliveryState = state;
            DeliveredAtUtc ??= deliveredAt;
            ReadAtUtc ??= readAt;
        }
    }
    [JsonIgnore]
    public string SenderLabel { get; set; } = "";
    [JsonIgnore]
    public string DisplayDate => DateTime.SpecifyKind(CreatedAtUtc, DateTimeKind.Utc).ToLocalTime().ToString("dd.MM");
    [JsonIgnore]
    public string TimeOnly => DateTime.SpecifyKind(CreatedAtUtc, DateTimeKind.Utc).ToLocalTime().ToString("HH:mm");
    [JsonIgnore]
    public string DisplayTime => IsEncrypted
        ? $"{TimeOnly} | Encrypted"
        : TimeOnly;
}
