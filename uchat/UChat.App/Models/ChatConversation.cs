using System;
using System.Linq;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;

namespace UChat.App.Models;

public sealed partial class ChatConversation : ObservableObject
{
    public Guid ConversationId { get; set; }

    public string Type { get; set; } = "";

    public string DisplayName { get; set; } = "";

    public string? TargetUsername { get; set; }

    public string? AvatarUrl { get; set; }

    public string? TargetAvatarUrl { get; set; }

    [ObservableProperty]
    private Bitmap? avatarBitmap;

    // Avatar initials in chat list (up to two letters)
    public string Initials
    {
        get
        {
            var parts = DisplayName.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length == 0) return "?";
            var letters = parts.Take(2).Select(p => char.ToUpperInvariant(p[0]));
            return string.Concat(letters);
        }
    }
    public string? MyRole { get; set; }

    public bool IsGroup => Type == "Group";

    public bool IsOwner => IsGroup && MyRole == "Owner";

    public string ConversationIcon => IsGroup ? "G" : "D";

    public string Subtitle => IsGroup
        ? $"Group - {MyRole ?? "Member"}"
        : "Direct message";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    [NotifyPropertyChangedFor(nameof(StatusBrush))]
    [NotifyPropertyChangedFor(nameof(StatusTextBrush))]
    private bool isOnline = true;

    public string StatusText => IsOnline ? "Online" : "Offline";

    private static readonly IBrush OnlineGreenBrush = new SolidColorBrush(Color.Parse("#22C55E"));
    private static readonly IBrush OfflineGrayBrush = new SolidColorBrush(Color.Parse("#6B7280"));

    public IBrush StatusBrush => IsOnline ? OnlineGreenBrush : OfflineGrayBrush;

    public IBrush StatusTextBrush => IsOnline ? OnlineGreenBrush : OfflineGrayBrush;

    public override string ToString() => DisplayName;

    public bool IsBlockedByMe { get; set; }
    public bool HasBlockedMe { get; set; }
}
