using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Xml.Linq;
using Avalonia.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using UChat.App.Controls;
using UChat.App.Models;
using UChat.App.Services;
using UChat.App.ViewModels;

namespace UChat.App.Tests;

[Collection("StaticAppState")]
public sealed class AuthWindowsAndMascotTests : IDisposable
{
    private static readonly XNamespace AvaloniaNs = "https://github.com/avaloniaui";
    private static readonly XNamespace XamlNs = "http://schemas.microsoft.com/winfx/2006/xaml";

    private readonly string _originalBaseUrl;

    public AuthWindowsAndMascotTests()
    {
        _originalBaseUrl = NetworkConfig.BaseUrl;
        AuthSession.Clear();
        AvaloniaTestApp.Initialize();
    }

    public void Dispose()
    {
        AuthSession.Clear();
        NetworkConfig.BaseUrl = _originalBaseUrl;
    }

    private sealed class TestableViewModel : ViewModelBase
    {
        private string _title = string.Empty;

        public string Title
        {
            get => _title;
            set => SetProperty(ref _title, value);
        }
    }

    #region ViewModelBase & Placeholder ViewModels

    [Fact]
    public void ViewModelBase_InheritsObservableObject_AndRaisesPropertyChanged()
    {
        Assert.True(typeof(ObservableObject).IsAssignableFrom(typeof(ViewModelBase)));
        Assert.True(typeof(ViewModelBase).IsAbstract);

        var vm = new TestableViewModel();
        var raised = new List<string?>();
        vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        vm.Title = "Updated";
        vm.Title = "Updated"; // Reassigning the same value should not trigger an event

        Assert.Equal("Title", Assert.Single(raised));
    }

    #endregion

    #region LoginWindow & RegistrationWindow XAML Audits

    [Fact]
    public void LoginWindowXaml_HasMaskedPasswordRequiredInputsAndHiddenErrorByDefault()
    {
        var doc = LoadXaml("Views", "LoginWindow.axaml");
        var root = doc.Root!;

        Assert.Equal("UChat.App.Views.LoginWindow", (string?)root.Attribute(XamlNs + "Class"));
        Assert.Equal("Log in - UChat", (string?)root.Attribute("Title"));

        var textBoxes = doc.Descendants(AvaloniaNs + "TextBox").ToList();
        var usernameBox = textBoxes.Single(tb => (string?)tb.Attribute(XamlNs + "Name") == "UsernameBox");
        var passwordBox = textBoxes.Single(tb => (string?)tb.Attribute(XamlNs + "Name") == "PasswordBox");

        Assert.Equal("Username", (string?)usernameBox.Attribute("PlaceholderText"));
        Assert.Equal("Password", (string?)passwordBox.Attribute("PlaceholderText"));
        Assert.Equal("*", (string?)passwordBox.Attribute("PasswordChar"));

        var errorText = doc.Descendants(AvaloniaNs + "TextBlock")
            .Single(tb => (string?)tb.Attribute(XamlNs + "Name") == "ErrorText");
        Assert.Equal("False", (string?)errorText.Attribute("IsVisible"));

        var buttons = doc.Descendants(AvaloniaNs + "Button").ToList();
        var loginBtn = buttons.Single(b => (string?)b.Attribute(XamlNs + "Name") == "LoginButton");
        Assert.Equal("OnLoginClick", (string?)loginBtn.Attribute("Click"));
        Assert.Contains(buttons, b => (string?)b.Attribute("Click") == "OnRegisterClick");
    }

    [Fact]
    public void RegistrationWindowXaml_HasAllThreeInputsMaskedPasswordAndHiddenError()
    {
        var doc = LoadXaml("Views", "RegistrationWindow.axaml");
        var root = doc.Root!;

        Assert.Equal("UChat.App.Views.RegistrationWindow", (string?)root.Attribute(XamlNs + "Class"));
        Assert.Equal("Sign up - UChat", (string?)root.Attribute("Title"));

        var textBoxes = doc.Descendants(AvaloniaNs + "TextBox").ToList();
        var usernameBox = textBoxes.Single(tb => (string?)tb.Attribute(XamlNs + "Name") == "UsernameBox");
        var displayNameBox = textBoxes.Single(tb => (string?)tb.Attribute(XamlNs + "Name") == "DisplayNameBox");
        var passwordBox = textBoxes.Single(tb => (string?)tb.Attribute(XamlNs + "Name") == "PasswordBox");

        Assert.Equal("Username", (string?)usernameBox.Attribute("PlaceholderText"));
        Assert.Equal("Display name", (string?)displayNameBox.Attribute("PlaceholderText"));
        Assert.Equal("Password", (string?)passwordBox.Attribute("PlaceholderText"));
        Assert.Equal("*", (string?)passwordBox.Attribute("PasswordChar"));

        var errorText = doc.Descendants(AvaloniaNs + "TextBlock")
            .Single(tb => (string?)tb.Attribute(XamlNs + "Name") == "ErrorText");
        Assert.Equal("False", (string?)errorText.Attribute("IsVisible"));

        var buttons = doc.Descendants(AvaloniaNs + "Button").ToList();
        var signUpBtn = buttons.Single(b => (string?)b.Attribute(XamlNs + "Name") == "SignUpButton");
        Assert.Equal("OnSignUpClick", (string?)signUpBtn.Attribute("Click"));
        Assert.Contains(buttons, b => (string?)b.Attribute("Click") == "OnLoginClick");
    }

    #endregion

    #region MascotControl Properties, XAML & Embedded Assets

    [Fact]
    public void MascotControl_RegistersAvaloniaPropertiesWithExpectedDefaults()
    {
        Assert.Equal(typeof(MascotControl), MascotControl.MascotColorProperty.OwnerType);
        Assert.Equal(typeof(MascotControl), MascotControl.MascotHatProperty.OwnerType);
        Assert.Equal(typeof(MascotControl), MascotControl.TargetTitleProperty.OwnerType);

        Assert.Equal("Blue", MascotControl.MascotColorProperty.GetDefaultValue(typeof(MascotControl)));
        Assert.Equal("None", MascotControl.MascotHatProperty.GetDefaultValue(typeof(MascotControl)));
        Assert.Null(MascotControl.TargetTitleProperty.GetDefaultValue(typeof(MascotControl)));
    }

    [Fact]
    public void MascotControlXaml_DefinesAllVisualLayersAndHatsHiddenInitially()
    {
        var doc = LoadXaml("Controls", "MascotControl.axaml");
        var root = doc.Root!;

        Assert.Equal("UChat.App.Controls.MascotControl", (string?)root.Attribute(XamlNs + "Class"));
        Assert.Equal("100", (string?)root.Attribute("Width"));
        Assert.Equal("100", (string?)root.Attribute("Height"));
        Assert.Equal("False", (string?)root.Attribute("ClipToBounds"));

        var container = doc.Descendants(AvaloniaNs + "Grid")
            .Single(g => (string?)g.Attribute(XamlNs + "Name") == "MascotContainer");
        Assert.Equal("OnMascotPointerPressed", (string?)container.Attribute("PointerPressed"));

        var images = doc.Descendants(AvaloniaNs + "Image")
            .ToDictionary(img => (string)img.Attribute(XamlNs + "Name")!);

        Assert.Contains("WitchHat", images.Keys);
        Assert.Contains("LuffyHat", images.Keys);
        Assert.Contains("MascotBody", images.Keys);
        Assert.Contains("LeftPupil", images.Keys);
        Assert.Contains("RightPupil", images.Keys);
        Assert.Contains("LeftLeg", images.Keys);
        Assert.Contains("RightLeg", images.Keys);

        Assert.Equal("False", (string?)images["WitchHat"].Attribute("IsVisible"));
        Assert.Equal("False", (string?)images["LuffyHat"].Attribute("IsVisible"));
    }

    [Theory]
    [InlineData("mascot_pink.png")]
    [InlineData("mascot_purple.png")]
    [InlineData("mascot_green.png")]
    [InlineData("mascot_lightblue.png")]
    [InlineData("leg_pink.png")]
    [InlineData("leg_purple.png")]
    [InlineData("leg_green.png")]
    [InlineData("leg_lightblue.png")]
    [InlineData("witch_hat.png")]
    [InlineData("luffy_hat.png")]
    [InlineData("eye-pupil-left.png")]
    [InlineData("eye-pupil-right.png")]
    public void MascotAssets_ExistAsValidPngFilesAndArePackedInAssembly(string assetFileName)
    {
        var repoRoot = FindRepoRoot();
        var assetPath = Path.Combine(repoRoot, "uchat", "UChat.App", "Assets", assetFileName);

        Assert.True(File.Exists(assetPath), $"Missing mascot asset: {assetPath}");

        var bytes = File.ReadAllBytes(assetPath);
        Assert.True(bytes.Length > 8, $"Asset file is empty or truncated: {assetFileName}");

        // Check for the standard 8-byte PNG signature
        byte[] pngHeader = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        Assert.Equal(pngHeader, bytes.Take(8).ToArray());

        // Verification that Avalonia has packed resources into the UChat.App assembly
        var resourceNames = typeof(MascotControl).Assembly.GetManifestResourceNames();
        Assert.Contains("!AvaloniaResources", resourceNames);
    }

    #endregion

    #region MainViewModel Conversation Search, Group API Errors & Ownership Guards

    [Fact]
    public async Task MainViewModel_SearchText_FiltersByDisplayNameAndTargetUsernameCaseInsensitively()
    {
        AuthSession.SetToken("test_bearer_token");
        var conv1 = Guid.NewGuid();
        var conv2 = Guid.NewGuid();
        var conv3 = Guid.NewGuid();

        using var server = new LoopbackHttpStub((req, _) =>
        {
            if (req.HttpMethod == "GET" && req.Url!.AbsolutePath == "/api/conversations")
            {
                return (200, $$"""
                [
                  {"conversationId":"{{conv1}}","type":"Direct","displayName":"Alice Wonderland","targetUsername":"alice_w"},
                  {"conversationId":"{{conv2}}","type":"Direct","displayName":"Bob Builder","targetUsername":"bob_the_dev"},
                  {"conversationId":"{{conv3}}","type":"Group","displayName":"Backend Architecture","myRole":"Owner"}
                ]
                """);
            }

            return (404, "{}");
        });

        NetworkConfig.BaseUrl = server.BaseUrl;
        await using var vm = new MainViewModel();

        await vm.RefreshConversationsCommand.ExecuteAsync(null);

        Assert.Equal(3, vm.Conversations.Count);
        Assert.Equal(3, vm.FilteredConversations.Count);
        Assert.Equal(conv1, vm.SelectedConversation?.ConversationId);

        // Search by a part of TargetUsername, ignoring case
        vm.SearchText = "  THE_DEV ";
        var matchByUsername = Assert.Single(vm.FilteredConversations);
        Assert.Equal(conv2, matchByUsername.ConversationId);
        Assert.Equal(conv2, vm.SelectedConversation?.ConversationId);

        // Search by group DisplayName
        vm.SearchText = "architecture";
        var matchByTitle = Assert.Single(vm.FilteredConversations);
        Assert.Equal(conv3, matchByTitle.ConversationId);

        // A query with no matches clears the filtered list and resets the selection
        vm.SearchText = "non_existent_chat_xyz";
        Assert.Empty(vm.FilteredConversations);
        Assert.Null(vm.SelectedConversation);

        // Clearing the search returns all chats
        vm.SearchText = "";
        Assert.Equal(3, vm.FilteredConversations.Count);
        Assert.NotNull(vm.SelectedConversation);
    }

    [Fact]
    public async Task MainViewModel_CreateGroupCommand_WhenApiFails_ExposesErrorAndResetsIsCreatingGroup()
    {
        AuthSession.SetToken("test_bearer_token");
        using var server = new LoopbackHttpStub((_, _) =>
            (400, """{"error":"Users not found:","usernames":["unknown_buddy"]}"""));

        NetworkConfig.BaseUrl = server.BaseUrl;
        await using var vm = new MainViewModel();

        vm.OpenGroupDialogCommand.Execute(null);
        vm.GroupTitle = "Project Alpha";
        vm.GroupMembers.Add("unknown_buddy");

        await vm.CreateGroupCommand.ExecuteAsync(null);

        Assert.False(vm.IsCreatingGroup);
        Assert.True(vm.CanEditGroup);
        Assert.True(vm.IsGroupDialogOpen);
        Assert.Equal("Users not found: unknown_buddy", vm.GroupError);
    }

    [Fact]
    public async Task MainViewModel_StartEditAndDelete_RejectForeignAndCrossConversationMessages()
    {
        AuthSession.SetToken(CreateUnsignedJwt("""{"sub":"current_user"}"""));

        var activeConvId = Guid.NewGuid();
        var otherConvId = Guid.NewGuid();

        await using var vm = new MainViewModel();
        vm.SelectedConversation = new ChatConversation
        {
            ConversationId = activeConvId,
            Type = "Group",
            DisplayName = "Team"
        };

        var foreignMessage = new ChatMessage
        {
            MessageId = Guid.NewGuid(),
            ConversationId = activeConvId,
            SenderAccountId = "another_user",
            Content = "Not yours"
        };

        var wrongConversationOwnMessage = new ChatMessage
        {
            MessageId = Guid.NewGuid(),
            ConversationId = otherConvId,
            SenderAccountId = "current_user",
            Content = "From another chat"
        };

        var validOwnMessage = new ChatMessage
        {
            MessageId = Guid.NewGuid(),
            ConversationId = activeConvId,
            SenderAccountId = "current_user",
            Content = "My valid message"
        };

        // You cannot edit or delete someone else's message
        vm.StartEditCommand.Execute(foreignMessage);
        Assert.False(vm.IsEditing);
        await vm.DeleteMessageCommand.ExecuteAsync(foreignMessage);

        // Messages from another chat cannot be edited
        vm.StartEditCommand.Execute(wrongConversationOwnMessage);
        Assert.False(vm.IsEditing);

        // One's own message in an active chat switches the UI to edit mode
        vm.StartEditCommand.Execute(validOwnMessage);
        Assert.True(vm.IsEditing);
        Assert.Equal("Save", vm.SendButtonText);
        Assert.Equal("My valid message", vm.MessageText);
        Assert.Equal(validOwnMessage.MessageId, vm.EditingMessage?.MessageId);
    }

    #endregion

    private static XDocument LoadXaml(string folder, string fileName)
    {
        var fullPath = Path.Combine(FindRepoRoot(), "uchat", "UChat.App", folder, fileName);
        Assert.True(File.Exists(fullPath), $"Expected XAML file not found: {fullPath}");
        return XDocument.Load(fullPath);
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "uchat.slnx")))
            dir = dir.Parent;

        return dir?.FullName
            ?? throw new DirectoryNotFoundException("Could not locate repository root containing uchat.slnx.");
    }

    private static string CreateUnsignedJwt(string payloadJson)
    {
        var header = Convert.ToBase64String(Encoding.UTF8.GetBytes("""{"alg":"none","typ":"JWT"}"""))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var payload = Convert.ToBase64String(Encoding.UTF8.GetBytes(payloadJson))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
        return $"{header}.{payload}.";
    }

    private sealed class LoopbackHttpStub : IDisposable
    {
        private readonly HttpListener _listener;
        private readonly Func<HttpListenerRequest, string, (int StatusCode, string Body)> _handler;
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _loopTask;

        public string BaseUrl { get; }

        public LoopbackHttpStub(Func<HttpListenerRequest, string, (int StatusCode, string Body)> handler)
        {
            _handler = handler;

            using var socket = new TcpListener(IPAddress.Loopback, 0);
            socket.Start();
            var port = ((IPEndPoint)socket.LocalEndpoint).Port;
            socket.Stop();

            BaseUrl = $"http://127.0.0.1:{port}/";
            _listener = new HttpListener();
            _listener.Prefixes.Add(BaseUrl);
            _listener.Start();

            _loopTask = Task.Run(ListenAsync);
        }

        private async Task ListenAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                HttpListenerContext context;
                try
                {
                    context = await _listener.GetContextAsync();
                }
                catch
                {
                    break;
                }

                string body;
                using (var reader = new StreamReader(context.Request.InputStream, context.Request.ContentEncoding))
                {
                    body = await reader.ReadToEndAsync();
                }

                var (statusCode, responseBody) = _handler(context.Request, body);
                var bytes = Encoding.UTF8.GetBytes(responseBody);

                context.Response.StatusCode = statusCode;
                context.Response.ContentType = "application/json; charset=utf-8";
                context.Response.ContentLength64 = bytes.Length;
                await context.Response.OutputStream.WriteAsync(bytes);
                context.Response.Close();
            }
        }

        public void Dispose()
        {
            _cts.Cancel();
            _listener.Close();
            try
            {
                _loopTask.Wait(TimeSpan.FromSeconds(2));
            }
            catch
            {
                // Ignore the termination of the listener's background loop
            }
            _cts.Dispose();
        }
    }
}
