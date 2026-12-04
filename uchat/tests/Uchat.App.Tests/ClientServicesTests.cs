using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using UChat.App.Services;

namespace UChat.App.Tests;

[CollectionDefinition("StaticAppState", DisableParallelization = true)]
public sealed class StaticAppStateCollection;

[Collection("StaticAppState")]
public sealed class ClientServicesTests : IDisposable
{
    private readonly string _originalBaseUrl;
    private readonly string? _originalServerUrlEnv;
    private readonly string? _originalApiUrlEnv;

    public ClientServicesTests()
    {
        _originalBaseUrl = NetworkConfig.BaseUrl;
        _originalServerUrlEnv = Environment.GetEnvironmentVariable("UCHAT_SERVER_URL");
        _originalApiUrlEnv = Environment.GetEnvironmentVariable("UCHAT_API_URL");
        AuthSession.Clear();
    }

    public void Dispose()
    {
        AuthSession.Clear();
        NetworkConfig.BaseUrl = _originalBaseUrl;
        Environment.SetEnvironmentVariable("UCHAT_SERVER_URL", _originalServerUrlEnv);
        Environment.SetEnvironmentVariable("UCHAT_API_URL", _originalApiUrlEnv);
    }

    #region AuthSession

    [Fact]
    public void AuthSession_SetToken_ExtractsSubClaimFromBase64UrlPayload()
    {
        // The JSON length is chosen to test Base64Url without '=' characters at the end
        var jwt = CreateJwt("""{"sub":"user_12345","role":"user"}""");

        AuthSession.SetToken(jwt);

        Assert.True(AuthSession.IsAuthenticated);
        Assert.Equal(jwt, AuthSession.AccessToken);
        Assert.Equal("user_12345", AuthSession.AccountId);

        AuthSession.Clear();

        Assert.False(AuthSession.IsAuthenticated);
        Assert.Null(AuthSession.AccessToken);
        Assert.Null(AuthSession.AccountId);
    }

    [Fact]
    public void AuthSession_SetToken_FallsBackToNameIdentifierClaim()
    {
        var jwt = CreateJwt("""{"http://schemas.xmlsoap.org/ws/2005/05/identity/claims/nameidentifier":"acc_ws_99"}""");

        AuthSession.SetToken(jwt);

        Assert.True(AuthSession.IsAuthenticated);
        Assert.Equal("acc_ws_99", AuthSession.AccountId);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-a-jwt")]
    [InlineData("header.!!!invalid_base64!!!.sig")]
    [InlineData("header.e30.sig")] // "{}" without sub і nameidentifier
    public void AuthSession_SetToken_WithInvalidOrClaimlessToken_SetsNullAccountIdWithoutThrowing(string token)
    {
        AuthSession.SetToken(token);

        Assert.Equal(token, AuthSession.AccessToken);
        Assert.Null(AuthSession.AccountId);
    }

    #endregion

    #region NetworkConfig

    [Fact]
    public void NetworkConfig_BaseUrlAndUris_NormalizeTrailingSlashes()
    {
        NetworkConfig.BaseUrl = "http://127.0.0.1:5055";

        Assert.Equal("http://127.0.0.1:5055/", NetworkConfig.BaseUrl);
        Assert.Equal("http://127.0.0.1:5055/hubs/chat", NetworkConfig.HubUrl);
        Assert.Equal(
            "http://127.0.0.1:5055/api/conversations?limit=10",
            NetworkConfig.GetApiUri("/api/conversations?limit=10").ToString());
    }

    [Theory]
    [InlineData(new[] { "10.0.0.5", "8080" }, "http://10.0.0.5:8080/")]
    [InlineData(new[] { "https://chat.example.com", "9443" }, "https://chat.example.com:9443/")]
    [InlineData(new[] { "6001" }, "http://localhost:6001/")]
    [InlineData(new[] { "https://api.uchat.local" }, "https://api.uchat.local/")]
    [InlineData(new[] { "uchat-server" }, "http://uchat-server:5049/")]
    public void NetworkConfig_Initialize_ParsesCliArgumentsCorrectly(string[] args, string expectedBaseUrl)
    {
        Environment.SetEnvironmentVariable("UCHAT_SERVER_URL", null);
        Environment.SetEnvironmentVariable("UCHAT_API_URL", null);

        NetworkConfig.Initialize(args);

        Assert.Equal(expectedBaseUrl, NetworkConfig.BaseUrl);
    }

    [Fact]
    public void NetworkConfig_Initialize_AppliesEnvVariable_AndIgnoresInvalidTwoArgPort()
    {
        Environment.SetEnvironmentVariable("UCHAT_SERVER_URL", "http://env-host:7777");
        Environment.SetEnvironmentVariable("UCHAT_API_URL", null);

        // An invalid port in the 2nd argument should not overwrite the URL from the environment variable
        NetworkConfig.Initialize(["ignored-host", "99999"]);

        Assert.Equal("http://env-host:7777/", NetworkConfig.BaseUrl);
    }

    #endregion

    #region AuthApiClient

    [Fact]
    public async Task AuthApiClient_RegisterAndLogin_SendExpectedPayloadsAndHandleErrors()
    {
        var capturedRequests =
            new List<(string Method, string Path, string Body)>();

        const string refreshToken =
            "0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF";

        var sessionId = Guid.NewGuid();

        var jwt = CreateJwt("""{"sub":"acc_1"}""");

        using var server = new LoopbackHttpStub((req, body) =>
        {
            var path = req.Url!.AbsolutePath;

            capturedRequests.Add((req.HttpMethod, path, body));

            if (path == "/api/auth/register")
            {
                if (body.Contains("taken_user", StringComparison.Ordinal))
                    return (409, """{"error":"Username already exists"}""");

                return (201, """{"id":"acc_1"}""");
            }

            if (path == "/api/auth/login")
            {
                if (body.Contains("wrong_pass", StringComparison.Ordinal))
                    return (401, """{"error":"Invalid credentials"}""");

                if (body.Contains("empty_token", StringComparison.Ordinal))
                    return (200, """
                {
                    "accessToken": "",
                    "tokenType": "Bearer",
                    "expiresIn": 900
                }
                """);

                if (body.Contains("missing_session", StringComparison.Ordinal))
                    return (200, $$"""
                {
                    "accessToken": "{{jwt}}",
                    "tokenType": "Bearer",
                    "expiresIn": 900
                }
                """);

                if (body.Contains("two_factor_user", StringComparison.Ordinal))
                    return (401, """
                {
                    "error": "Two-factor authentication required.",
                    "code": "two_factor_required"
                }
                """);

                return (200, $$"""
            {
                "accessToken": "{{jwt}}",
                "tokenType": "Bearer",
                "expiresIn": 900,
                "refreshToken": "{{refreshToken}}",
                "sessionId": "{{sessionId:D}}",
                "refreshTokenExpiresAtUtc": "2099-01-01T00:00:00Z"
            }
            """);
            }

            return (500, "Plain text server failure");
        });

        NetworkConfig.BaseUrl = server.BaseUrl;

        var client = new AuthApiClient();

        // Successful registration
        await client.RegisterAsync(
            "alice", "Alice", "Password123!");

        Assert.Equal("POST", capturedRequests[^1].Method);
        Assert.Equal("/api/auth/register", capturedRequests[^1].Path);
        Assert.Contains("alice", capturedRequests[^1].Body);

        // Registration error
        var regEx = await Assert.ThrowsAsync<HttpRequestException>(() =>
            client.RegisterAsync(
                "taken_user", "Alice", "Password123!"));

        Assert.Equal("Username already exists", regEx.Message);

        // Successful login
        var token = await client.LoginAsync(
            "alice", "Password123!");

        Assert.Equal(jwt, token);
        Assert.Equal(jwt, AuthSession.AccessToken);
        Assert.Equal("acc_1", AuthSession.AccountId);
        Assert.Equal(refreshToken, AuthSession.RefreshToken);
        Assert.Equal(sessionId, AuthSession.SessionId);
        Assert.True(AuthSession.IsAuthenticated);

        Assert.True(
            AuthSession.AccessTokenExpiresAtUtc > DateTime.UtcNow);

        Assert.Equal(
            new DateTime(2099, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            AuthSession.RefreshTokenExpiresAtUtc);

        Assert.Equal("POST", capturedRequests[^1].Method);
        Assert.Equal("/api/auth/login", capturedRequests[^1].Path);

        using (var payload = JsonDocument.Parse(
            capturedRequests[^1].Body))
        {
            Assert.Equal(
                "alice",
                payload.RootElement.GetProperty("username").GetString());

            Assert.Equal(
                Environment.MachineName,
                payload.RootElement.GetProperty("deviceName").GetString());
        }

        // Invalid credentials
        var loginEx = await Assert.ThrowsAsync<HttpRequestException>(() =>
            client.LoginAsync("alice", "wrong_pass"));

        Assert.Equal("Invalid credentials", loginEx.Message);

        // Empty access token
        var emptyTokenEx =
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                client.LoginAsync("empty_token", "Password123!"));

        Assert.Equal(
            "Server did not return a valid session.",
            emptyTokenEx.Message);

        // Missing refresh token and session ID
        var missingSessionEx =
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                client.LoginAsync("missing_session", "Password123!"));

        Assert.Equal(
            "Server did not return a valid session.",
            missingSessionEx.Message);

        // Two-factor authentication required
        await Assert.ThrowsAsync<TwoFactorRequiredException>(() =>
            client.LoginAsync("two_factor_user", "Password123!"));

        // Failed login must not replace the existing session
        Assert.Equal(jwt, AuthSession.AccessToken);
        Assert.Equal(refreshToken, AuthSession.RefreshToken);
        Assert.Equal(sessionId, AuthSession.SessionId);

        // Logout clears all local session data
        AuthSession.Clear();

        Assert.False(AuthSession.IsAuthenticated);
        Assert.Null(AuthSession.AccessToken);
        Assert.Null(AuthSession.AccountId);
        Assert.Null(AuthSession.RefreshToken);
        Assert.Null(AuthSession.SessionId);
        Assert.Null(AuthSession.RefreshTokenExpiresAtUtc);
        Assert.Equal(default(DateTime), AuthSession.AccessTokenExpiresAtUtc);
    }

    #endregion

    #region ConversationsApiClient

    [Fact]
    public async Task ConversationsApiClient_SupportsListDirectGroupAndStructuredErrors()
    {
        AuthSession.SetToken("test_bearer_token");
        var directId = Guid.NewGuid();
        var groupId = Guid.NewGuid();
        var authHeaders = new List<string?>();

        using var server = new LoopbackHttpStub((req, body) =>
        {
            authHeaders.Add(req.Headers["Authorization"]);
            var path = req.Url!.AbsolutePath;

            if (req.HttpMethod == "GET" && path == "/api/conversations")
            {
                return (200, $$"""
                [
                  {"conversationId":"{{directId}}","type":"Direct","displayName":"Bob","targetUsername":"bob"},
                  {"conversationId":"{{groupId}}","type":"Group","displayName":"Core Team","myRole":"Owner"}
                ]
                """);
            }

            if (req.HttpMethod == "POST" && path == "/api/conversations/direct")
            {
                return (201, $$"""{"conversationId":"{{directId}}","type":"Direct","displayName":"Bob","targetUsername":"bob"}""");
            }

            if (req.HttpMethod == "POST" && path == "/api/conversations/group")
            {
                if (body.Contains("ghost_user", StringComparison.Ordinal))
                    return (400, """{"error":"Users not found:","usernames":["ghost_user","missing_two"]}""");

                return (201, $$"""{"conversationId":"{{groupId}}","type":"Group","displayName":"Core Team","myRole":"Owner"}""");
            }

            return (502, "Gateway Error");
        });

        NetworkConfig.BaseUrl = server.BaseUrl;
        var client = new ConversationsApiClient();

        var list = await client.GetConversationsAsync();
        Assert.Equal(2, list.Count);
        Assert.True(list[1].IsOwner);

        var direct = await client.CreateDirectAsync("bob");
        Assert.Equal(directId, direct.ConversationId);

        var group = await client.CreateGroupAsync("Core Team", ["bob", "charlie"]);
        Assert.Equal(groupId, group.ConversationId);
        Assert.Equal("Group - Owner", group.Subtitle);

        // Error creating group, with a list of missing users
        var missingUsersEx = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            client.CreateGroupAsync("Bad Group", ["ghost_user", "missing_two"]));
        Assert.Equal("Users not found: ghost_user, missing_two", missingUsersEx.Message);

        // All requests contained a Bearer token
        Assert.All(authHeaders, h => Assert.Equal("Bearer test_bearer_token", h));
    }

    #endregion

    #region MessagesApiClient

    [Fact]
    public async Task MessagesApiClient_HandlesPaginationQueryPatchEditAndDelete()
    {
        AuthSession.SetToken("msg_token");
        var convId = Guid.NewGuid();
        var msgId = Guid.NewGuid();
        var before = new DateTime(2026, 12, 2, 15, 30, 0, DateTimeKind.Utc);
        var seenRequests = new List<(string Method, string PathAndQuery, string Body)>();

        using var server = new LoopbackHttpStub((req, body) =>
        {
            seenRequests.Add((req.HttpMethod, req.Url!.PathAndQuery, body));

            if (req.HttpMethod == "GET")
            {
                return (200, $$"""
                [
                  {
                    "messageId":"{{msgId}}",
                    "conversationId":"{{convId}}",
                    "senderAccountId":"acc_1",
                    "content":"Loaded message",
                    "createdAtUtc":"2026-12-02T15:00:00Z"
                  }
                ]
                """);
            }

            if (req.HttpMethod == "PATCH" || req.HttpMethod == "DELETE")
            {
                return (204, string.Empty);
            }

            return (404, """{"error":"Not found"}""");
        });

        NetworkConfig.BaseUrl = server.BaseUrl;
        var client = new MessagesApiClient();

        // Retrieving messages with a 'before' pagination parameter
        var messages = await client.GetMessagesAsync(convId, limit: 25, beforeUtc: before);
        var single = Assert.Single(messages);
        Assert.Equal("Loaded message", single.Content);

        var expectedBefore = Uri.EscapeDataString(before.ToString("O", CultureInfo.InvariantCulture));
        Assert.Equal($"/api/conversations/{convId:D}/messages?limit=25&before={expectedBefore}", seenRequests[0].PathAndQuery);

        // Editing a message (PATCH)
        await client.EditMessageAsync(convId, msgId, "Edited text");
        Assert.Equal("PATCH", seenRequests[1].Method);
        Assert.Equal($"/api/conversations/{convId:D}/messages/{msgId:D}", seenRequests[1].PathAndQuery);
        Assert.Contains("Edited text", seenRequests[1].Body);

        // Deleting a message (DELETE)
        await client.DeleteMessageAsync(convId, msgId);
        Assert.Equal("DELETE", seenRequests[2].Method);
        Assert.Equal($"/api/conversations/{convId:D}/messages/{msgId:D}", seenRequests[2].PathAndQuery);
    }

    #endregion

    #region ChatSignalRClient

    [Fact]
    public async Task ChatSignalRClient_WhenDisconnected_GuardsHubCallsAndDisposesSafely()
    {
        NetworkConfig.BaseUrl = "http://127.0.0.1:1/"; // Unavailable port
        var signalR = new ChatSignalRClient();

        Assert.False(signalR.IsConnected);

        await Assert.ThrowsAnyAsync<Exception>(() => signalR.ConnectAsync());
        Assert.False(signalR.IsConnected);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            signalR.JoinConversationAsync(Guid.NewGuid()));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            signalR.LeaveConversationAsync(Guid.NewGuid()));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            signalR.SendMessageAsync(Guid.NewGuid(), "Test"));

        await signalR.DisposeAsync();
        await signalR.DisposeAsync();
    }

    #endregion

    private static string CreateJwt(string payloadJson)
    {
        var header = Base64UrlEncode("""{"alg":"none","typ":"JWT"}""");
        var payload = Base64UrlEncode(payloadJson);
        return $"{header}.{payload}.";
    }

    private static string Base64UrlEncode(string text)
    {
        return Convert.ToBase64String(Encoding.UTF8.GetBytes(text))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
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
                // Ignore the completion of the listening stream upon stopping
            }
            _cts.Dispose();
        }
    }
}
