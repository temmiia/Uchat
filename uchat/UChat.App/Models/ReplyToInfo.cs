using System;
using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;

namespace UChat.App.Models;

public sealed partial class ReplyToInfo : ObservableObject
{
    public Guid MessageId { get; set; }
    public string SenderAccountId { get; set; } = "";
    public string? SenderDisplayName { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PreviewText))]
    private string content = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PreviewText))]
    private bool isDeleted;

    public DateTime CreatedAtUtc { get; set; }

    [ObservableProperty]
    [JsonIgnore]
    private string authorLabel = "";

    [JsonIgnore]
    public string PreviewText => IsDeleted || string.IsNullOrWhiteSpace(Content)
        ? "Message deleted"
        : Content;
}
