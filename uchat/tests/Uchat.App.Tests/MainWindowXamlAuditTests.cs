using System.Xml.Linq;

namespace UChat.App.Tests;

public sealed class MainWindowXamlAuditTests
{
    private static readonly XNamespace AvaloniaNs = "https://github.com/avaloniaui";
    private static readonly XNamespace XamlNs = "http://schemas.microsoft.com/winfx/2006/xaml";

    [Fact]
    public void RefreshButton_IsRemovedOrHiddenFromVisibleUi()
    {
        var doc = LoadXaml("MainWindow.axaml");

        var refreshButtons = doc.Descendants(AvaloniaNs + "Button")
            .Where(b =>
                string.Equals((string?)b.Attribute("ToolTip.Tip"), "Refresh", StringComparison.OrdinalIgnoreCase) ||
                ((string?)b.Attribute("Command"))?.Contains("RefreshConversationsCommand", StringComparison.Ordinal) == true)
            .ToList();

        foreach (var button in refreshButtons)
        {
            var isHidden = button.AncestorsAndSelf()
                .Any(el => string.Equals((string?)el.Attribute("IsVisible"), "False", StringComparison.OrdinalIgnoreCase));

            Assert.True(isHidden, "Refresh button must not be visible in the UI.");
        }

        // Verify that the left navigation panel (Grid.Column="0") contains only 3 buttons: New Chat, New Group, Settings
        var railStackPanel = doc.Descendants(AvaloniaNs + "StackPanel")
            .First(sp => (string?)sp.Attribute("Grid.Column") == "0");

        var railCommands = railStackPanel.Elements(AvaloniaNs + "Button")
            .Select(b => (string?)b.Attribute("Command") ?? string.Empty)
            .ToList();

        Assert.Equal(3, railCommands.Count);
        Assert.Contains(railCommands, c => c.Contains("ToggleNewChatInputCommand"));
        Assert.Contains(railCommands, c => c.Contains("OpenGroupDialogCommand"));
        Assert.Contains(railCommands, c => c.Contains("OpenSettingsDialogCommand"));
        Assert.DoesNotContain(railCommands, c => c.Contains("RefreshConversationsCommand"));
    }

    [Fact]
    public void MessageTemplate_BindsTimestampDisplayTime_And_OwnMessageStyling()
    {
        var doc = LoadXaml("MainWindow.axaml");

        var messageBorders = doc.Descendants(AvaloniaNs + "Border")
            .Where(b => (string?)b.Attribute("Classes") == "Msg")
            .ToList();

        var msgBubble = Assert.Single(messageBorders);
        Assert.Equal("{Binding IsOwnMessage}", (string?)msgBubble.Attribute("Classes.own"));

        var timeBlock = msgBubble.Descendants(AvaloniaNs + "TextBlock")
            .FirstOrDefault(tb => (string?)tb.Attribute("Classes") == "MsgTime");

        Assert.NotNull(timeBlock);
        Assert.Equal("{Binding DisplayTime}", (string?)timeBlock.Attribute("Text"));
        Assert.Equal("Right", (string?)timeBlock.Attribute("HorizontalAlignment"));
    }

    [Fact]
    public void MessageContextMenu_RestrictsEditAndDeleteToOwnMessagesOnly()
    {
        var doc = LoadXaml("MainWindow.axaml");

        var menuItems = doc.Descendants(AvaloniaNs + "MenuItem").ToList();
        var editItem = menuItems.Single(m => (string?)m.Attribute("Header") == "Edit");
        var deleteItem = menuItems.Single(m => (string?)m.Attribute("Header") == "Delete");

        Assert.Equal("{Binding IsOwnMessage}", (string?)editItem.Attribute("IsVisible"));
        Assert.Equal("{Binding IsOwnMessage}", (string?)deleteItem.Attribute("IsVisible"));
    }

    [Fact]
    public void GroupDialog_ContainsAllRequiredGroupAndMemberBindings()
    {
        var doc = LoadXaml("MainWindow.axaml");

        var groupOverlay = doc.Descendants(AvaloniaNs + "Border")
            .Single(b => (string?)b.Attribute("IsVisible") == "{Binding IsGroupDialogOpen}");

        var textBoxes = groupOverlay.Descendants(AvaloniaNs + "TextBox").ToList();
        Assert.Contains(textBoxes, tb => ((string?)tb.Attribute("Text"))?.Contains("GroupTitle") == true);
        Assert.Contains(textBoxes, tb => ((string?)tb.Attribute("Text"))?.Contains("GroupMemberUsername") == true);

        var buttons = groupOverlay.Descendants(AvaloniaNs + "Button").ToList();
        Assert.Contains(buttons, b => ((string?)b.Attribute("Command"))?.Contains("AddGroupMemberCommand") == true);
        Assert.Contains(buttons, b => ((string?)b.Attribute("Command"))?.Contains("RemoveGroupMemberCommand") == true);
        Assert.Contains(buttons, b => ((string?)b.Attribute("Command"))?.Contains("CreateGroupCommand") == true);
        Assert.Contains(buttons, b => ((string?)b.Attribute("Command"))?.Contains("CloseGroupDialogCommand") == true);

        var itemsControls = groupOverlay.Descendants(AvaloniaNs + "ItemsControl").ToList();
        Assert.Contains(itemsControls, ic => (string?)ic.Attribute("ItemsSource") == "{Binding GroupMembers}");

        var errorBlocks = groupOverlay.Descendants(AvaloniaNs + "TextBlock").ToList();
        Assert.Contains(errorBlocks, tb => (string?)tb.Attribute("Text") == "{Binding GroupError}");
    }

    [Fact]
    public void InputControls_EnforceMaxLengthAndConversationSelectionGuards()
    {
        var doc = LoadXaml("MainWindow.axaml");

        var newChatInput = doc.Descendants(AvaloniaNs + "TextBox")
            .Single(tb => (string?)tb.Attribute(XamlNs + "Name") == "NewChatInput");
        Assert.Equal("32", (string?)newChatInput.Attribute("MaxLength"));

        var messageInputFrame = doc.Descendants(AvaloniaNs + "Border")
            .Single(b => (string?)b.Attribute(XamlNs + "Name") == "MessageInputFrame");
        Assert.Equal("{Binding SelectedConversation, Converter={x:Static ObjectConverters.IsNotNull}}",
            (string?)messageInputFrame.Attribute("IsEnabled"));
    }

    [Fact]
    public void AppAxaml_DefinesRequiredThemeBrushesAndDarkVariant()
    {
        var doc = LoadXaml("App.axaml", inViewsFolder: false);
        var root = doc.Root!;

        Assert.Equal("Dark", (string?)root.Attribute("RequestedThemeVariant"));

        var brushKeys = root.Descendants(AvaloniaNs + "SolidColorBrush")
            .Select(b => (string?)b.Attribute(XamlNs + "Key"))
            .Where(k => k is not null)
            .ToHashSet();

        Assert.Contains("CanvasBrush", brushKeys);
        Assert.Contains("SidebarBrush", brushKeys);
        Assert.Contains("SurfaceBrush", brushKeys);
        Assert.Contains("CardBrush", brushKeys);
        Assert.Contains("AccentBrush", brushKeys);
        Assert.Contains("DangerBrush", brushKeys);
    }

    private static XDocument LoadXaml(string fileName, bool inViewsFolder = true)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "uchat.slnx")))
            dir = dir.Parent;

        if (dir is null)
            throw new DirectoryNotFoundException("Could not locate repository root containing uchat.slnx.");

        var fullPath = inViewsFolder
            ? Path.Combine(dir.FullName, "uchat", "UChat.App", "Views", fileName)
            : Path.Combine(dir.FullName, "uchat", "UChat.App", fileName);

        Assert.True(File.Exists(fullPath), $"Expected XAML file not found: {fullPath}");
        return XDocument.Load(fullPath);
    }
}
