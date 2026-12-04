using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using UChat.Server.Services;
using Xunit;

namespace UChat.Integration.Tests;

public sealed class PlaintextMessagePolicyTests
{
    [Theory]
    [InlineData("Production", false, false)]
    [InlineData("Production", true, false)]
    [InlineData("Development", false, false)]
    [InlineData("Development", true, false)]
    [InlineData("Testing", false, false)]
    [InlineData("Testing", true, true)]
    public void PlaintextPolicy_IsFailClosed(
        string environment,
        bool legacyEnabled,
        bool expected)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["E2ee:AllowLegacyPlaintextTests"] =
                        legacyEnabled.ToString()
                })
            .Build();

        var host = new TestEnvironment
        {
            EnvironmentName = environment
        };

        Assert.Equal(
            expected,
            PlaintextMessagePolicy.IsAllowed(
                configuration, host));
    }

    private sealed class TestEnvironment : IWebHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Production";

        public string ApplicationName { get; set; } = "UChat";

        public string WebRootPath { get; set; } = "";

        public string ContentRootPath { get; set; } = "";

        public IFileProvider WebRootFileProvider { get; set; } =
            new NullFileProvider();

        public IFileProvider ContentRootFileProvider { get; set; } =
            new NullFileProvider();
    }
}
