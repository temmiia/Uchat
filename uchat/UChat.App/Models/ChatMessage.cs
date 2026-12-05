using System;
using System.Text.Json.Serialization;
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
