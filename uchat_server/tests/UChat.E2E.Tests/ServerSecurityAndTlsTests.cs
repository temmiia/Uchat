using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace UChat.E2E.Tests;

public sealed class ServerSecurityAndTlsTests
{
    #region Startup Validation (Secrets, Issuer/Audience, CLI Port)

    [Theory]
    [InlineData("", "Issuer", "Audience")] // Порожній UCHAT_JWT_KEY у Production
    [InlineData("short_key_less_than_32_bytes", "Issuer", "Audience")] // Менше 32 байтів
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "Issuer", "Audience")] // Низька ентропія (< 5 унікальних символів)
    [InlineData("uchat_development_secret_key_at_least_32_bytes_long_12345", "Issuer", "Audience")] // Дефолтний dev-ключ у Production
    [InlineData("valid_super_secret_production_key_with_high_entropy_98765!", "   ", "Audience")] // Порожній Issuer
    [InlineData("valid_super_secret_production_key_with_high_entropy_98765!", "Issuer", "   ")] // Порожній Audience
    public async Task ProductionStartup_InvalidJwtConfiguration_ExitsWithNonZeroAndDoesNotLeakSecret(
        string? jwtKey,
        string? issuer,
        string? audience)
    {
        var port = GetAvailablePort();
        var env = new Dictionary<string, string?>
        {
            ["ASPNETCORE_ENVIRONMENT"] = "Production",
            ["DOTNET_ENVIRONMENT"] = "Production",
            ["UCHAT_JWT_KEY"] = jwtKey,
            ["UCHAT_JWT_SECRET"] = null,
            ["Jwt__Key"] = null,
            ["UCHAT_JWT_ISSUER"] = issuer,
            ["UCHAT_JWT_AUDIENCE"] = audience
        };

        var (exitCode, logs) = await RunServerUntilExitAsync(
            args: [port.ToString()],
            environmentOverrides: env,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.NotEqual(0, exitCode);

        if (!string.IsNullOrWhiteSpace(jwtKey))
        {
            Assert.DoesNotContain(jwtKey, logs, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-10")]
    [InlineData("65536")]
    [InlineData("not_a_port")]
    public async Task ProductionStartup_InvalidCliPort_ExitsWithCode1(string invalidPortArg)
    {
        var env = new Dictionary<string, string?>
        {
            ["ASPNETCORE_ENVIRONMENT"] = "Production",
            ["DOTNET_ENVIRONMENT"] = "Production"
        };

        var (exitCode, logs) = await RunServerUntilExitAsync(
            args: [invalidPortArg],
            environmentOverrides: env,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(1, exitCode);
        Assert.Contains("Port must be an integer between 1 and 65535", logs, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CliHelpFlag_ExitsCleanlyWithCode0()
    {
        var (exitCode, logs) = await RunServerUntilExitAsync(
            args: ["--help"],
            environmentOverrides: new Dictionary<string, string?>(),
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(0, exitCode);
        Assert.Contains("Usage: uchat_server <port>", logs, StringComparison.Ordinal);
    }

    #endregion

    #region TLS / HTTPS Redirection, Security Headers & Query Token Isolation

    [Fact]
    public async Task EnableHttpsRedirection_RedirectsHttpRequestsToHttpsWith307()
    {
        await using var running = await StartMonitoredServerAsync(
            extraEnv: new Dictionary<string, string?>
            {
                ["EnableHttpsRedirection"] = "true",
                ["ASPNETCORE_HTTPS_PORT"] = "8443"
            },
            cancellationToken: TestContext.Current.CancellationToken);

        using var handler = new HttpClientHandler { AllowAutoRedirect = false };
        using var http = new HttpClient(handler)
        {
            BaseAddress = running.BaseAddress,
            Timeout = TimeSpan.FromSeconds(10)
        };

        using var response = await http.GetAsync("health", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.TemporaryRedirect, response.StatusCode);
        Assert.NotNull(response.Headers.Location);
        Assert.Equal("https", response.Headers.Location.Scheme);
        Assert.Equal(8443, response.Headers.Location.Port);
    }

    [Fact]
    public async Task SecurityHeaders_And_TamperedTokenErrorHeader_AreReturned()
    {
        await using var running = await StartMonitoredServerAsync(
            cancellationToken: TestContext.Current.CancellationToken);

        using var http = new HttpClient
        {
            BaseAddress = running.BaseAddress,
            Timeout = TimeSpan.FromSeconds(10)
        };

        // 1. Заголовки безпеки на публічному ендпоінті
        using (var healthResp = await http.GetAsync("health", TestContext.Current.CancellationToken))
        {
            Assert.Equal(HttpStatusCode.OK, healthResp.StatusCode);
            Assert.Equal("nosniff", healthResp.Headers.GetValues("X-Content-Type-Options").Single());
            Assert.Equal("DENY", healthResp.Headers.GetValues("X-Frame-Options").Single());
            Assert.Equal("no-referrer", healthResp.Headers.GetValues("Referrer-Policy").Single());
        }

        // 2. Підроблений JWT токен повертає 401 і заголовок Token-Validation-Error без витоку стектрейсу
        http.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", "eyJhbGciOiJIUzI1NiJ9.invalid_payload.invalid_sig");

        using (var authResp = await http.GetAsync("api/conversations", TestContext.Current.CancellationToken))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, authResp.StatusCode);
            Assert.True(authResp.Headers.TryGetValues("Token-Validation-Error", out var values));
            Assert.Contains("Authentication failed", values);
        }
    }

    [Fact]
    public async Task QueryStringAccessToken_IsRejectedOnRestEndpoints_And_NeverLeakedInServerLogs()
    {
        await using var running = await StartMonitoredServerAsync(
            cancellationToken: TestContext.Current.CancellationToken);

        const string secretPassword = "UltraSecretPassword_2026!#";
        using var http = new HttpClient
        {
            BaseAddress = running.BaseAddress,
            Timeout = TimeSpan.FromSeconds(10)
        };

        // Реєстрація та логін із секретним паролем
        using var regResp = await http.PostAsJsonAsync(
            "api/auth/register",
            new { Username = "sec_audit_user", DisplayName = "Security Audit", Password = secretPassword },
            TestContext.Current.CancellationToken);
        await TestChatClient.EnsureStatusAsync(regResp, HttpStatusCode.Created);

        using var loginResp = await http.PostAsJsonAsync(
            "api/auth/login",
            new { Username = "sec_audit_user", Password = secretPassword },
            TestContext.Current.CancellationToken);
        await TestChatClient.EnsureStatusAsync(loginResp, HttpStatusCode.OK);

        var loginPayload = await loginResp.Content.ReadFromJsonAsync<TestChatClient.LoginResult>(
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.NotNull(loginPayload);
        var jwtToken = loginPayload.AccessToken;

        // 1. Передача ?access_token=... у REST-запиті має бути відхилена (401), бо дозволена лише для /hubs/chat
        using var restWithQueryToken = await http.GetAsync(
            $"api/conversations?access_token={Uri.EscapeDataString(jwtToken)}",
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, restWithQueryToken.StatusCode);

        // 2. Підключення через SignalR передає токен у query string — перевіряємо, що логи не містять ні токена, ні пароля, ні JWT-ключа
        await using var client = new TestChatClient(running.BaseAddress, "sec_audit_user", "Security Audit");
        typeof(TestChatClient).GetProperty(nameof(TestChatClient.AccessToken))!.SetValue(client, jwtToken);
        await client.ConnectAsync();
        await client.DisconnectAsync();

        await Task.Delay(250, TestContext.Current.CancellationToken);
        var combinedLogs = running.GetCapturedLogs();

        Assert.DoesNotContain(secretPassword, combinedLogs, StringComparison.Ordinal);
        Assert.DoesNotContain(jwtToken, combinedLogs, StringComparison.Ordinal);
        Assert.DoesNotContain(running.JwtKey, combinedLogs, StringComparison.Ordinal);
        Assert.DoesNotContain("access_token=", combinedLogs, StringComparison.OrdinalIgnoreCase);
    }

    #endregion

    #region Process Helpers

    private static async Task<(int ExitCode, string Logs)> RunServerUntilExitAsync(
        string[] args,
        IDictionary<string, string?> environmentOverrides,
        CancellationToken cancellationToken)
    {
        var serverDll = GetServerDllPath();
        var startInfo = new ProcessStartInfo
        {
            FileName = "dotnet",
            WorkingDirectory = Path.GetDirectoryName(serverDll)!,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        startInfo.ArgumentList.Add(serverDll);
        foreach (var arg in args)
        {
            startInfo.ArgumentList.Add(arg);
        }

        foreach (var (key, value) in environmentOverrides)
        {
            if (value is null)
                startInfo.Environment.Remove(key);
            else
                startInfo.Environment[key] = value;
        }

        var lines = new ConcurrentQueue<string>();
        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Failed to start UChat.Server process.");

        process.OutputDataReceived += (_, e) => { if (e.Data is not null) lines.Enqueue(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data is not null) lines.Enqueue(e.Data); };
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        try
        {
            await process.WaitForExitAsync(cancellationToken).WaitAsync(TimeSpan.FromSeconds(15), cancellationToken);
            return (process.ExitCode, string.Join(Environment.NewLine, lines));
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
    }

    private static async Task<MonitoredServerHandle> StartMonitoredServerAsync(
        IDictionary<string, string?>? extraEnv = null,
        CancellationToken cancellationToken = default)
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "UChat.SecE2E", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);

        var port = GetAvailablePort();
        var jwtKey = Convert.ToHexString(RandomNumberGenerator.GetBytes(64));
        var dbPath = Path.Combine(tempDir, "sec-test.db");
        var serverDll = GetServerDllPath();

        var startInfo = new ProcessStartInfo
        {
            FileName = "dotnet",
            WorkingDirectory = Path.GetDirectoryName(serverDll)!,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        startInfo.ArgumentList.Add(serverDll);
        startInfo.ArgumentList.Add(port.ToString());

        startInfo.Environment["ASPNETCORE_ENVIRONMENT"] = "Production";
        startInfo.Environment["DOTNET_ENVIRONMENT"] = "Production";
        startInfo.Environment["UCHAT_JWT_KEY"] = jwtKey;
        startInfo.Environment["UCHAT_JWT_ISSUER"] = "UChat.Sec.Server";
        startInfo.Environment["UCHAT_JWT_AUDIENCE"] = "UChat.Sec.Client";
        startInfo.Environment["ConnectionStrings__UChat"] = $"Data Source={dbPath};Pooling=False";
        startInfo.Environment["EnableHttpsRedirection"] = "false";

        if (extraEnv is not null)
        {
            foreach (var (k, v) in extraEnv)
            {
                if (v is null) startInfo.Environment.Remove(k);
                else startInfo.Environment[k] = v;
            }
        }

        var logs = new ConcurrentQueue<string>();
        var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Could not start UChat.Server.");

        process.OutputDataReceived += (_, e) => { if (e.Data is not null) logs.Enqueue(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data is not null) logs.Enqueue(e.Data); };
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        var baseAddress = new Uri($"http://127.0.0.1:{port}/");
        using var handler = new HttpClientHandler { AllowAutoRedirect = false };
        using var http = new HttpClient(handler) { BaseAddress = baseAddress, Timeout = TimeSpan.FromSeconds(2) };

        var deadline = DateTime.UtcNow.AddSeconds(25);
        while (DateTime.UtcNow < deadline)
        {
            if (process.HasExited)
                throw new InvalidOperationException($"Server exited early with code {process.ExitCode}. Logs: {string.Join('\n', logs)}");

            try
            {
                using var resp = await http.GetAsync("health", cancellationToken);
                if ((int)resp.StatusCode is >= 200 and < 400)
                {
                    return new MonitoredServerHandle(process, baseAddress, jwtKey, tempDir, logs);
                }
            }
            catch
            {
                // Server is still warming up.
            }

            await Task.Delay(150, cancellationToken);
        }

        process.Kill(entireProcessTree: true);
        throw new TimeoutException("Monitored server did not become healthy.");
    }

    private sealed class MonitoredServerHandle(
        Process process,
        Uri baseAddress,
        string jwtKey,
        string tempDir,
        ConcurrentQueue<string> logs) : IAsyncDisposable
    {
        public Uri BaseAddress { get; } = baseAddress;
        public string JwtKey { get; } = jwtKey;
        public string GetCapturedLogs() => string.Join(Environment.NewLine, logs);

        public async ValueTask DisposeAsync()
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                    await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
                }
            }
            finally
            {
                process.Dispose();
                if (Directory.Exists(tempDir))
                    Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    private static int GetAvailablePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try { return ((IPEndPoint)listener.LocalEndpoint).Port; }
        finally { listener.Stop(); }
    }

    private static string GetServerDllPath()
    {
#if DEBUG
        const string configuration = "Debug";
#else
        const string configuration = "Release";
#endif
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "uchat.slnx")))
            dir = dir.Parent;

        if (dir is null)
            throw new DirectoryNotFoundException("Could not locate uchat.slnx.");

        return Path.Combine(dir.FullName, "uchat_server", "UChat.Server", "bin", configuration, "net10.0", "UChat.Server.dll");
    }

    #endregion

    [Fact]
    public async Task ProductionStartup_WhitespacePaddedJwtKeyBelow32TrimmedChars_ExitsWithNonZero()
    {
        var port = GetAvailablePort();
        // Total length is 36 characters, but after .Trim() only 28 characters remain
        var paddedShortKey = "    key_with_only_28_characters!    ";

        var env = new Dictionary<string, string?>
        {
            ["ASPNETCORE_ENVIRONMENT"] = "Production",
            ["DOTNET_ENVIRONMENT"] = "Production",
            ["UCHAT_JWT_KEY"] = paddedShortKey,
            ["UCHAT_JWT_ISSUER"] = "Issuer",
            ["UCHAT_JWT_AUDIENCE"] = "Audience"
        };

        var (exitCode, logs) = await RunServerUntilExitAsync(
            args: [port.ToString()],
            environmentOverrides: env,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.NotEqual(0, exitCode);
        Assert.DoesNotContain(paddedShortKey.Trim(), logs, StringComparison.Ordinal);
    }

    [Fact]
    public async Task
    JwtValidation_EnforcesLifetimeClockSkewIssuerAndAudience()
    {
        var ct = TestContext.Current.CancellationToken;

        await using var running =
            await StartMonitoredServerAsync(
                cancellationToken: ct);

        using var http = new HttpClient
        {
            BaseAddress = running.BaseAddress,
            Timeout = TimeSpan.FromSeconds(10)
        };

        const string username = "jwt_tester";
        const string password = "SecurePassword123!";

        using var registerResponse =
            await http.PostAsJsonAsync(
                "api/auth/register",
                new
                {
                    Username = username,
                    DisplayName = "JWT Tester",
                    Password = password
                },
                ct);

        Assert.Equal(
            HttpStatusCode.Created,
            registerResponse.StatusCode);

        using var registered = JsonDocument.Parse(
            await registerResponse.Content
                .ReadAsStringAsync(ct));

        var accountId = registered.RootElement
            .GetProperty("accountId")
            .GetString()!;

        using var loginResponse =
            await http.PostAsJsonAsync(
                "api/auth/login",
                new
                {
                    Username = username,
                    Password = password,
                    DeviceName = "JWT Security Test"
                },
                ct);

        Assert.Equal(
            HttpStatusCode.OK,
            loginResponse.StatusCode);

        using var login = JsonDocument.Parse(
            await loginResponse.Content
                .ReadAsStringAsync(ct));

        var sessionId = login.RootElement
            .GetProperty("sessionId")
            .GetGuid();

        Assert.NotEqual(Guid.Empty, sessionId);

        async Task AssertTokenStatusAsync(
            string token,
            HttpStatusCode expectedStatus)
        {
            http.DefaultRequestHeaders.Authorization =
                new AuthenticationHeaderValue(
                    "Bearer",
                    token);

            using var response = await http.GetAsync(
                "api/conversations",
                ct);

            Assert.Equal(
                expectedStatus,
                response.StatusCode);
        }

        var now = DateTimeOffset.UtcNow;

        // Expired outside ClockSkew.
        await AssertTokenStatusAsync(
            CreateSignedJwt(
                running.JwtKey,
                issuer: "UChat.Sec.Server",
                audience: "UChat.Sec.Client",
                expiresAt: now.AddMinutes(-2),
                accountId: accountId,
                sessionId: sessionId),
            HttpStatusCode.Unauthorized);

        // Expired within the allowed ClockSkew.
        await AssertTokenStatusAsync(
            CreateSignedJwt(
                running.JwtKey,
                issuer: "UChat.Sec.Server",
                audience: "UChat.Sec.Client",
                expiresAt: now.AddSeconds(-10),
                accountId: accountId,
                sessionId: sessionId),
            HttpStatusCode.OK);

        // Valid token and active session.
        await AssertTokenStatusAsync(
            CreateSignedJwt(
                running.JwtKey,
                issuer: "UChat.Sec.Server",
                audience: "UChat.Sec.Client",
                expiresAt: now.AddMinutes(10),
                accountId: accountId,
                sessionId: sessionId),
            HttpStatusCode.OK);

        // Wrong issuer.
        await AssertTokenStatusAsync(
            CreateSignedJwt(
                running.JwtKey,
                issuer: "Evil.Issuer",
                audience: "UChat.Sec.Client",
                expiresAt: now.AddMinutes(10),
                accountId: accountId,
                sessionId: sessionId),
            HttpStatusCode.Unauthorized);

        // Wrong audience.
        await AssertTokenStatusAsync(
            CreateSignedJwt(
                running.JwtKey,
                issuer: "UChat.Sec.Server",
                audience: "Wrong.Audience",
                expiresAt: now.AddMinutes(10),
                accountId: accountId,
                sessionId: sessionId),
            HttpStatusCode.Unauthorized);

        // Correct signature, but nonexistent session.
        await AssertTokenStatusAsync(
            CreateSignedJwt(
                running.JwtKey,
                issuer: "UChat.Sec.Server",
                audience: "UChat.Sec.Client",
                expiresAt: now.AddMinutes(10),
                accountId: accountId,
                sessionId: Guid.NewGuid()),
            HttpStatusCode.Unauthorized);

        // Correct signature, but no session claim.
        await AssertTokenStatusAsync(
            CreateSignedJwt(
                running.JwtKey,
                issuer: "UChat.Sec.Server",
                audience: "UChat.Sec.Client",
                expiresAt: now.AddMinutes(10),
                accountId: accountId,
                sessionId: null),
            HttpStatusCode.Unauthorized);

        // Session belongs to another account.
        await AssertTokenStatusAsync(
            CreateSignedJwt(
                running.JwtKey,
                issuer: "UChat.Sec.Server",
                audience: "UChat.Sec.Client",
                expiresAt: now.AddMinutes(10),
                accountId: "another_account",
                sessionId: sessionId),
            HttpStatusCode.Unauthorized);
    }


    [Fact]
    public async Task LoginEndpoint_Exceeding5AttemptsPerMinute_Returns429TooManyRequests()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var running = await StartMonitoredServerAsync(cancellationToken: ct);

        using var http = new HttpClient
        {
            BaseAddress = running.BaseAddress,
            Timeout = TimeSpan.FromSeconds(10)
        };

        // The first 5 login attempts are processed (returning 401 for a non-existent user)
        for (int i = 1; i <= 5; i++)
        {
            using var attempt = await http.PostAsJsonAsync(
                "api/auth/login",
                new { Username = "brute_force_target", Password = $"WrongPass_{i}!" },
                ct);

            Assert.Equal(HttpStatusCode.Unauthorized, attempt.StatusCode);
        }

        // The 6th attempt from the same IP within a minute is blocked by the RateLimiter with a 429 status.
        using var blockedAttempt = await http.PostAsJsonAsync(
            "api/auth/login",
            new { Username = "brute_force_target", Password = "WrongPass_6!" },
            ct);

        Assert.Equal(HttpStatusCode.TooManyRequests, blockedAttempt.StatusCode);
    }

    private static string CreateSignedJwt(
    string secretKey,
    string issuer,
    string audience,
    DateTimeOffset expiresAt,
    string accountId,
    Guid? sessionId)
    {
        static string Base64UrlEncode(byte[] bytes) =>
            Convert.ToBase64String(bytes)
                .TrimEnd('=')
                .Replace('+', '-')
                .Replace('/', '_');

        var headerJson = JsonSerializer.Serialize(
            new
            {
                alg = "HS256",
                typ = "JWT"
            });

        var payload = new Dictionary<string, object>
        {
            ["sub"] = accountId,
            ["unique_name"] = "jwt_tester",
            ["jti"] = Guid.NewGuid().ToString(),
            ["iss"] = issuer,
            ["aud"] = audience,
            ["nbf"] = DateTimeOffset.UtcNow
                .AddMinutes(-10)
                .ToUnixTimeSeconds(),
            ["exp"] = expiresAt.ToUnixTimeSeconds()
        };

        if (sessionId.HasValue)
        {
            payload["sid"] =
                sessionId.Value.ToString("D");
        }

        var payloadJson =
            JsonSerializer.Serialize(payload);

        var headerPart = Base64UrlEncode(
            Encoding.UTF8.GetBytes(headerJson));

        var payloadPart = Base64UrlEncode(
            Encoding.UTF8.GetBytes(payloadJson));

        var signingInput =
            $"{headerPart}.{payloadPart}";

        var signatureBytes = HMACSHA256.HashData(
            Encoding.UTF8.GetBytes(secretKey),
            Encoding.ASCII.GetBytes(signingInput));

        return $"{signingInput}.{Base64UrlEncode(signatureBytes)}";
    }
}
