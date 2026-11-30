using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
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

    public Func<Task<StreamWithFileName?>>? PickAvatarFileFunc { get; set; }

    private static Bitmap GetDefaultAvatar() =>
        new(AssetLoader.Open(new Uri("avares://UChat.App/Assets/default_avatar.png")));

    [ObservableProperty]
    private Bitmap? userAvatar = GetDefaultAvatar();

    [ObservableProperty]
    private string currentUsername = "";

    [ObservableProperty]
    private string currentUserDisplayName = "";

    [ObservableProperty]
    private string? currentUserAvatarUrl;

    [ObservableProperty]
    private bool isUploadingAvatar;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAvatarUploadStatus))]
    private string? avatarUploadStatus;

    public bool HasAvatarUploadStatus => !string.IsNullOrWhiteSpace(AvatarUploadStatus);

    private int _conversationVersion;
    private readonly System.Threading.SemaphoreSlim _refreshLock = new(1);
    private readonly System.Collections.Generic.HashSet<Guid> _deleted = new();
    private readonly System.Collections.Generic.Dictionary<Guid, ChatMessage> _edits = new();

    public ObservableCollection<ChatConversation> Conversations { get; } = new();
    public ObservableCollection<ChatConversation> FilteredConversations { get; } = new();
    public ObservableCollection<ChatMessage> Messages { get; } = new();

    [ObservableProperty]
    private string searchText = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(LoadOlderMessagesCommand))]
    private ChatConversation? selectedConversation;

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
    private bool isProfileDialogOpen;

    [ObservableProperty]
    private string selectedMascotColor = "Blue";

    [ObservableProperty]
    private string selectedMascotHat = "None";

    [ObservableProperty]
    private int selectedMascotColorIndex = 3;

    [ObservableProperty]
    private int selectedMascotHatIndex = 3;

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

    public MainViewModel()
    {
        _signalR.MessageReceived += OnMessageReceived;
        _signalR.MessageEdited += OnMessageEdited;
        _signalR.MessageDeleted += OnMessageDeleted;
        _signalR.ConversationCreated += OnConversationCreated;
        _signalR.Reconnected += OnReconnected;
        _signalR.UserPresenceChanged += OnUserPresenceChanged;
    }

    public async Task InitializeAsync()
    {
        try
        {
            await _signalR.ConnectAsync();
            Status = "Connected";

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
                    existing.AvatarUrl = conversation.AvatarUrl;
                    existing.TargetAvatarUrl = conversation.TargetAvatarUrl;
                    _ = LoadChatAvatarAsync(existing);
                }
            }

            ApplyConversationFilter();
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
            // Если ошибка — останется кружок с инициалами
        }
    }

    private void OnConversationCreated()
    {
        Dispatcher.UIThread.Post(async () =>
        {
            Console.WriteLine("[Chat] Refreshing conversations");

            await RefreshConversationsAsync();

            Console.WriteLine(
                $"[Chat] Conversations count: {Conversations.Count}");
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
        IsSettingsDialogOpen = true;
    }

    [RelayCommand]
    private void CloseSettingsDialog()
    {
        IsSettingsDialogOpen = false;
    }

    [RelayCommand]
    private void OpenProfileDialog()
    {
        IsProfileDialogOpen = true;
        AvatarUploadStatus = null;
        if (string.IsNullOrEmpty(CurrentUsername))
        {
            _ = LoadUserProfileAsync();
        }
    }

    [RelayCommand]
    private void CloseProfileDialog()
    {
        IsProfileDialogOpen = false;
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
                CurrentUsername = profile.Username;
                CurrentUserDisplayName = profile.DisplayName;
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
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Profile] Failed to load user profile: {ex.Message}");
        }
    }

    partial void OnSelectedMascotColorIndexChanged(int value)
    {
        SelectedMascotColor = value switch
        {
            1 => "Purple",
            2 => "Green",
            3 => "Blue",
            _ => "Pink"
        };
    }

    partial void OnSelectedMascotHatIndexChanged(int value)
    {
        SelectedMascotHat = value switch
        {
            1 => "Luffy",
            2 => "Christmas",
            3 => "None",
            _ => "Witch"
        };
    }

    [RelayCommand]
    private void SelectMascotColor(string color)
    {
        SelectedMascotColor = color;
        SelectedMascotColorIndex = color switch
        {
            "Purple" => 1,
            "Green" => 2,
            "Blue" => 3,
            _ => 0
        };
    }

    [RelayCommand]
    private void SelectMascotHat(string hat)
    {
        SelectedMascotHat = hat;
        SelectedMascotHatIndex = hat switch
        {
            "Luffy" => 1,
            "Christmas" or "Santa" => 2,
            "None" => 3,
            _ => 0
        };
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

            SelectedConversation = Conversations.FirstOrDefault(
                c => c.ConversationId == conversation.ConversationId);

            CloseGroupDialog();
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

    partial void OnSelectedConversationChanged(ChatConversation? value)
    {
        var version = ++_conversationVersion;
        CancelEdit();
        _deleted.Clear();
        _edits.Clear();

        HasMoreMessages = false;
        IsLoadingHistory = false;
        LoadOlderMessagesCommand.NotifyCanExecuteChanged();

        Messages.Clear();

        if (value is null)
            return;

        _ = LoadConversationAsync(value.ConversationId, version);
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

            var history = await _messagesApi.GetMessagesAsync(
                conversationId,
                limit: PageSize);

            if (!IsCurrentConversation(conversationId, version))
                return;

            Messages.Clear();
            HasMoreMessages = history.Count == PageSize;

            foreach (var message in history.OrderBy(m => m.CreatedAtUtc))
                AddMessage(message);

            Status = "Connected";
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
            var olderMessages = await _messagesApi.GetMessagesAsync(
                conversation.ConversationId,
                limit: PageSize,
                beforeUtc: oldestMessage.CreatedAtUtc);

            if (!IsCurrentConversation(conversation.ConversationId, version))
                return;

            var existingIds = Messages
                .Select(m => m.MessageId)
                .ToHashSet();

            foreach (var message in olderMessages
                .OrderByDescending(m => m.CreatedAtUtc))
            {
                if (existingIds.Add(message.MessageId) && !_deleted.Contains(message.MessageId))
                    Messages.Insert(0, Prepare(message));
            }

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
        try { await _messagesApi.DeleteMessageAsync(message.ConversationId, message.MessageId); }
        catch (Exception ex) { Status = $"Delete error: {ex.Message}"; }
    }

    [RelayCommand]
    private async Task SendMessageAsync()
    {
        if (SelectedConversation is null)
        {
            if (FilteredConversations.Count > 0)
            {
                SelectedConversation = FilteredConversations[0];
            }
            else
            {
                Status = "Select or create a conversation first";
                return;
            }
        }

        var conversation = SelectedConversation;
        var content = MessageText.Trim();
        var editing = EditingMessage;
        var version = _conversationVersion;

        if (conversation is null || content.Length == 0 || content.Length > 4000) return;

        try
        {
            if (editing is not null)
            {
                if (!editing.IsOwnMessage || editing.ConversationId != conversation.ConversationId) return;

                await _messagesApi.EditMessageAsync(conversation.ConversationId, editing.MessageId, content);

                CancelEdit();
                return;
            }

            await _signalR.SendMessageAsync(conversation.ConversationId, content);
            MessageText = "";
        }
        catch (Exception ex)
        {
            Status = $"Send error: {ex.Message}";
        }
    }

    private ChatMessage Prepare(ChatMessage message)
    {
        if (_edits.TryGetValue(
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

        return message;
    }

    private void OnMessageEdited(ChatMessage message) => Dispatcher.UIThread.Post(() =>
    {
        if (SelectedConversation?.ConversationId != message.ConversationId || _deleted.Contains(message.MessageId)) return;
        if (_edits.TryGetValue(message.MessageId, out var previous) && previous.EditedAtUtc > message.EditedAtUtc) return;
        _edits[message.MessageId] = message;
        var existing = Messages.FirstOrDefault(m => m.MessageId == message.MessageId);
        if (existing is not null && (existing.EditedAtUtc ?? DateTime.MinValue) <= message.EditedAtUtc)
            Messages[Messages.IndexOf(existing)] = Prepare(message);
    });

    private void OnMessageDeleted(MessageDeletedEvent message) => Dispatcher.UIThread.Post(() =>
    {
        if (SelectedConversation?.ConversationId != message.ConversationId) return;
        _deleted.Add(message.MessageId);
        _edits.Remove(message.MessageId);
        var existing = Messages.FirstOrDefault(m => m.MessageId == message.MessageId);
        if (existing is not null) Messages.Remove(existing);
        if (EditingMessage?.MessageId == message.MessageId) CancelEdit();
        LoadOlderMessagesCommand.NotifyCanExecuteChanged();
    });

    private void OnMessageReceived(ChatMessage message)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (SelectedConversation?.ConversationId == message.ConversationId)
                AddMessage(message);
        });
    }

    private void AddMessage(ChatMessage message)
    {
        if (_deleted.Contains(message.MessageId) || Messages.Any(m => m.MessageId == message.MessageId))
            return;

        Messages.Add(Prepare(message));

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

            var history = await _messagesApi.GetMessagesAsync(
                conversation.ConversationId,
                limit: PageSize);

            if (!IsCurrentConversation(conversation.ConversationId, version))
                return;

            Messages.Clear();
            HasMoreMessages = history.Count == PageSize;
            foreach (var message in history.OrderBy(m => m.CreatedAtUtc))
                AddMessage(message);

            Status = "Reconnected";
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

    public async ValueTask DisposeAsync()
    {
        _signalR.MessageReceived -= OnMessageReceived;
        _signalR.MessageEdited -= OnMessageEdited;
        _signalR.MessageDeleted -= OnMessageDeleted;
        _signalR.ConversationCreated -= OnConversationCreated;
        _signalR.Reconnected -= OnReconnected;
        _signalR.UserPresenceChanged -= OnUserPresenceChanged;

        await _signalR.DisposeAsync();
    }
}

public sealed record StreamWithFileName(Stream Stream, string FileName);
