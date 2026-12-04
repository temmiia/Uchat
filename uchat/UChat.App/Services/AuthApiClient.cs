using System;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;

namespace UChat.App.Services;

public sealed class AuthApiClient
{
    private static readonly JsonSerializerOptions JsonOptions =
        new(JsonSerializerDefaults.Web);

    public async Task RegisterAsync(
        string username,
        string displayName,
        string password)
    {
        using var response = await NetworkConfig.Http
            .PostAsJsonAsync(
                NetworkConfig.GetApiUri("api/auth/register"),
                new
                {
                    Username = username,
                    DisplayName = displayName,
                    Password = password
                });

        await EnsureSuccessAsync(response);
    }

    public async Task<string> LoginAsync(
        string username,
        string password,
        string? twoFactorCode = null)
    {
        using var response = await NetworkConfig.Http
            .PostAsJsonAsync(
                NetworkConfig.GetApiUri("api/auth/login"),
                new
                {
                    Username = username,
                    Password = password,
                    DeviceName = Environment.MachineName,
                    TwoFactorCode = twoFactorCode
                });

        await EnsureSuccessAsync(response);

        var result = await response.Content
            .ReadFromJsonAsync<LoginResponse>(JsonOptions);

        if (result is null ||
            string.IsNullOrWhiteSpace(result.AccessToken) ||
            string.IsNullOrWhiteSpace(result.RefreshToken) ||
            result.SessionId is null)
        {
            throw new InvalidOperationException(
                "Server did not return a valid session.");
        }

        AuthSession.SetSession(
            result.AccessToken,
            result.RefreshToken,
            result.SessionId.Value,
            result.ExpiresIn,
            result.RefreshTokenExpiresAtUtc);

        return result.AccessToken;
    }

    private static async Task EnsureSuccessAsync(
        HttpResponseMessage response)
    {
        if (response.IsSuccessStatusCode)
            return;

        string message =
            $"Request failed ({(int)response.StatusCode}).";

        try
        {
            var error = await response.Content
                .ReadFromJsonAsync<ApiError>(JsonOptions);

            if (error?.Code == "two_factor_required")
                throw new TwoFactorRequiredException();

            if (!string.IsNullOrWhiteSpace(error?.Error))
                message = error.Error;
        }
        catch (JsonException)
        {
        }

        throw new HttpRequestException(
            message, null, response.StatusCode);
    }

    private sealed record LoginResponse(
        string AccessToken,
        string TokenType,
        int ExpiresIn,
        string? RefreshToken,
        Guid? SessionId,
        DateTime? RefreshTokenExpiresAtUtc);

    private sealed record ApiError(
        string Error,
        string? Code = null);


    public async Task<RegistrationResult> RegisterWithRecoveryAsync(
string username,
string displayName,
string password)
    {
        using var response = await NetworkConfig.Http
            .PostAsJsonAsync(
                NetworkConfig.GetApiUri("api/auth/register"),
                new
                {
                    Username = username,
                    DisplayName = displayName,
                    Password = password
                });

        await EnsureSuccessAsync(response);

        var result = await response.Content
            .ReadFromJsonAsync<RegistrationResult>(
                JsonOptions);

        if (result is null ||
            string.IsNullOrWhiteSpace(result.AccountId) ||
            result.RecoveryCodes is not { Length: 24 })
        {
            throw new InvalidOperationException(
                "Account created, but the server did not return a valid Recovery Kit.");
        }

        return result;
    }
}

public sealed record RegistrationResult(
    string AccountId,
    string Username,
    string DisplayName,
    string[] RecoveryCodes);

public sealed class TwoFactorRequiredException
    : Exception
{
    public TwoFactorRequiredException()
        : base("Two-factor authentication required.")
    {
    }
}
