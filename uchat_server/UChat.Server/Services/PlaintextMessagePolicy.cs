using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

namespace UChat.Server.Services;

public static class PlaintextMessagePolicy
{
    public const string Error =
        "E2EE_REQUIRED: Plaintext message operations are disabled.";

    public static bool IsAllowed(
        IConfiguration configuration,
        IWebHostEnvironment environment)
    {
        return environment.IsEnvironment("Testing") &&
            configuration.GetValue<bool>(
                "E2ee:AllowLegacyPlaintextTests");
    }
}
