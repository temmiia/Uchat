using System;
using CommunityToolkit.Mvvm.ComponentModel;

namespace UChat.App.Models;

public sealed record PinnedMessageResponse(
    Guid PinId,
    Guid ConversationId,
    Guid MessageId,
    string PinnedByAccountId,
    string PinnedByUsername,
    string PinnedByDisplayName,
    DateTime PinnedAtUtc,
    string? Content,
    string SenderAccountId,
    string? SenderDisplayName,
    DateTime MessageCreatedAtUtc
);

public partial class PinnedMessageItem : ObservableObject
{
    public Guid PinId { get; init; }
    public Guid ConversationId { get; init; }
    public Guid MessageId { get; init; }
    public string PinnedByAccountId { get; init; } = "";
    public string PinnedByUsername { get; init; } = "";
    public string PinnedByDisplayName { get; init; } = "";
    public DateTime PinnedAtUtc { get; init; }
    public string SenderAccountId { get; init; } = "";
    public string? SenderDisplayName { get; init; }
    public DateTime MessageCreatedAtUtc { get; init; }

    [ObservableProperty]
    private string displayContent = "";

    [ObservableProperty]
    private string senderLabel = "";

    [ObservableProperty]
    private bool isEncryptedPlaceholder;

    public string PinnedByLabel =>
        string.IsNullOrWhiteSpace(PinnedByDisplayName)
            ? $"Pinned by @{PinnedByUsername}"
            : $"Pinned by {PinnedByDisplayName}";

    public string DisplayMessageTime =>
        DateTime.SpecifyKind(MessageCreatedAtUtc, DateTimeKind.Utc)
            .ToLocalTime()
            .ToString("dd MMM, HH:mm");
}
