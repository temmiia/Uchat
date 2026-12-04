
using Avalonia.Controls;
using UChat.App.ViewModels;

namespace UChat.App.Tests;

public sealed class MainViewModelTests
{
    private sealed class UnmappedDummyViewModel : ViewModelBase;

    #region Initial State & Lifecycle

    [Fact]
    public async Task Constructor_SetsExpectedDefaults_And_CommandsCannotExecuteInitially()
    {
        await using var vm = new MainViewModel();

        Assert.Empty(vm.Conversations);
        Assert.Empty(vm.FilteredConversations);
        Assert.Empty(vm.Messages);
        Assert.Empty(vm.GroupMembers);

        Assert.Equal(string.Empty, vm.SearchText);
        Assert.Null(vm.SelectedConversation);
        Assert.Equal(string.Empty, vm.NewChatUsername);
        Assert.False(vm.IsNewChatInputVisible);
        Assert.False(vm.IsGroupDialogOpen);
        Assert.False(vm.IsSettingsDialogOpen);

        Assert.Equal("Blue", vm.SelectedMascotColor);
        Assert.True(vm.IsMascotBlue);
        Assert.False(vm.IsMascotPink);
        Assert.False(vm.IsMascotPurple);
        Assert.False(vm.IsMascotGreen);

        Assert.Equal("None", vm.SelectedMascotHat);
        Assert.True(vm.IsHatNone);
        Assert.False(vm.IsHatWitch);
        Assert.False(vm.IsHatLuffy);
        Assert.False(vm.IsHatChristmas);

        Assert.Equal(0, vm.SelectedThemeIndex);

        Assert.Equal(string.Empty, vm.GroupTitle);
        Assert.Equal(string.Empty, vm.GroupMemberUsername);
        Assert.Equal(string.Empty, vm.GroupError);
        Assert.False(vm.IsCreatingGroup);
        Assert.True(vm.CanEditGroup);

        Assert.Equal(string.Empty, vm.MessageText);
        Assert.Null(vm.EditingMessage);
        Assert.False(vm.IsEditing);
        Assert.Equal("Send", vm.SendButtonText);
        Assert.Equal("Connecting...", vm.Status);
        Assert.False(vm.IsLoadingHistory);
        Assert.False(vm.HasMoreMessages);

        Assert.False(vm.CreateChatCommand.CanExecute(null));
        Assert.False(vm.LoadOlderMessagesCommand.CanExecute(null));
    }

    [Fact]
    public async Task DisposeAsync_CalledTwice_IsIdempotentAndDoesNotThrow()
    {
        var vm = new MainViewModel();
        await vm.DisposeAsync();
        await vm.DisposeAsync();
    }

    #endregion

    #region Direct Chat Input & CanCreateChat

    [Fact]
    public async Task ToggleNewChatInputCommand_TogglesVisibilityBoolean()
    {
        await using var vm = new MainViewModel();

        Assert.False(vm.IsNewChatInputVisible);

        vm.ToggleNewChatInputCommand.Execute(null);
        Assert.True(vm.IsNewChatInputVisible);

        vm.ToggleNewChatInputCommand.Execute(null);
        Assert.False(vm.IsNewChatInputVisible);
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData("\t\n", false)]
    [InlineData("alice", true)]
    [InlineData("  bob  ", true)]
    public async Task NewChatUsername_UpdatesCreateChatCommandCanExecute(string username, bool expectedCanExecute)
    {
        await using var vm = new MainViewModel();

        vm.NewChatUsername = username;

        Assert.Equal(expectedCanExecute, vm.CreateChatCommand.CanExecute(null));
    }

    [Fact]
    public async Task CreateChatCommand_WithWhitespaceOnly_DoesNotModifyStatus()
    {
        await using var vm = new MainViewModel();
        vm.NewChatUsername = "    ";

        await vm.CreateChatCommand.ExecuteAsync(null);

        Assert.Equal("Connecting...", vm.Status);
    }

    #endregion

    #region Group Dialog & Members Management

    [Fact]
    public async Task OpenAndCloseGroupDialog_ResetsAllGroupFields()
    {
        await using var vm = new MainViewModel();
        vm.GroupTitle = "Old Title";
        vm.GroupMemberUsername = "old_user";
        vm.GroupError = "Old error";
        vm.GroupMembers.Add("existing_member");

        vm.OpenGroupDialogCommand.Execute(null);

        Assert.True(vm.IsGroupDialogOpen);
        Assert.Equal(string.Empty, vm.GroupTitle);
        Assert.Equal(string.Empty, vm.GroupMemberUsername);
        Assert.Equal(string.Empty, vm.GroupError);
        Assert.Empty(vm.GroupMembers);

        vm.GroupTitle = "Temp";
        vm.GroupMembers.Add("temp_user");

        vm.CloseGroupDialogCommand.Execute(null);

        Assert.False(vm.IsGroupDialogOpen);
        Assert.Equal(string.Empty, vm.GroupTitle);
        Assert.Empty(vm.GroupMembers);
    }

    [Fact]
    public async Task GroupDialogCommands_WhenIsCreatingGroupTrue_AreBlocked()
    {
        await using var vm = new MainViewModel();
        vm.OpenGroupDialogCommand.Execute(null);
        vm.GroupTitle = "Locked Group";
        vm.GroupMembers.Add("alice");
        vm.GroupMemberUsername = "bob";
        vm.IsCreatingGroup = true;

        Assert.False(vm.CanEditGroup);

        vm.AddGroupMemberCommand.Execute(null);
        Assert.Single(vm.GroupMembers);

        vm.RemoveGroupMemberCommand.Execute("alice");
        Assert.Single(vm.GroupMembers);

        vm.CloseGroupDialogCommand.Execute(null);
        Assert.True(vm.IsGroupDialogOpen);
        Assert.Equal("Locked Group", vm.GroupTitle);

        vm.GroupTitle = "Attempted overwrite";
        vm.OpenGroupDialogCommand.Execute(null);
        Assert.Equal("Attempted overwrite", vm.GroupTitle);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("@")]
    [InlineData("   @@@   ")]
    public async Task AddGroupMemberCommand_EmptyOrOnlyAtSymbols_SetsErrorAndDoesNotAdd(string rawInput)
    {
        await using var vm = new MainViewModel();
        vm.GroupMemberUsername = rawInput;

        vm.AddGroupMemberCommand.Execute(null);

        Assert.Equal("Enter a username.", vm.GroupError);
        Assert.Empty(vm.GroupMembers);
    }

    [Fact]
    public async Task AddGroupMemberCommand_TrimsWhitespaceAndAtPrefix_AndRejectsCaseInsensitiveDuplicates()
    {
        await using var vm = new MainViewModel();
        vm.GroupError = "Previous error";
        vm.GroupMemberUsername = "   @@Alice_Dev   ";

        vm.AddGroupMemberCommand.Execute(null);

        Assert.Equal(string.Empty, vm.GroupError);
        Assert.Equal(string.Empty, vm.GroupMemberUsername);
        Assert.Equal("Alice_Dev", Assert.Single(vm.GroupMembers));

        // Ð¡Ð¿Ñ€Ð¾Ð±Ð° Ð´Ð¾Ð´Ð°Ñ‚Ð¸ Ñ‚Ð¾Ð³Ð¾ ÑÐ°Ð¼Ð¾Ð³Ð¾ ÐºÐ¾Ñ€Ð¸ÑÑ‚ÑƒÐ²Ð°Ñ‡Ð° Ð² Ñ–Ð½ÑˆÐ¾Ð¼Ñƒ Ñ€ÐµÐ³Ñ–ÑÑ‚Ñ€Ñ– Ñ‚Ð° Ð· '@'
        vm.GroupMemberUsername = "@alice_dev";
        vm.AddGroupMemberCommand.Execute(null);

        Assert.Equal("User is already added.", vm.GroupError);
        Assert.Single(vm.GroupMembers);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("non_existent_user")]
    public async Task RemoveGroupMemberCommand_NullWhitespaceOrUnknown_DoesNotThrowOrModifyList(string? target)
    {
        await using var vm = new MainViewModel();
        vm.GroupMembers.Add("alice");

        vm.RemoveGroupMemberCommand.Execute(target);

        Assert.Equal("alice", Assert.Single(vm.GroupMembers));
    }

    [Fact]
    public async Task RemoveGroupMemberCommand_ExistingUser_RemovesFromList()
    {
        await using var vm = new MainViewModel();
        vm.GroupMembers.Add("alice");
        vm.GroupMembers.Add("bob");

        vm.RemoveGroupMemberCommand.Execute("alice");

        Assert.Equal("bob", Assert.Single(vm.GroupMembers));
    }

    [Theory]
    [InlineData("")]
    [InlineData("    ")]
    public async Task CreateGroupCommand_EmptyOrWhitespaceTitle_SetsRequiredError(string invalidTitle)
    {
        await using var vm = new MainViewModel();
        vm.GroupTitle = invalidTitle;
        vm.GroupMembers.Add("alice");

        await vm.CreateGroupCommand.ExecuteAsync(null);

        Assert.Equal("Group title is required.", vm.GroupError);
        Assert.False(vm.IsCreatingGroup);
    }

    [Fact]
    public async Task CreateGroupCommand_TitleExceeding100Chars_SetsLengthError()
    {
        await using var vm = new MainViewModel();
        vm.GroupTitle = new string('X', 101);
        vm.GroupMembers.Add("alice");

        await vm.CreateGroupCommand.ExecuteAsync(null);

        Assert.Equal("Title cannot exceed 100 characters.", vm.GroupError);
        Assert.False(vm.IsCreatingGroup);
    }

    [Fact]
    public async Task CreateGroupCommand_TitleExactly100CharsWithOuterSpaces_PassesTitleValidationAndChecksMembers()
    {
        await using var vm = new MainViewModel();
        vm.GroupTitle = "  " + new string('X', 100) + "  ";

        await vm.CreateGroupCommand.ExecuteAsync(null);

        Assert.Equal("Add at least one member.", vm.GroupError);
        Assert.False(vm.IsCreatingGroup);
    }

    [Fact]
    public async Task CreateGroupCommand_WhenAlreadyCreating_ReturnsImmediately()
    {
        await using var vm = new MainViewModel();
        vm.GroupTitle = "";
        vm.GroupError = "Keep existing error";
        vm.IsCreatingGroup = true;

        await vm.CreateGroupCommand.ExecuteAsync(null);

        Assert.Equal("Keep existing error", vm.GroupError);
        Assert.True(vm.IsCreatingGroup);
    }

    #endregion

    #region Settings & Mascot Customization

    [Fact]
    public async Task OpenAndCloseSettingsDialog_UpdatesVisibility()
    {
        await using var vm = new MainViewModel();

        vm.OpenSettingsDialogCommand.Execute(null);
        Assert.True(vm.IsSettingsDialogOpen);

        vm.CloseSettingsDialogCommand.Execute(null);
        Assert.False(vm.IsSettingsDialogOpen);
    }

    [Theory]
    [InlineData("Pink")]
    [InlineData("Purple")]
    [InlineData("Green")]
    [InlineData("Blue")]
    [InlineData("UnknownColor")]
    public async Task SelectedMascotColor_UpdatesSelectionFlags(
        string color)
    {
        await using var vm = new MainViewModel();

        vm.SelectedMascotColor = color;

        Assert.Equal(color, vm.SelectedMascotColor);

        Assert.Equal(color == "Pink", vm.IsMascotPink);
        Assert.Equal(color == "Purple", vm.IsMascotPurple);
        Assert.Equal(color == "Green", vm.IsMascotGreen);
        Assert.Equal(color == "Blue", vm.IsMascotBlue);
    }

    [Theory]
    [InlineData("Pink")]
    [InlineData("Purple")]
    [InlineData("Green")]
    [InlineData("Blue")]
    [InlineData("UnknownColor")]
    public async Task SelectMascotColorCommand_UpdatesColorAndFlags(
        string color)
    {
        await using var vm = new MainViewModel();

        vm.SelectMascotColorCommand.Execute(color);

        Assert.Equal(color, vm.SelectedMascotColor);

        Assert.Equal(color == "Pink", vm.IsMascotPink);
        Assert.Equal(color == "Purple", vm.IsMascotPurple);
        Assert.Equal(color == "Green", vm.IsMascotGreen);
        Assert.Equal(color == "Blue", vm.IsMascotBlue);
    }

    [Theory]
    [InlineData("Witch")]
    [InlineData("Luffy")]
    [InlineData("Christmas")]
    [InlineData("None")]
    [InlineData("UnknownHat")]
    public async Task SelectedMascotHat_UpdatesSelectionFlags(
        string hat)
    {
        await using var vm = new MainViewModel();

        vm.SelectedMascotHat = hat;

        Assert.Equal(hat, vm.SelectedMascotHat);

        Assert.Equal(hat == "Witch", vm.IsHatWitch);
        Assert.Equal(hat == "Luffy", vm.IsHatLuffy);
        Assert.Equal(hat == "Christmas", vm.IsHatChristmas);
        Assert.Equal(hat == "None", vm.IsHatNone);
    }

    public MainViewModelTests()
    {
        AvaloniaTestApp.Initialize();
    }

    [Theory]
    [InlineData("Witch", "Witch")]
    [InlineData("Luffy", "Luffy")]
    [InlineData("None", "None")]
    [InlineData("Christmas", "Christmas")]
    [InlineData("Santa", "Christmas")]
    [InlineData("santa", "Christmas")]
    [InlineData("SANTA", "Christmas")]
    [InlineData("UnknownHat", "UnknownHat")]
    public async Task SelectMascotHatCommand_UpdatesHatAndFlags(
        string inputHat,
        string expectedHat)
    {
        await using var vm = new MainViewModel();

        vm.SelectMascotHatCommand.Execute(inputHat);

        Assert.Equal(expectedHat, vm.SelectedMascotHat);

        Assert.Equal(
            expectedHat == "Witch",
            vm.IsHatWitch);

        Assert.Equal(
            expectedHat == "Luffy",
            vm.IsHatLuffy);

        Assert.Equal(
            expectedHat == "Christmas",
            vm.IsHatChristmas);

        Assert.Equal(
            expectedHat == "None",
            vm.IsHatNone);
    }

    [Fact]
    public async Task ChangingMascotColor_ResetsPreviousSelection()
    {
        await using var vm = new MainViewModel();

        vm.SelectMascotColorCommand.Execute("Pink");

        Assert.True(vm.IsMascotPink);
        Assert.False(vm.IsMascotBlue);

        vm.SelectMascotColorCommand.Execute("Green");

        Assert.False(vm.IsMascotPink);
        Assert.False(vm.IsMascotPurple);
        Assert.False(vm.IsMascotBlue);
        Assert.True(vm.IsMascotGreen);
    }

    [Fact]
    public async Task ChangingMascotHat_ResetsPreviousSelection()
    {
        await using var vm = new MainViewModel();

        vm.SelectMascotHatCommand.Execute("Witch");

        Assert.True(vm.IsHatWitch);
        Assert.False(vm.IsHatNone);

        vm.SelectMascotHatCommand.Execute("Christmas");

        Assert.False(vm.IsHatWitch);
        Assert.False(vm.IsHatLuffy);
        Assert.False(vm.IsHatNone);
        Assert.True(vm.IsHatChristmas);
    }

    #endregion

    #region Messaging, Editing & ViewLocator Guards

    [Fact]
    public async Task SendMessageCommand_WithoutSelectedOrFilteredConversations_SetsPromptStatus()
    {
        await using var vm = new MainViewModel();
        vm.MessageText = "Hello world";

        await vm.SendMessageCommand.ExecuteAsync(null);

        Assert.Equal("Select or create a conversation first", vm.Status);
    }

    [Fact]
    public async Task EditAndDeleteCommands_WithNullMessage_AreSafeNoOps()
    {
        await using var vm = new MainViewModel();
        vm.MessageText = "Draft text";

        vm.StartEditCommand.Execute(null);
        Assert.False(vm.IsEditing);
        Assert.Equal("Send", vm.SendButtonText);
        Assert.Equal("Draft text", vm.MessageText);

        vm.EditMessageCommand.Execute(null);
        Assert.False(vm.IsEditing);

        await vm.DeleteMessageCommand.ExecuteAsync(null);
        Assert.Equal("Connecting...", vm.Status);
    }

    [Fact]
    public async Task CancelEditCommand_ClearsEditingMessageAndDraftText()
    {
        await using var vm = new MainViewModel();
        vm.MessageText = "Draft being edited";

        vm.CancelEditCommand.Execute(null);

        Assert.Null(vm.EditingMessage);
        Assert.False(vm.IsEditing);
        Assert.Equal("Send", vm.SendButtonText);
        Assert.Equal(string.Empty, vm.MessageText);
    }

    [Fact]
    public async Task LoadOlderMessagesCommand_WithoutConversation_DoesNotExecuteOrChangeState()
    {
        await using var vm = new MainViewModel();

        Assert.False(vm.LoadOlderMessagesCommand.CanExecute(null));
        await vm.LoadOlderMessagesCommand.ExecuteAsync(null);

        Assert.False(vm.IsLoadingHistory);
        Assert.Equal("Connecting...", vm.Status);
    }

    [Fact]
    public void ViewLocator_HandlesNullNonViewModelAndUnmappedViewModel()
    {
        var locator = new ViewLocator();

        Assert.False(locator.Match(null));
        Assert.False(locator.Match("plain string"));
        Assert.True(locator.Match(new UnmappedDummyViewModel()));

        Assert.Null(locator.Build(null));

        var fallback = locator.Build(new UnmappedDummyViewModel());
        var textBlock = Assert.IsType<TextBlock>(fallback);
        Assert.StartsWith("Not Found: ", textBlock.Text);
        Assert.Contains("UnmappedDummyView", textBlock.Text);
    }

    #endregion
}
