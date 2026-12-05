using UChat.Crypto.Protocol;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UChat.App.Models;
using UChat.App.Services;

namespace UChat.App.ViewModels;

public partial class MainViewModel : ObservableObject, IAsyncDisposable
{
    private const int PageSize = 50;

    private readonly ConversationsApiClient _conversationsApi = new();
    private readonly MessagesApiClient _messagesApi = new();
    private readonly ChatSignalRClient _signalR = new();
    private readonly UsersApiClient _usersApi = new();
    private readonly PinnedMessagesApiClient _pinsApi = new();

    public Action<ChatMessage>? ScrollToMessageRequested { get; set; }

    public Func<Task<StreamWithFileName?>>? PickAvatarFileFunc { get; set; }

    private static Bitmap GetDefaultAvatar() =>
        new(AssetLoader.Open(new Uri("avares://UChat.App/Assets/default_avatar.png")));

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActiveProfileAvatar))]
    private Bitmap? userAvatar = GetDefaultAvatar();

    [ObservableProperty]
    private string currentAccountId = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActiveProfileUsername))]
    private string currentUsername = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActiveProfileDisplayName))]
    private string currentUserDisplayName = "";

    [ObservableProperty]
    private string? currentUserAvatarUrl;

    [ObservableProperty]
    private DateTime currentUserCreatedAtUtc = DateTime.UtcNow;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanUploadAvatar))]
    private bool isUploadingAvatar;

    public bool CanUploadAvatar => !IsUploadingAvatar;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAvatarUploadStatus))]
    [NotifyPropertyChangedFor(nameof(ProfileFeedbackMessage))]
    [NotifyPropertyChangedFor(nameof(HasProfileFeedbackMessage))]
    private string? avatarUploadStatus;

    public bool HasAvatarUploadStatus => !string.IsNullOrWhiteSpace(AvatarUploadStatus);

    // ============ PROFILE TAB STATE ============

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsChatTabActive))]
    private bool isProfileTabOpen;

    public bool IsChatTabActive => !IsProfileTabOpen;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsViewingOtherProfile))]
    [NotifyPropertyChangedFor(nameof(ProfileTabTitle))]
    [NotifyPropertyChangedFor(nameof(ProfileTabSubtitle))]
    [NotifyPropertyChangedFor(nameof(ActiveProfileDisplayName))]
    [NotifyPropertyChangedFor(nameof(ActiveProfileUsername))]
    [NotifyPropertyChangedFor(nameof(ActiveProfileStatusMessage))]
    [NotifyPropertyChangedFor(nameof(HasActiveProfileStatusMessage))]
    [NotifyPropertyChangedFor(nameof(ActiveProfileAvatar))]
    [NotifyPropertyChangedFor(nameof(ActiveProfilePresenceBrush))]
    [NotifyPropertyChangedFor(nameof(ActiveProfileBannerBrush))]
    [NotifyPropertyChangedFor(nameof(ActiveProfileMascotBadge))]
    [NotifyPropertyChangedFor(nameof(ActiveProfilePronouns))]
    [NotifyPropertyChangedFor(nameof(HasActiveProfilePronouns))]
    [NotifyPropertyChangedFor(nameof(ActiveProfileLocation))]
    [NotifyPropertyChangedFor(nameof(HasActiveProfileLocation))]
    [NotifyPropertyChangedFor(nameof(ActiveProfileMemberSince))]
    [NotifyPropertyChangedFor(nameof(IsViewedUserBlockBannerVisible))]
    private bool isViewingOwnProfile = true;

    public bool IsViewingOtherProfile => !IsViewingOwnProfile;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanToggleBlockUser))]
    [NotifyCanExecuteChangedFor(nameof(ToggleBlockUserCommand))]
    private bool isLoadingViewedProfile;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanToggleBlockUser))]
    [NotifyCanExecuteChangedFor(nameof(ToggleBlockUserCommand))]
    private bool isTogglingBlockUser;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActiveProfileDisplayName))]
    [NotifyPropertyChangedFor(nameof(ActiveProfileUsername))]
    [NotifyPropertyChangedFor(nameof(ActiveProfileStatusMessage))]
    [NotifyPropertyChangedFor(nameof(HasActiveProfileStatusMessage))]
    [NotifyPropertyChangedFor(nameof(ActiveProfilePresenceBrush))]
    [NotifyPropertyChangedFor(nameof(ActiveProfileBannerBrush))]
    [NotifyPropertyChangedFor(nameof(ActiveProfileMascotBadge))]
    [NotifyPropertyChangedFor(nameof(ActiveProfilePronouns))]
    [NotifyPropertyChangedFor(nameof(HasActiveProfilePronouns))]
    [NotifyPropertyChangedFor(nameof(ActiveProfileLocation))]
    [NotifyPropertyChangedFor(nameof(HasActiveProfileLocation))]
    [NotifyPropertyChangedFor(nameof(ActiveProfileMemberSince))]
    [NotifyPropertyChangedFor(nameof(ViewedProfileBioDisplay))]
    [NotifyPropertyChangedFor(nameof(IsViewedUserBlockedByMe))]
    [NotifyPropertyChangedFor(nameof(HasViewedUserBlockedMe))]
    [NotifyPropertyChangedFor(nameof(IsViewedUserBlockBannerVisible))]
    [NotifyPropertyChangedFor(nameof(ViewedUserBlockBannerText))]
    [NotifyPropertyChangedFor(nameof(CanToggleBlockUser))]
    [NotifyCanExecuteChangedFor(nameof(ToggleBlockUserCommand))]
    private UserProfileModel? viewedUserProfile;

    public bool IsViewedUserBlockedByMe => ViewedUserProfile?.IsBlockedByMe == true;

    public bool HasViewedUserBlockedMe => ViewedUserProfile?.HasBlockedMe == true;

    public bool IsViewedUserBlockBannerVisible =>
        IsViewingOtherProfile && (IsViewedUserBlockedByMe || HasViewedUserBlockedMe);

    public string ViewedUserBlockBannerText => IsViewedUserBlockedByMe
        ? "You have blocked this user. Unblock them to send messages."
        : HasViewedUserBlockedMe
            ? "This user has blocked you."
            : "";

    public bool CanToggleBlockUser =>
        !IsTogglingBlockUser &&
        !IsLoadingViewedProfile &&
        ViewedUserProfile is not null &&
        !string.IsNullOrWhiteSpace(ViewedUserProfile.Username);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActiveProfileAvatar))]
    private Bitmap? viewedUserAvatar;

    // Editable fields for Own Profile
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActiveProfileDisplayName))]
    [NotifyPropertyChangedFor(nameof(CanSaveProfile))]
    private string profileDisplayName = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProfileBioLengthText))]
    private string profileBio = "";

    public string ProfileBioLengthText => $"{ProfileBio.Length}/256";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActiveProfileStatusMessage))]
    [NotifyPropertyChangedFor(nameof(HasActiveProfileStatusMessage))]
    private string profileStatusMessage = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActiveProfilePronouns))]
    [NotifyPropertyChangedFor(nameof(HasActiveProfilePronouns))]
    private string profilePronouns = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActiveProfileLocation))]
    [NotifyPropertyChangedFor(nameof(HasActiveProfileLocation))]
    private string profileLocation = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBannerPurple))]
    [NotifyPropertyChangedFor(nameof(IsBannerSunset))]
    [NotifyPropertyChangedFor(nameof(IsBannerOcean))]
    [NotifyPropertyChangedFor(nameof(IsBannerEmerald))]
    [NotifyPropertyChangedFor(nameof(ActiveProfileBannerBrush))]
    private string selectedProfileBanner = "Purple";

    public bool IsBannerPurple => SelectedProfileBanner == "Purple";
    public bool IsBannerSunset => SelectedProfileBanner == "Sunset";
    public bool IsBannerOcean => SelectedProfileBanner == "Ocean";
    public bool IsBannerEmerald => SelectedProfileBanner == "Emerald";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAccentPurple))]
    [NotifyPropertyChangedFor(nameof(IsAccentPink))]
    [NotifyPropertyChangedFor(nameof(IsAccentBlue))]
    [NotifyPropertyChangedFor(nameof(IsAccentEmerald))]
    [NotifyPropertyChangedFor(nameof(IsAccentAmber))]
    private string selectedAccentColor = "#7C3AED";

    public bool IsAccentPurple => string.Equals(SelectedAccentColor, "#7C3AED", StringComparison.OrdinalIgnoreCase);
    public bool IsAccentPink => string.Equals(SelectedAccentColor, "#EC4899", StringComparison.OrdinalIgnoreCase);
    public bool IsAccentBlue => string.Equals(SelectedAccentColor, "#3B82F6", StringComparison.OrdinalIgnoreCase);
    public bool IsAccentEmerald => string.Equals(SelectedAccentColor, "#10B981", StringComparison.OrdinalIgnoreCase);
    public bool IsAccentAmber => string.Equals(SelectedAccentColor, "#F59E0B", StringComparison.OrdinalIgnoreCase);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSaveProfile))]
    [NotifyPropertyChangedFor(nameof(CanSaveSettings))]
    [NotifyCanExecuteChangedFor(nameof(SaveSettingsCommand))]
    private bool isSavingProfile;

    public bool CanSaveProfile => !IsSavingProfile && !string.IsNullOrWhiteSpace(ProfileDisplayName);
    public bool CanSaveSettings => !IsSavingProfile;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProfileFeedbackMessage))]
    [NotifyPropertyChangedFor(nameof(HasProfileFeedbackMessage))]
    [NotifyPropertyChangedFor(nameof(ProfileFeedbackBrush))]
    private string? profileSaveStatus;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProfileFeedbackBrush))]
    private bool isProfileSaveError;

    public string? ProfileFeedbackMessage =>
        !string.IsNullOrWhiteSpace(ProfileSaveStatus) ? ProfileSaveStatus : AvatarUploadStatus;

    public bool HasProfileFeedbackMessage => !string.IsNullOrWhiteSpace(ProfileFeedbackMessage);

    private static readonly IBrush SuccessFeedbackBrush = new SolidColorBrush(Color.Parse("#22C55E"));
    private static readonly IBrush ErrorFeedbackBrush = new SolidColorBrush(Color.Parse("#FF6B6B"));
    private static readonly IBrush OnlinePresenceBrush = new SolidColorBrush(Color.Parse("#22C55E"));
    private static readonly IBrush OfflinePresenceBrush = new SolidColorBrush(Color.Parse("#6B7280"));

    public IBrush ProfileFeedbackBrush => IsProfileSaveError ? ErrorFeedbackBrush : SuccessFeedbackBrush;

    public string ProfileTabTitle => IsViewingOwnProfile
        ? "My Profile"
        : (ViewedUserProfile?.DisplayName ?? "User Profile");

    public string ProfileTabSubtitle => IsViewingOwnProfile
        ? "Customize your profile & bio"
        : "Member profile";

    public string ActiveProfileDisplayName => IsViewingOwnProfile
        ? (string.IsNullOrWhiteSpace(ProfileDisplayName) ? CurrentUserDisplayName : ProfileDisplayName)
        : (ViewedUserProfile?.DisplayName ?? "");

    public string ActiveProfileUsername => IsViewingOwnProfile
        ? CurrentUsername
        : (ViewedUserProfile?.Username ?? "");

    public string ActiveProfileStatusMessage => IsViewingOwnProfile
        ? ProfileStatusMessage
        : (ViewedUserProfile?.StatusMessage ?? "");

    public bool HasActiveProfileStatusMessage => !string.IsNullOrWhiteSpace(ActiveProfileStatusMessage);

    public Bitmap? ActiveProfileAvatar => IsViewingOwnProfile
        ? UserAvatar
        : (ViewedUserAvatar ?? GetDefaultAvatar());

    public IBrush ActiveProfilePresenceBrush => IsViewingOwnProfile
        ? OnlinePresenceBrush
        : (((ViewedUserProfile?.IsOnline ?? SelectedConversation?.IsOnline) == true)
            ? OnlinePresenceBrush
            : OfflinePresenceBrush);

    public string ActiveProfileMascotBadge
    {
        get
        {
            var color = IsViewingOwnProfile ? SelectedMascotColor : (ViewedUserProfile?.MascotColor ?? "Blue");
            var hat = IsViewingOwnProfile ? SelectedMascotHat : (ViewedUserProfile?.MascotHat ?? "None");
            return hat == "None" ? $"Mascot: {color}" : $"Mascot: {color} • {hat}";
        }
    }

    public string ActiveProfilePronouns
    {
        get
        {
            if (IsViewingOwnProfile)
                return ProfilePronouns;

            if (ViewedUserProfile?.CustomPreferences != null &&
                ViewedUserProfile.CustomPreferences.TryGetValue("pronouns", out var p))
                return p ?? "";

            return "";
        }
    }

    public bool HasActiveProfilePronouns => !string.IsNullOrWhiteSpace(ActiveProfilePronouns);

    public string ActiveProfileLocation
    {
        get
        {
            if (IsViewingOwnProfile)
                return ProfileLocation;

            if (ViewedUserProfile?.CustomPreferences != null &&
                ViewedUserProfile.CustomPreferences.TryGetValue("location", out var loc))
                return loc ?? "";

            return "";
        }
    }

    public bool HasActiveProfileLocation => !string.IsNullOrWhiteSpace(ActiveProfileLocation);

    public string ViewedProfileBioDisplay =>
        string.IsNullOrWhiteSpace(ViewedUserProfile?.Bio)
            ? "No bio yet."
            : ViewedUserProfile.Bio;

    public string ActiveProfileMemberSince
    {
        get
        {
            var dt = IsViewingOwnProfile
                ? CurrentUserCreatedAtUtc
                : (ViewedUserProfile?.CreatedAtUtc ?? DateTime.UtcNow);
            return DateTime.SpecifyKind(dt, DateTimeKind.Utc).ToLocalTime().ToString("dd MMM yyyy");
        }
    }

    public IBrush ActiveProfileBannerBrush
    {
        get
        {
            var banner = SelectedProfileBanner;
            if (!IsViewingOwnProfile &&
                ViewedUserProfile?.CustomPreferences != null &&
                ViewedUserProfile.CustomPreferences.TryGetValue("banner", out var b) &&
                !string.IsNullOrWhiteSpace(b))
            {
                banner = b;
            }

            return banner switch
            {
                "Sunset" => new LinearGradientBrush
                {
                    StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                    EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                    GradientStops =
                    {
                        new GradientStop(Color.Parse("#EC4899"), 0),
                        new GradientStop(Color.Parse("#8B5CF6"), 1)
                    }
                },
                "Ocean" => new LinearGradientBrush
                {
                    StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                    EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                    GradientStops =
                    {
                        new GradientStop(Color.Parse("#2563EB"), 0),
                        new GradientStop(Color.Parse("#06B6D4"), 1)
                    }
                },
                "Emerald" => new LinearGradientBrush
                {
                    StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                    EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                    GradientStops =
                    {
                        new GradientStop(Color.Parse("#059669"), 0),
                        new GradientStop(Color.Parse("#3B82F6"), 1)
                    }
                },
                _ => new LinearGradientBrush
                {
                    StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                    EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                    GradientStops =
                    {
                        new GradientStop(Color.Parse("#7C3AED"), 0),
                        new GradientStop(Color.Parse("#3B1B6E"), 1)
                    }
                }
            };
        }
    }

    // ============ EXISTING CONVERSATION & MASCOT PROPERTIES ============

    private int _conversationVersion;
    private readonly System.Threading.SemaphoreSlim _refreshLock = new(1);
    private readonly HashSet<Guid> _deleted = new();
    private readonly Dictionary<Guid, ChatMessage> _edits = new();

    public ObservableCollection<ChatConversation> Conversations { get; } = new();
    public ObservableCollection<ChatConversation> FilteredConversations { get; } = new();
    public ObservableCollection<ChatMessage> Messages { get; } = new();
    public ObservableCollection<object> TimelineItems { get; } = new();

    [ObservableProperty]
    private string searchText = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(LoadOlderMessagesCommand))]
    private ChatConversation? selectedConversation;

    [ObservableProperty]
    private bool isSelectedChatBlockedByTarget;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CreateChatCommand))]
    private string newChatUsername = "";

    [ObservableProperty]
    private bool isNewChatInputVisible;

    [ObservableProperty]
    private bool isGroupDialogOpen;

    [ObservableProperty]
    private bool isSettingsDialogOpen;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSettingsError))]
    private string? settingsError;

    public bool HasSettingsError => !string.IsNullOrWhiteSpace(SettingsError);

    private string _settingsSnapshotAccentColor = "#7C3AED";
    private int _settingsSnapshotThemeIndex;
    private string _settingsSnapshotMascotColor = "Blue";
    private string _settingsSnapshotMascotHat = "None";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsMascotPink))]
    [NotifyPropertyChangedFor(nameof(IsMascotPurple))]
    [NotifyPropertyChangedFor(nameof(IsMascotGreen))]
    [NotifyPropertyChangedFor(nameof(IsMascotBlue))]
    [NotifyPropertyChangedFor(nameof(ActiveProfileMascotBadge))]
    private string selectedMascotColor = "Blue";

    public bool IsMascotPink => SelectedMascotColor == "Pink";
    public bool IsMascotPurple => SelectedMascotColor == "Purple";
    public bool IsMascotGreen => SelectedMascotColor == "Green";
    public bool IsMascotBlue => SelectedMascotColor == "Blue";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsHatWitch))]
    [NotifyPropertyChangedFor(nameof(IsHatLuffy))]
    [NotifyPropertyChangedFor(nameof(IsHatChristmas))]
    [NotifyPropertyChangedFor(nameof(IsHatNone))]
    [NotifyPropertyChangedFor(nameof(ActiveProfileMascotBadge))]
    private string selectedMascotHat = "None";

    public bool IsHatWitch => SelectedMascotHat == "Witch";
    public bool IsHatLuffy => SelectedMascotHat == "Luffy";
    public bool IsHatChristmas => SelectedMascotHat == "Christmas";
    public bool IsHatNone => SelectedMascotHat == "None";

    [ObservableProperty]
    private int selectedThemeIndex;

    [ObservableProperty]
    private string groupTitle = "";

    [ObservableProperty]
    private string groupMemberUsername = "";

    [ObservableProperty]
    private string groupError = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEditGroup))]
    private bool isCreatingGroup;

    public bool CanEditGroup => !IsCreatingGroup;

    public ObservableCollection<string> GroupMembers { get; } = new();

    [ObservableProperty]
    private string messageText = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditing))]
    [NotifyPropertyChangedFor(nameof(SendButtonText))]
    private ChatMessage? editingMessage;

    public bool IsEditing => EditingMessage is not null;
    public string SendButtonText => IsEditing ? "Save" : "Send";

    [ObservableProperty]
    private string status = "Connecting...";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(LoadOlderMessagesCommand))]
    private bool isLoadingHistory;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(LoadOlderMessagesCommand))]
    private bool hasMoreMessages;

    // ============ PINNED MESSAGES STATE ============

    public ObservableCollection<PinnedMessageItem> PinnedMessages { get; } = new();

    [ObservableProperty]
    private bool isPinnedDialogOpen;

    [ObservableProperty]
    private bool isLoadingPinnedMessages;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPinnedMessages))]
    [NotifyPropertyChangedFor(nameof(PinnedMessagesCountText))]
    [NotifyPropertyChangedFor(nameof(PinnedMessagesHeaderCountText))]
    private PinnedMessageItem? latestPinnedMessage;

    public bool HasPinnedMessages => PinnedMessages.Count > 0 && LatestPinnedMessage is not null;

    public string PinnedMessagesCountText => PinnedMessages.Count <= 1
        ? "Pinned Message"
        : $"Pinned Messages ({PinnedMessages.Count})";

    public string PinnedMessagesHeaderCountText => $"{PinnedMessages.Count} pinned";

    public MainViewModel()
    {
        _signalR.MessageReceived += OnMessageReceived;
        _signalR.MessageEdited += OnMessageEdited;
        _signalR.MessageDeleted += OnMessageDeleted;
        _signalR.ConversationCreated += OnConversationCreated;
        _signalR.Reconnected += OnReconnected;
        _signalR.UserPresenceChanged += OnUserPresenceChanged;
        _signalR.MessagePinned += OnMessagePinned;
        _signalR.MessageUnpinned += OnMessageUnpinned;

        Messages.CollectionChanged += (_, _) => SyncTimelineItems();
        PinnedMessages.CollectionChanged += (_, _) =>
        {
            LatestPinnedMessage = PinnedMessages.FirstOrDefault();
            OnPropertyChanged(nameof(HasPinnedMessages));
            OnPropertyChanged(nameof(PinnedMessagesCountText));
            OnPropertyChanged(nameof(PinnedMessagesHeaderCountText));
        };
    }

    public async Task InitializeAsync()
    {
        StartEncryption();
        SubscribeSocialEvents();
        StartSocialTimer();

        try
        {
            await _signalR.ConnectAsync();
            Status = "Connected";

            if (SelectedConversation is { } currentChat)
                RestoreEncryptedHistory(currentChat.ConversationId);

            await RefreshConversationsAsync();

            var onlineList = await _signalR.GetOnlineUsersAsync();
            foreach (var chat in Conversations)
            {
                chat.IsOnline = onlineList.Contains(chat.TargetUsername, StringComparer.OrdinalIgnoreCase);
            }

            _ = LoadUserProfileAsync();
        }
        catch (Exception ex)
        {
            Status = $"Connection error: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task RefreshConversationsAsync()
    {
        await _refreshLock.WaitAsync();
        try
        {
            var conversations = await _conversationsApi.GetConversationsAsync();
            foreach (var conversation in conversations)
            {
                var existing = Conversations.FirstOrDefault(c => c.ConversationId == conversation.ConversationId);
                if (existing is null)
                {
                    Conversations.Add(conversation);
                    _ = LoadChatAvatarAsync(conversation);
                }
                else
                {
                    existing.DisplayName = conversation.DisplayName;
                    existing.AvatarUrl = conversation.AvatarUrl;
                    existing.TargetAvatarUrl = conversation.TargetAvatarUrl;
                    existing.IsBlockedByMe = conversation.IsBlockedByMe;
                    existing.HasBlockedMe = conversation.HasBlockedMe;
                    _ = LoadChatAvatarAsync(existing);
                }
            }

            ApplyConversationFilter();

            if (SelectedConversation is { } selected)
            {
                IsSelectedChatBlockedByTarget = !selected.IsGroup && selected.HasBlockedMe;
            }
        }
        catch (Exception ex) { Status = $"Load error: {ex.Message}"; }
        finally { _refreshLock.Release(); }
    }

    private async Task LoadChatAvatarAsync(ChatConversation chat)
    {
        var url = chat.AvatarUrl ?? chat.TargetAvatarUrl;
        if (string.IsNullOrWhiteSpace(url) || chat.AvatarBitmap != null)
            return;
        try
        {
            var bytes = await _usersApi.DownloadAvatarBytesAsync(url);
            if (bytes != null && bytes.Length > 0)
            {
                using var ms = new MemoryStream(bytes);
                chat.AvatarBitmap = new Bitmap(ms);
            }
        }
        catch
        {
            // Fallback to initials circle
        }
    }

    private void OnConversationCreated()
    {
        Dispatcher.UIThread.Post(async () =>
        {
            await RefreshConversationsAsync();
        });
    }

    partial void OnSearchTextChanged(string value)
    {
        ApplyConversationFilter();
    }

    private void ApplyConversationFilter()
    {
        var currentSelectedId = SelectedConversation?.ConversationId;
        var query = SearchText.Trim();
        var matches = Conversations
            .Where(conversation =>
                query.Length == 0
                || conversation.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase)
                || (conversation.TargetUsername?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false))
            .ToList();

        FilteredConversations.Clear();
        foreach (var conversation in matches)
            FilteredConversations.Add(conversation);

        if (currentSelectedId.HasValue)
        {
            SelectedConversation = FilteredConversations.FirstOrDefault(c => c.ConversationId == currentSelectedId.Value);
        }

        if (SelectedConversation is null && FilteredConversations.Count > 0)
        {
            SelectedConversation = FilteredConversations[0];
        }
    }

    [RelayCommand]
    private void ToggleNewChatInput()
    {
        IsNewChatInputVisible = !IsNewChatInputVisible;
    }

    [RelayCommand(CanExecute = nameof(CanCreateChat))]
    private async Task CreateChatAsync()
    {
        var username = NewChatUsername.Trim();

        if (username.Length == 0)
            return;

        try
        {
            var conversation =
                await _conversationsApi.CreateDirectAsync(username);

            await RefreshConversationsAsync();

            NewChatUsername = "";
            IsNewChatInputVisible = false;
            IsProfileTabOpen = false;

            SelectedConversation = Conversations.FirstOrDefault(
                c => c.ConversationId == conversation.ConversationId);
        }
        catch (Exception ex)
        {
            Status = $"Create chat error: {ex.Message}";
        }
    }

    private bool CanCreateChat()
    {
        return !string.IsNullOrWhiteSpace(NewChatUsername);
    }

    [RelayCommand]
    private void OpenGroupDialog()
    {
        if (IsCreatingGroup)
            return;

        GroupTitle = "";
        GroupMemberUsername = "";
        GroupError = "";
        GroupMembers.Clear();

        IsGroupDialogOpen = true;
    }

    [RelayCommand]
    private void CloseGroupDialog()
    {
        if (IsCreatingGroup)
            return;

        IsGroupDialogOpen = false;

        GroupTitle = "";
        GroupMemberUsername = "";
        GroupError = "";
        GroupMembers.Clear();
    }

    [RelayCommand]
    private void OpenSettingsDialog()
    {
        SettingsError = null;
        _settingsSnapshotAccentColor = SelectedAccentColor;
        _settingsSnapshotThemeIndex = SelectedThemeIndex;
        _settingsSnapshotMascotColor = SelectedMascotColor;
        _settingsSnapshotMascotHat = SelectedMascotHat;

        if (string.IsNullOrEmpty(CurrentUsername))
        {
            _ = LoadUserProfileAsync();
        }

        IsSettingsDialogOpen = true;
    }

    [RelayCommand]
    private void CloseSettingsDialog()
    {
        if (IsSavingProfile)
            return;

        SelectedThemeIndex = _settingsSnapshotThemeIndex;
        SelectedAccentColor = _settingsSnapshotAccentColor;
        ApplyAccentColor(_settingsSnapshotAccentColor);
        SelectedMascotColor = _settingsSnapshotMascotColor;
        SelectedMascotHat = _settingsSnapshotMascotHat;
        SettingsError = null;

        IsSettingsDialogOpen = false;
    }

    [RelayCommand(CanExecute = nameof(CanSaveSettings))]
    private async Task SaveSettingsAsync()
    {
        if (IsSavingProfile)
            return;

        SettingsError = null;

        if (string.IsNullOrWhiteSpace(ProfileDisplayName))
        {
            IsSettingsDialogOpen = false;
            return;
        }

        var saved = await PersistProfileAsync(showProfileFeedback: false);
        if (saved)
        {
            IsSettingsDialogOpen = false;
        }
    }

    // ============ PROFILE TAB COMMANDS ============

    [RelayCommand]
    private void OpenProfileTab()
    {
        IsViewingOwnProfile = true;
        IsProfileTabOpen = true;
        AvatarUploadStatus = null;
        ProfileSaveStatus = null;
        IsProfileSaveError = false;

        if (string.IsNullOrEmpty(CurrentUsername))
        {
            _ = LoadUserProfileAsync();
        }
    }

    [RelayCommand]
    private async Task OpenTargetUserProfileAsync()
    {
        var chat = SelectedConversation;
        if (chat is null || chat.IsGroup || string.IsNullOrWhiteSpace(chat.TargetUsername))
            return;

        IsViewingOwnProfile = false;
        IsProfileTabOpen = true;
        IsLoadingViewedProfile = true;
        AvatarUploadStatus = null;
        ProfileSaveStatus = null;
        IsProfileSaveError = false;
        ViewedUserAvatar = chat.AvatarBitmap ?? GetDefaultAvatar();
        ViewedUserProfile = new UserProfileModel(
            AccountId: "",
            Username: chat.TargetUsername,
            DisplayName: chat.DisplayName,
            AvatarUrl: chat.TargetAvatarUrl,
            Bio: null,
            CreatedAtUtc: DateTime.UtcNow,
            IsOnline: chat.IsOnline);

        try
        {
            var profile = await _usersApi.GetUserProfileAsync(chat.TargetUsername);
            if (profile != null)
            {
                ViewedUserProfile = profile;
                chat.IsBlockedByMe = profile.IsBlockedByMe;
                chat.HasBlockedMe = profile.HasBlockedMe;

                if (SelectedConversation?.ConversationId == chat.ConversationId)
                {
                    IsSelectedChatBlockedByTarget = profile.HasBlockedMe;
                }

                if (!string.IsNullOrWhiteSpace(profile.AvatarUrl))
                {
                    var bytes = await _usersApi.DownloadAvatarBytesAsync(profile.AvatarUrl);
                    if (bytes != null && bytes.Length > 0)
                    {
                        using var ms = new MemoryStream(bytes);
                        ViewedUserAvatar = new Bitmap(ms);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Profile] Failed to load target profile: {ex.Message}");
        }
        finally
        {
            IsLoadingViewedProfile = false;
        }
    }

    [RelayCommand]
    private void CloseProfileTab()
    {
        IsProfileTabOpen = false;
        ProfileSaveStatus = null;
        AvatarUploadStatus = null;
        IsProfileSaveError = false;
    }

    [RelayCommand(CanExecute = nameof(CanToggleBlockUser))]
    private async Task ToggleBlockUserAsync()
    {
        var profile = ViewedUserProfile;
        if (profile is null || string.IsNullOrWhiteSpace(profile.Username) || IsTogglingBlockUser)
            return;

        var wasBlocked = profile.IsBlockedByMe;
        IsTogglingBlockUser = true;
        IsProfileSaveError = false;
        ProfileSaveStatus = wasBlocked ? "Unblocking user..." : "Blocking user...";

        try
        {
            if (wasBlocked)
            {
                await _usersApi.UnblockUserAsync(profile.Username);
            }
            else
            {
                await _usersApi.BlockUserAsync(profile.Username);
            }

            var isBlockedNow = !wasBlocked;
            if (ViewedUserProfile is not null &&
                string.Equals(ViewedUserProfile.Username, profile.Username, StringComparison.OrdinalIgnoreCase))
            {
                ViewedUserProfile = profile with { IsBlockedByMe = isBlockedNow };
            }

            IsProfileSaveError = false;
            ProfileSaveStatus = isBlockedNow
                ? $"@{profile.Username} has been blocked."
                : $"@{profile.Username} has been unblocked.";

            var refreshed = await _usersApi.GetUserProfileAsync(profile.Username);
            if (refreshed is not null &&
                ViewedUserProfile is not null &&
                string.Equals(ViewedUserProfile.Username, refreshed.Username, StringComparison.OrdinalIgnoreCase))
            {
                ViewedUserProfile = refreshed;

                var chat = Conversations.FirstOrDefault(c =>
                    !c.IsGroup &&
                    string.Equals(c.TargetUsername, refreshed.Username, StringComparison.OrdinalIgnoreCase));

                if (chat is not null)
                {
                    chat.IsBlockedByMe = refreshed.IsBlockedByMe;
                    chat.HasBlockedMe = refreshed.HasBlockedMe;

                    if (SelectedConversation?.ConversationId == chat.ConversationId)
                    {
                        IsSelectedChatBlockedByTarget = refreshed.HasBlockedMe;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            IsProfileSaveError = true;
            ProfileSaveStatus = $"Action failed: {ex.Message}";
        }
        finally
        {
            IsTogglingBlockUser = false;
        }
    }

    [RelayCommand]
    private void SelectProfileBanner(string banner)
    {
        SelectedProfileBanner = banner;
    }

    [RelayCommand]
    private void SelectAccentColor(string hexColor)
    {
        SelectedAccentColor = hexColor;
        ApplyAccentColor(hexColor);
    }

    [RelayCommand]
    private async Task SaveProfileAsync()
    {
        await PersistProfileAsync(showProfileFeedback: true);
    }

    private async Task<bool> PersistProfileAsync(bool showProfileFeedback)
    {
        if (IsSavingProfile)
            return false;

        var trimmedName = ProfileDisplayName.Trim();
        if (string.IsNullOrWhiteSpace(trimmedName) || trimmedName.Length > 64)
        {
            if (showProfileFeedback)
            {
                IsProfileSaveError = true;
                ProfileSaveStatus = "Display name must be between 1 and 64 characters.";
            }
            else
            {
                SettingsError = "Display name must be between 1 and 64 characters.";
            }
            return false;
        }

        IsSavingProfile = true;
        if (showProfileFeedback)
        {
            IsProfileSaveError = false;
            ProfileSaveStatus = "Saving changes...";
        }
        else
        {
            SettingsError = null;
        }

        try
        {
            var themeName = ThemeService.All[Math.Clamp(SelectedThemeIndex, 0, ThemeService.All.Count - 1)].Name;

            var customPreferences = new Dictionary<string, string?>
            {
                ["pronouns"] = string.IsNullOrWhiteSpace(ProfilePronouns) ? null : ProfilePronouns.Trim(),
                ["location"] = string.IsNullOrWhiteSpace(ProfileLocation) ? null : ProfileLocation.Trim(),
                ["banner"] = SelectedProfileBanner
            };

            var request = new UpdateProfileRequestModel(
                DisplayName: trimmedName,
                Bio: ProfileBio.Trim(),
                StatusMessage: ProfileStatusMessage.Trim(),
                Theme: themeName,
                MascotColor: SelectedMascotColor,
                MascotHat: SelectedMascotHat,
                AccentColor: SelectedAccentColor,
                CustomPreferences: customPreferences);

            var updated = await _usersApi.UpdateProfileAsync(request);
            ApplyProfileModel(updated);

            if (showProfileFeedback)
            {
                IsProfileSaveError = false;
                ProfileSaveStatus = "Profile saved!";
            }

            return true;
        }
        catch (Exception ex)
        {
            if (showProfileFeedback)
            {
                IsProfileSaveError = true;
                ProfileSaveStatus = $"Save failed: {ex.Message}";
            }
            else
            {
                SettingsError = $"Save failed: {ex.Message}";
            }

            return false;
        }
        finally
        {
            IsSavingProfile = false;
        }
    }

    [RelayCommand]
    private async Task ChangeAvatarAsync()
    {
        if (PickAvatarFileFunc == null || IsUploadingAvatar)
            return;

        try
        {
            var file = await PickAvatarFileFunc();
            if (file == null)
                return;

            IsUploadingAvatar = true;
            IsProfileSaveError = false;
            ProfileSaveStatus = null;
            AvatarUploadStatus = "Uploading avatar...";

            using (file.Stream)
            {
                var profile = await _usersApi.UploadAvatarAsync(file.Stream, file.FileName);
                CurrentUserAvatarUrl = profile.AvatarUrl;

                if (!string.IsNullOrWhiteSpace(profile.AvatarUrl))
                {
                    var bytes = await _usersApi.DownloadAvatarBytesAsync(profile.AvatarUrl);
                    if (bytes != null && bytes.Length > 0)
                    {
                        using var ms = new MemoryStream(bytes);
                        UserAvatar = new Bitmap(ms);
                    }
                }
            }

            AvatarUploadStatus = "Avatar updated successfully!";
        }
        catch (Exception ex)
        {
            IsProfileSaveError = true;
            AvatarUploadStatus = $"Error: {ex.Message}";
        }
        finally
        {
            IsUploadingAvatar = false;
        }
    }

    public async Task LoadUserProfileAsync()
    {
        try
        {
            var profile = await _usersApi.GetMyProfileAsync();
            if (profile != null)
            {
                ApplyProfileModel(profile);

                if (!string.IsNullOrWhiteSpace(profile.AvatarUrl))
                {
                    var bytes = await _usersApi.DownloadAvatarBytesAsync(profile.AvatarUrl);
                    if (bytes != null && bytes.Length > 0)
                    {
                        using var ms = new MemoryStream(bytes);
                        UserAvatar = new Bitmap(ms);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Profile] Failed to load user profile: {ex.Message}");
        }
    }

    private void ApplyProfileModel(UserProfileModel profile)
    {
        CurrentAccountId = profile.AccountId;
        CurrentUsername = profile.Username;
        CurrentUserDisplayName = profile.DisplayName;
        CurrentUserAvatarUrl = profile.AvatarUrl;
        CurrentUserCreatedAtUtc = profile.CreatedAtUtc;

        ProfileDisplayName = profile.DisplayName;
        ProfileBio = profile.Bio ?? "";
        ProfileStatusMessage = profile.StatusMessage ?? "";

        if (!string.IsNullOrWhiteSpace(profile.MascotColor))
            SelectMascotColor(profile.MascotColor);

        if (!string.IsNullOrWhiteSpace(profile.MascotHat))
            SelectMascotHat(profile.MascotHat);

        SelectedThemeIndex = ThemeService.IndexOf(profile.Theme);

        if (!string.IsNullOrWhiteSpace(profile.AccentColor))
        {
            SelectedAccentColor = profile.AccentColor;
            ApplyAccentColor(profile.AccentColor);
        }

        if (profile.CustomPreferences != null)
        {
            ProfilePronouns = profile.CustomPreferences.TryGetValue("pronouns", out var pronouns)
                ? (pronouns ?? "")
                : "";
            ProfileLocation = profile.CustomPreferences.TryGetValue("location", out var location)
                ? (location ?? "")
                : "";
            if (profile.CustomPreferences.TryGetValue("banner", out var banner) &&
                !string.IsNullOrWhiteSpace(banner))
            {
                SelectedProfileBanner = banner;
            }
        }
    }

    private static void ApplyAccentColor(string? hexColor)
    {
        if (Application.Current is null ||
            string.IsNullOrWhiteSpace(hexColor) ||
            !Color.TryParse(hexColor, out var baseColor))
        {
            return;
        }

        var neonColor = Color.FromRgb(
            (byte)Math.Min(255, baseColor.R + 40),
            (byte)Math.Min(255, baseColor.G + 30),
            (byte)Math.Min(255, baseColor.B + 35));

        Application.Current.Resources["AccentBrush"] = new SolidColorBrush(baseColor);
        Application.Current.Resources["NeonBrush"] = new SolidColorBrush(neonColor);
        Application.Current.Resources["AccentGradientBrush"] = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
            GradientStops =
            {
                new GradientStop(baseColor, 0),
                new GradientStop(neonColor, 1)
            }
        };
    }

    [RelayCommand]
    private void SelectMascotColor(string color)
    {
        SelectedMascotColor = color;
    }

    [RelayCommand]
    private void SelectMascotHat(string hat)
    {
        SelectedMascotHat = string.Equals(hat, "Santa", StringComparison.OrdinalIgnoreCase)
            ? "Christmas"
            : hat;
    }

    [RelayCommand]
    private void AddGroupMember()
    {
        if (IsCreatingGroup)
            return;

        var username = GroupMemberUsername
            .Trim()
            .TrimStart('@')
            .Trim();

        GroupError = "";

        if (string.IsNullOrWhiteSpace(username))
        {
            GroupError = "Enter a username.";
            return;
        }

        if (GroupMembers.Any(u =>
            string.Equals(
                u,
                username,
                StringComparison.OrdinalIgnoreCase)))
        {
            GroupError = "User is already added.";
            return;
        }

        GroupMembers.Add(username);
        GroupMemberUsername = "";
    }

    [RelayCommand]
    private void RemoveGroupMember(string? username)
    {
        if (IsCreatingGroup || string.IsNullOrWhiteSpace(username))
            return;

        GroupMembers.Remove(username);
    }

    [RelayCommand]
    private async Task CreateGroupAsync()
    {
        if (IsCreatingGroup)
            return;

        var title = GroupTitle.Trim();
        GroupError = "";

        if (string.IsNullOrWhiteSpace(title))
        {
            GroupError = "Group title is required.";
            return;
        }

        if (title.Length > 100)
        {
            GroupError = "Title cannot exceed 100 characters.";
            return;
        }

        if (GroupMembers.Count == 0)
        {
            GroupError = "Add at least one member.";
            return;
        }

        IsCreatingGroup = true;

        try
        {
            var conversation =
                await _conversationsApi.CreateGroupAsync(
                    title,
                    GroupMembers.ToArray());

            await RefreshConversationsAsync();

            IsProfileTabOpen = false;
            SelectedConversation = Conversations.FirstOrDefault(
                c => c.ConversationId == conversation.ConversationId);

            IsGroupDialogOpen = false;
            GroupTitle = "";
            GroupMemberUsername = "";
            GroupError = "";
            GroupMembers.Clear();
        }
        catch (Exception ex)
        {
            GroupError = ex.Message;
        }
        finally
        {
            IsCreatingGroup = false;
        }
    }

    partial void OnSelectedThemeIndexChanged(int value)
    {
        if (value < 0 || value >= ThemeService.All.Count)
            return;

        var theme = ThemeService.All[value];
        ThemeService.Apply(theme.Name);

        SelectedAccentColor = theme.Accent;
    }

    partial void OnSelectedConversationChanged(ChatConversation? value)
    {
        IsSelectedChatBlockedByTarget = value is not null && !value.IsGroup && value.HasBlockedMe;
        if (value is not null && IsProfileTabOpen)
        {
            IsProfileTabOpen = false;
        }

        var version = ++_conversationVersion;
        CancelEdit();
        _deleted.Clear();
        _edits.Clear();
        PinnedMessages.Clear();
        IsPinnedDialogOpen = false;

        HasMoreMessages = false;
        IsLoadingHistory = false;
        LoadOlderMessagesCommand.NotifyCanExecuteChanged();

        Messages.Clear();

        if (value is null)
            return;

        _ = LoadConversationAsync(value.ConversationId, version);
    }

    private static List<ChatMessage> MergeGroupedMessages(IEnumerable<MessageDateGroup> groups)
    {
        var mergedByDate = new Dictionary<DateOnly, List<ChatMessage>>();
        var unparsed = new List<ChatMessage>();

        foreach (var group in groups)
        {
            if (group.Messages is null || group.Messages.Count == 0)
                continue;

            if (group.TryGetDateOnly(out var date))
            {
                if (!mergedByDate.TryGetValue(date, out var list))
                {
                    list = new List<ChatMessage>();
                    mergedByDate[date] = list;
                }

                list.AddRange(group.Messages);
            }
            else
            {
                unparsed.AddRange(group.Messages);
            }
        }

        return mergedByDate
            .OrderBy(kvp => kvp.Key)
            .SelectMany(kvp => kvp.Value.OrderBy(m => m.CreatedAtUtc).ThenBy(m => m.MessageId))
            .Concat(unparsed.OrderBy(m => m.CreatedAtUtc).ThenBy(m => m.MessageId))
            .ToList();
    }

    private void SyncTimelineItems()
    {
        var desired = new List<object>(Messages.Count + 8);
        var existingSeparators = TimelineItems
            .OfType<DateSeparatorItem>()
            .GroupBy(s => s.Date)
            .ToDictionary(g => g.Key, g => g.First());

        DateOnly? currentDate = null;

        foreach (var message in Messages)
        {
            var localDateTime = DateTime.SpecifyKind(message.CreatedAtUtc, DateTimeKind.Utc).ToLocalTime();
            var messageDate = DateOnly.FromDateTime(localDateTime);

            if (currentDate != messageDate)
            {
                currentDate = messageDate;
                var separator = existingSeparators.TryGetValue(messageDate, out var existingSep)
                    ? existingSep
                    : new DateSeparatorItem(messageDate);

                desired.Add(separator);
            }

            desired.Add(message);
        }

        var desiredSet = new HashSet<object>(desired, ReferenceEqualityComparer.Instance);
        for (var i = TimelineItems.Count - 1; i >= 0; i--)
        {
            if (!desiredSet.Contains(TimelineItems[i]))
                TimelineItems.RemoveAt(i);
        }

        for (var i = 0; i < desired.Count; i++)
        {
            if (i >= TimelineItems.Count)
            {
                TimelineItems.Add(desired[i]);
            }
            else if (!ReferenceEquals(TimelineItems[i], desired[i]))
            {
                var existingIndex = TimelineItems.IndexOf(desired[i]);
                if (existingIndex > i)
                {
                    TimelineItems.Move(existingIndex, i);
                }
                else
                {
                    TimelineItems.Insert(i, desired[i]);
                }
            }
        }

        while (TimelineItems.Count > desired.Count)
            TimelineItems.RemoveAt(TimelineItems.Count - 1);
    }

    private async Task LoadConversationAsync(
        Guid conversationId,
        int version)
    {
        Status = "Loading...";

        try
        {
            await _signalR.JoinConversationAsync(conversationId);

            if (!IsCurrentConversation(conversationId, version))
                return;

            var groupedHistory = await _messagesApi.GetGroupedMessagesAsync(
                conversationId,
                limit: PageSize);

            if (!IsCurrentConversation(conversationId, version))
                return;

            var history = MergeGroupedMessages(groupedHistory);

            Messages.Clear();
            HasMoreMessages = history.Count == PageSize;

            foreach (var message in history)
                AddMessage(message);

            Status = "Connected";

            if (SelectedConversation is { } currentChat)
            {
                RestoreEncryptedHistory(currentChat.ConversationId);
                RefreshPinnedMessagesFromLocal();
                _ = LoadPinnedMessagesAsync(conversationId, version);
                _ = RefreshSelectedChatBlockStatusAsync(currentChat, version);
            }

            await AfterConversationLoadedAsync(conversationId);
        }
        catch (Exception ex)
        {
            if (IsCurrentConversation(conversationId, version))
                Status = $"Load error: {ex.Message}";
        }
        finally
        {
            if (IsCurrentConversation(conversationId, version))
                LoadOlderMessagesCommand.NotifyCanExecuteChanged();
        }
    }

    private async Task RefreshSelectedChatBlockStatusAsync(ChatConversation conversation, int version)
    {
        if (conversation.IsGroup || string.IsNullOrWhiteSpace(conversation.TargetUsername))
            return;

        try
        {
            var profile = await _usersApi.GetUserProfileAsync(conversation.TargetUsername);
            if (profile is null || !IsCurrentConversation(conversation.ConversationId, version))
                return;

            conversation.IsBlockedByMe = profile.IsBlockedByMe;
            conversation.HasBlockedMe = profile.HasBlockedMe;
            IsSelectedChatBlockedByTarget = profile.HasBlockedMe;
        }
        catch
        {
            // Ігноруємо помилку фонової перевірки
        }
    }

    [RelayCommand(CanExecute = nameof(CanLoadOlderMessages))]
    private async Task LoadOlderMessagesAsync()
    {
        var conversation = SelectedConversation;

        if (conversation is null || IsLoadingHistory || !HasMoreMessages)
            return;

        var oldestMessage = Messages.FirstOrDefault();

        if (oldestMessage is null)
            return;

        var version = _conversationVersion;
        IsLoadingHistory = true;

        try
        {
            var groupedOlder = await _messagesApi.GetGroupedMessagesAsync(
                conversation.ConversationId,
                limit: PageSize,
                beforeUtc: oldestMessage.CreatedAtUtc);

            if (!IsCurrentConversation(conversation.ConversationId, version))
                return;

            var olderMessages = MergeGroupedMessages(groupedOlder);

            var existingIds = Messages
                .Select(m => m.MessageId)
                .ToHashSet();

            foreach (var message in olderMessages
                .OrderByDescending(m => m.CreatedAtUtc))
            {
                if (existingIds.Add(message.MessageId) && !_deleted.Contains(message.MessageId))
                    Messages.Insert(0, Prepare(message));
            }

            RefreshPinnedMessagesFromLocal();
            HasMoreMessages = olderMessages.Count == PageSize;
        }
        catch (Exception ex)
        {
            if (IsCurrentConversation(conversation.ConversationId, version))
                Status = $"History error: {ex.Message}";
        }
        finally
        {
            if (IsCurrentConversation(conversation.ConversationId, version))
            {
                IsLoadingHistory = false;
                LoadOlderMessagesCommand.NotifyCanExecuteChanged();
            }
        }
    }

    private bool CanLoadOlderMessages() =>
        SelectedConversation is not null
        && !IsLoadingHistory
        && HasMoreMessages;

    private bool IsCurrentConversation(
        Guid conversationId,
        int version) =>
        version == _conversationVersion
        && SelectedConversation?.ConversationId == conversationId;

    [RelayCommand]
    private void EditMessage(ChatMessage? message) => StartEdit(message);

    [RelayCommand]
    private void StartEdit(ChatMessage? message)
    {
        if (message is null || !message.IsOwnMessage || SelectedConversation?.ConversationId != message.ConversationId) return;
        EditingMessage = message;
        MessageText = message.Content;
    }

    [RelayCommand]
    private void CancelEdit()
    {
        EditingMessage = null;
        MessageText = "";
    }

    [RelayCommand]
    private async Task DeleteMessageAsync(ChatMessage? message)
    {
        if (message is null || !message.IsOwnMessage || SelectedConversation?.ConversationId != message.ConversationId) return;
        try
        {
            if (message.IsEncrypted)
            {
                var chat = SelectedConversation;

                if (chat is null)
                    return;

                await SendEncryptedTextAsync(
                    message.ConversationId,
                    chat.TargetUsername,
                    "",
                    EncryptedChatOperation.Delete,
                    message.MessageId);

                if (EditingMessage?.MessageId == message.MessageId)
                    CancelEdit();

                return;
            }

            await _messagesApi.DeleteMessageAsync(
                message.ConversationId,
                message.MessageId);
        }
        catch (Exception ex) { Status = $"Delete error: {ex.Message}"; }
    }

    [RelayCommand]
    private async Task SendMessageAsync()
    {
        if (SelectedConversation is null)
        {
            if (FilteredConversations.Count == 0)
            {
                Status = "Select or create a conversation first";
                return;
            }

            SelectedConversation = FilteredConversations[0];
        }

        var conversation = SelectedConversation;
        var content = MessageText.Trim();
        var editing = EditingMessage;

        if (conversation is null ||
            content.Length == 0 ||
            content.Length > 4000)
            return;

        try
        {
            if (editing is not null)
            {
                if (!editing.IsOwnMessage ||
                    editing.ConversationId !=
                        conversation.ConversationId)
                    return;

                if (!editing.IsEncrypted)
                {
                    Status = "Legacy message editing is unavailable";
                    return;
                }

                await SendEncryptedTextAsync(
                    conversation.ConversationId,
                    conversation.TargetUsername,
                    content,
                    EncryptedChatOperation.Edit,
                    editing.MessageId);

                if (EditingMessage == editing)
                    CancelEdit();

                return;
            }

            await SendEncryptedTextAsync(
                conversation.ConversationId,
                conversation.TargetUsername,
                content);
        }
        catch (Exception ex)
        {
            Status = $"Send error: {ex.Message}";
            if (conversation is not null &&
                (ex.Message.Contains("blocked", StringComparison.OrdinalIgnoreCase) ||
                 ex.Message.Contains("403", StringComparison.OrdinalIgnoreCase)))
            {
                _ = RefreshSelectedChatBlockStatusAsync(conversation, _conversationVersion);
            }
        }
    }

    private ChatMessage Prepare(ChatMessage message)
    {
        if (!message.IsEncrypted && _edits.TryGetValue(
                message.MessageId,
                out var edited)
            && edited.EditedAtUtc >=
                (message.EditedAtUtc ?? DateTime.MinValue))
        {
            message = edited;
        }

        if (message.IsOwnMessage)
        {
            message.SenderLabel = "You";
        }
        else if (!string.IsNullOrWhiteSpace(
                     message.SenderDisplayName))
        {
            message.SenderLabel =
                message.SenderDisplayName;
        }
        else if (SelectedConversation?.Type == "Direct")
        {
            message.SenderLabel =
                SelectedConversation.DisplayName;
        }
        else
        {
            message.SenderLabel = message.SenderAccountId;
        }

        message.IsPinned = PinnedMessages.Any(p => p.MessageId == message.MessageId);
        ApplyStoredStatus(message);

        return message;
    }

    private void OnMessageEdited(ChatMessage message) => Dispatcher.UIThread.Post(() =>
    {
        if (Messages.Any(m =>
            m.MessageId == message.MessageId &&
            m.IsEncrypted))
            return;

        if (SelectedConversation?.ConversationId != message.ConversationId || _deleted.Contains(message.MessageId)) return;
        if (_edits.TryGetValue(message.MessageId, out var previous) && previous.EditedAtUtc > message.EditedAtUtc) return;
        _edits[message.MessageId] = message;
        var existing = Messages.FirstOrDefault(m => m.MessageId == message.MessageId);
        if (existing is not null && (existing.EditedAtUtc ?? DateTime.MinValue) <= message.EditedAtUtc)
        {
            Messages[Messages.IndexOf(existing)] = Prepare(message);
            RefreshPinnedMessagesFromLocal();
        }
    });

    private void OnMessageDeleted(MessageDeletedEvent message) => Dispatcher.UIThread.Post(() =>
    {
        if (Messages.Any(m =>
            m.MessageId == message.MessageId &&
            m.IsEncrypted))
            return;

        if (SelectedConversation?.ConversationId != message.ConversationId) return;
        _deleted.Add(message.MessageId);
        _edits.Remove(message.MessageId);
        var existing = Messages.FirstOrDefault(m => m.MessageId == message.MessageId);
        if (existing is not null) Messages.Remove(existing);
        if (EditingMessage?.MessageId == message.MessageId) CancelEdit();
        ApplyUnpinLocally(message.ConversationId, message.MessageId);
        LoadOlderMessagesCommand.NotifyCanExecuteChanged();
    });

    private void OnMessageReceived(ChatMessage message)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (SelectedConversation?.ConversationId == message.ConversationId)
            {
                AddMessage(message);
                RequestMarkRead();
            }
        });
    }

    private void AddMessage(ChatMessage message)
    {
        var existing = Messages.FirstOrDefault(
            m => m.MessageId == message.MessageId);

        if (message.IsEncrypted)
        {
            _deleted.Remove(message.MessageId);
            _edits.Remove(message.MessageId);

            if (existing is not null)
            {
                if (!existing.IsEncrypted)
                {
                    Messages[Messages.IndexOf(existing)] =
                        Prepare(message);
                    RefreshPinnedMessagesFromLocal();
                }

                return;
            }
        }
        else if (existing is not null ||
                 _deleted.Contains(message.MessageId))
        {
            return;
        }

        var prepared = Prepare(message);
        if (Messages.Count == 0 || Messages[^1].CreatedAtUtc <= prepared.CreatedAtUtc)
        {
            Messages.Add(prepared);
        }
        else
        {
            var insertIndex = 0;
            while (insertIndex < Messages.Count && Messages[insertIndex].CreatedAtUtc <= prepared.CreatedAtUtc)
                insertIndex++;

            Messages.Insert(insertIndex, prepared);
        }

        if (prepared.IsPinned)
        {
            RefreshPinnedMessagesFromLocal();
        }

        LoadOlderMessagesCommand.NotifyCanExecuteChanged();
    }

    private void OnReconnected()
    {
        Dispatcher.UIThread.Post(() =>
        {
            _ = RefreshConversationsAsync();
            _ = RejoinAsync();
        });
    }

    private async Task RejoinAsync()
    {
        var conversation = SelectedConversation;

        if (conversation is null)
            return;

        var version = _conversationVersion;

        try
        {
            await _signalR.JoinConversationAsync(conversation.ConversationId);

            if (!IsCurrentConversation(conversation.ConversationId, version))
                return;

            var groupedHistory = await _messagesApi.GetGroupedMessagesAsync(
                conversation.ConversationId,
                limit: PageSize);

            if (!IsCurrentConversation(conversation.ConversationId, version))
                return;

            var history = MergeGroupedMessages(groupedHistory);

            Messages.Clear();
            HasMoreMessages = history.Count == PageSize;
            foreach (var message in history)
                AddMessage(message);

            Status = "Reconnected";

            RestoreEncryptedHistory(conversation.ConversationId);
            RefreshPinnedMessagesFromLocal();
            _ = LoadPinnedMessagesAsync(conversation.ConversationId, version);
            _ = RefreshSelectedChatBlockStatusAsync(conversation, version);
            await AfterConversationLoadedAsync(conversation.ConversationId);
        }
        catch (Exception ex)
        {
            if (IsCurrentConversation(conversation.ConversationId, version))
                Status = $"Reconnect error: {ex.Message}";
        }
    }

    private void OnUserPresenceChanged(string username, bool isOnline) => Dispatcher.UIThread.Post(() =>
    {
        var chat = Conversations.FirstOrDefault(c =>
            string.Equals(c.TargetUsername, username, StringComparison.OrdinalIgnoreCase));
        if (chat != null)
        {
            chat.IsOnline = isOnline;
        }
    });

    // ============ PINNED MESSAGES COMMANDS & LOGIC ============

    [RelayCommand]
    private void OpenPinnedDialog()
    {
        if (SelectedConversation is null)
            return;

        RefreshPinnedMessagesFromLocal();
        IsPinnedDialogOpen = true;
    }

    [RelayCommand]
    private void ClosePinnedDialog()
    {
        IsPinnedDialogOpen = false;
    }

    [RelayCommand]
    private async Task TogglePinMessageAsync(ChatMessage? message)
    {
        var conversation = SelectedConversation;
        if (conversation is null || message is null || message.ConversationId != conversation.ConversationId)
            return;

        try
        {
            if (message.IsPinned)
            {
                await _pinsApi.UnpinMessageAsync(conversation.ConversationId, message.MessageId);
                ApplyUnpinLocally(conversation.ConversationId, message.MessageId);
                Status = "Message unpinned";
            }
            else
            {
                var created = await _pinsApi.PinMessageAsync(conversation.ConversationId, message.MessageId);
                if (created is not null)
                {
                    ApplyPinLocally(created);
                }
                else
                {
                    await LoadPinnedMessagesAsync(conversation.ConversationId, _conversationVersion);
                }

                Status = "Message pinned";
            }
        }
        catch (Exception ex)
        {
            Status = $"Pin error: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task UnpinMessageByIdAsync(Guid messageId)
    {
        var conversation = SelectedConversation;
        if (conversation is null || messageId == Guid.Empty)
            return;

        try
        {
            await _pinsApi.UnpinMessageAsync(conversation.ConversationId, messageId);
            ApplyUnpinLocally(conversation.ConversationId, messageId);
            Status = "Message unpinned";
        }
        catch (Exception ex)
        {
            Status = $"Unpin error: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task UnpinLatestMessageAsync()
    {
        if (LatestPinnedMessage is { } latest)
        {
            await UnpinMessageByIdAsync(latest.MessageId);
        }
    }

    [RelayCommand]
    private void JumpToPinnedMessage(PinnedMessageItem? item)
    {
        var targetId = item?.MessageId ?? LatestPinnedMessage?.MessageId;
        if (!targetId.HasValue)
            return;

        IsPinnedDialogOpen = false;

        var targetMessage = Messages.FirstOrDefault(m => m.MessageId == targetId.Value);
        if (targetMessage is not null)
        {
            ScrollToMessageRequested?.Invoke(targetMessage);
        }
        else
        {
            Status = "Message is in older history — click 'Load older messages'";
        }
    }

    private async Task LoadPinnedMessagesAsync(Guid conversationId, int version)
    {
        IsLoadingPinnedMessages = true;
        try
        {
            var pins = await _pinsApi.GetPinnedMessagesAsync(conversationId);
            if (!IsCurrentConversation(conversationId, version))
                return;

            PinnedMessages.Clear();
            foreach (var pin in pins.OrderByDescending(p => p.PinnedAtUtc))
            {
                PinnedMessages.Add(BuildPinnedItem(pin));
            }

            SyncMessagePinnedFlags();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Pins] Failed to load pinned messages: {ex.Message}");
        }
        finally
        {
            if (IsCurrentConversation(conversationId, version))
                IsLoadingPinnedMessages = false;
        }
    }

    private PinnedMessageItem BuildPinnedItem(PinnedMessageResponse pin)
    {
        var localMsg = Messages.FirstOrDefault(m => m.MessageId == pin.MessageId);

        var senderLabel = localMsg?.SenderLabel;
        if (string.IsNullOrWhiteSpace(senderLabel))
        {
            senderLabel = string.Equals(pin.SenderAccountId, CurrentAccountId, StringComparison.Ordinal)
                ? "You"
                : (!string.IsNullOrWhiteSpace(pin.SenderDisplayName)
                    ? pin.SenderDisplayName
                    : (SelectedConversation?.Type == "Direct"
                        ? SelectedConversation.DisplayName
                        : pin.SenderAccountId));
        }

        var content = !string.IsNullOrWhiteSpace(pin.Content)
            ? pin.Content
            : localMsg?.Content;

        var isPlaceholder = string.IsNullOrWhiteSpace(content);

        return new PinnedMessageItem
        {
            PinId = pin.PinId,
            ConversationId = pin.ConversationId,
            MessageId = pin.MessageId,
            PinnedByAccountId = pin.PinnedByAccountId,
            PinnedByUsername = pin.PinnedByUsername,
            PinnedByDisplayName = pin.PinnedByDisplayName,
            PinnedAtUtc = pin.PinnedAtUtc,
            SenderAccountId = pin.SenderAccountId,
            SenderDisplayName = pin.SenderDisplayName,
            MessageCreatedAtUtc = localMsg?.CreatedAtUtc ?? pin.MessageCreatedAtUtc,
            SenderLabel = senderLabel,
            DisplayContent = isPlaceholder ? "Encrypted message (not in local cache)" : content!,
            IsEncryptedPlaceholder = isPlaceholder
        };
    }

    private void RefreshPinnedMessagesFromLocal()
    {
        foreach (var item in PinnedMessages)
        {
            var localMsg = Messages.FirstOrDefault(m => m.MessageId == item.MessageId);
            if (localMsg is not null && !string.IsNullOrWhiteSpace(localMsg.Content))
            {
                item.DisplayContent = localMsg.Content;
                item.SenderLabel = localMsg.SenderLabel;
                item.IsEncryptedPlaceholder = false;
            }
        }

        SyncMessagePinnedFlags();
    }

    private void SyncMessagePinnedFlags()
    {
        var pinnedIds = PinnedMessages.Select(p => p.MessageId).ToHashSet();

        for (var i = 0; i < Messages.Count; i++)
        {
            var msg = Messages[i];
            var shouldBePinned = pinnedIds.Contains(msg.MessageId);
            if (msg.IsPinned != shouldBePinned)
            {
                msg.IsPinned = shouldBePinned;
            }
        }
    }

    private void ApplyPinLocally(PinnedMessageResponse pin)
    {
        if (SelectedConversation?.ConversationId != pin.ConversationId)
            return;

        var existing = PinnedMessages.FirstOrDefault(p => p.MessageId == pin.MessageId);
        if (existing is not null)
            PinnedMessages.Remove(existing);

        PinnedMessages.Insert(0, BuildPinnedItem(pin));
        SyncMessagePinnedFlags();
    }

    private void ApplyUnpinLocally(Guid conversationId, Guid messageId)
    {
        if (SelectedConversation?.ConversationId != conversationId)
            return;

        var existing = PinnedMessages.FirstOrDefault(p => p.MessageId == messageId);
        if (existing is not null)
            PinnedMessages.Remove(existing);

        SyncMessagePinnedFlags();
    }

    private void OnMessagePinned(PinnedMessageResponse pin) =>
        Dispatcher.UIThread.Post(() => ApplyPinLocally(pin));

    private void OnMessageUnpinned(Guid conversationId, Guid messageId) =>
        Dispatcher.UIThread.Post(() => ApplyUnpinLocally(conversationId, messageId));

    public async ValueTask DisposeAsync()
    {
        await StopEncryptionAsync();
        UnsubscribeSocialEvents();
        _signalR.MessageReceived -= OnMessageReceived;
        _signalR.MessageEdited -= OnMessageEdited;
        _signalR.MessageDeleted -= OnMessageDeleted;
        _signalR.ConversationCreated -= OnConversationCreated;
        _signalR.Reconnected -= OnReconnected;
        _signalR.UserPresenceChanged -= OnUserPresenceChanged;
        _signalR.MessagePinned -= OnMessagePinned;
        _signalR.MessageUnpinned -= OnMessageUnpinned;

        await _signalR.DisposeAsync();
    }
}

public sealed record StreamWithFileName(Stream Stream, string FileName);
