using System;
using System.Collections.Generic;
using System.Globalization;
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

    // ------------------------------------------------------------------
    // Presence: online / last seen
    // ------------------------------------------------------------------

    // Values coming from GET api/conversations (ConversationResponse)
    public bool IsTargetOnline { get; set; }
    public DateTime? TargetLastSeenAtUtc { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    [NotifyPropertyChangedFor(nameof(StatusBrush))]
    [NotifyPropertyChangedFor(nameof(StatusTextBrush))]
    private bool isOnline = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    [NotifyPropertyChangedFor(nameof(LastSeenText))]
    private DateTime? lastSeenAtUtc;

    // ------------------------------------------------------------------
    // Typing indicator ("typing...", "Alice is typing...")
    // ------------------------------------------------------------------

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTyping))]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    [NotifyPropertyChangedFor(nameof(StatusBrush))]
    [NotifyPropertyChangedFor(nameof(StatusTextBrush))]
    [NotifyPropertyChangedFor(nameof(ListSubtitle))]
    private string typingText = "";

    public bool IsTyping => !string.IsNullOrEmpty(TypingText);

    // ------------------------------------------------------------------
    // Unread counter
    // ------------------------------------------------------------------

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnread))]
    [NotifyPropertyChangedFor(nameof(UnreadText))]
    private int unreadCount;

    public bool HasUnread => UnreadCount > 0;

    public string UnreadText => UnreadCount > 99
        ? "99+"
        : UnreadCount.ToString(CultureInfo.InvariantCulture);

    // ------------------------------------------------------------------
    // Texts and brushes used by the chat list and the chat header
    // ------------------------------------------------------------------

    public string StatusText =>
        IsTyping ? TypingText
        : IsGroup ? "Group"
        : IsOnline ? "Online"
        : LastSeenText;

    public string LastSeenText => FormatLastSeen(LastSeenAtUtc, DateTime.Now);

    // Chat list second line: typing indicator replaces the subtitle.
    public string ListSubtitle => IsTyping ? TypingText : Subtitle;

    private static readonly IBrush OnlineGreenBrush = new SolidColorBrush(Color.Parse("#22C55E"));
    private static readonly IBrush OfflineGrayBrush = new SolidColorBrush(Color.Parse("#6B7280"));

    private bool ShowsAsActive => IsTyping || (!IsGroup && IsOnline);

    public IBrush StatusBrush => ShowsAsActive ? OnlineGreenBrush : OfflineGrayBrush;

    public IBrush StatusTextBrush => ShowsAsActive ? OnlineGreenBrush : OfflineGrayBrush;

    /// <summary>Copies presence from the REST response (new conversation object).</summary>
    public void ApplyServerPresence()
    {
        if (IsGroup)
            return;

        IsOnline = IsTargetOnline;
        LastSeenAtUtc = TargetLastSeenAtUtc;
    }

    /// <summary>Updates counters and presence from a fresh REST response.</summary>
    public void ApplyServerState(ChatConversation source)
    {
        UnreadCount = source.UnreadCount;

        if (IsGroup)
            return;

        IsOnline = source.IsTargetOnline;
        LastSeenAtUtc = source.TargetLastSeenAtUtc ?? LastSeenAtUtc;
    }

    /// <summary>Re-evaluates the relative "last seen" text (called by a timer).</summary>
    public void RefreshLastSeenText()
    {
        if (IsGroup || IsOnline || IsTyping)
            return;

        OnPropertyChanged(nameof(LastSeenText));
        OnPropertyChanged(nameof(StatusText));
    }

    /// <summary>Sets who is typing right now (empty list clears the indicator).</summary>
    public void SetTyping(IReadOnlyList<string> names)
    {
        TypingText = names.Count switch
        {
            0 => "",
            1 => IsGroup ? $"{names[0]} is typing..." : "typing...",
            2 => $"{names[0]} and {names[1]} are typing...",
            _ => $"{names[0]}, {names[1]} and {names.Count - 2} more are typing..."
        };
    }

    public static string FormatLastSeen(DateTime? lastSeenUtc, DateTime nowLocal)
    {
        if (lastSeenUtc is not { } utc || utc.Year < 2000)
            return "Offline";

        var seen = DateTime.SpecifyKind(utc, DateTimeKind.Utc).ToLocalTime();
        var diff = nowLocal - seen;

        if (diff < TimeSpan.FromMinutes(1))
            return "last seen just now";

        if (diff < TimeSpan.FromHours(1))
            return $"last seen {(int)diff.TotalMinutes} min ago";

        var time = seen.ToString("HH:mm", CultureInfo.InvariantCulture);

        if (seen.Date == nowLocal.Date)
            return $"last seen today at {time}";

        if (seen.Date == nowLocal.Date.AddDays(-1))
            return $"last seen yesterday at {time}";

        return seen.Year == nowLocal.Year
            ? $"last seen {seen.ToString("dd MMM", CultureInfo.InvariantCulture)} at {time}"
            : $"last seen {seen.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture)}";
    }

    public override string ToString() => DisplayName;

    public bool IsBlockedByMe { get; set; }
    public bool HasBlockedMe { get; set; }
}
