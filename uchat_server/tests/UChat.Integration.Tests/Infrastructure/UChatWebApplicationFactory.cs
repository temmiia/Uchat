using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using UChat.Infrastructure.Data;

namespace UChat.Integration.Tests.Infrastructure;

public class UChatWebApplicationFactory
    : WebApplicationFactory<Program>
{
    private readonly string _databaseDirectory;
    private readonly string _connectionString;
    private readonly string _environmentName;

    public UChatWebApplicationFactory(
        string environmentName = "Testing")
    {
        _environmentName = environmentName;

        _databaseDirectory = Path.Combine(
            Path.GetTempPath(),
            "UChat.Integration.Tests",
            Guid.NewGuid().ToString("N"));

        Directory.CreateDirectory(_databaseDirectory);

        var databasePath = Path.Combine(
            _databaseDirectory,
            "test.db");

        _connectionString =
            $"Data Source={databasePath};Pooling=False;Default Timeout=30";
    }

    protected override void ConfigureWebHost(
        IWebHostBuilder builder)
    {
        builder.UseEnvironment(_environmentName);

        builder.ConfigureAppConfiguration((_, config) =>
        {
            config.AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["Jwt:Issuer"] = "UChat.Server",
                    ["Jwt:Audience"] = "UChat.Client",
                    ["Jwt:Key"] =
                        "uchat_development_secret_key_at_least_32_bytes_long_12345",
                    ["ConnectionStrings:UChat"] =
                        _connectionString
                });
        });

        builder.ConfigureServices(services =>
        {
            services.RemoveAll<
                DbContextOptions<AppDbContext>>();

            services.RemoveAll<AppDbContext>();

            services.RemoveAll<
                Microsoft.EntityFrameworkCore.Infrastructure
                    .IDbContextOptionsConfiguration<AppDbContext>>();

            services.AddDbContext<AppDbContext>(options =>
            {
                options.UseSqlite(_connectionString);
            });
        });
    }

    public AppDbContext CreateDbContext()
    {
        _ = Services;

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(_connectionString)
            .Options;

        return new AppDbContext(options);
    }

    public async Task<HubConnection> CreateHubConnectionAsync(
        string? accessToken = null)
    {
        var hubUri = new Uri(
            Server.BaseAddress,
            "hubs/chat");

        var builder = new HubConnectionBuilder()
            .WithUrl(hubUri, options =>
            {
                options.Transports =
                    HttpTransportType.LongPolling;

                options.HttpMessageHandlerFactory =
                    _ => Server.CreateHandler();

                if (!string.IsNullOrEmpty(accessToken))
                {
                    options.AccessTokenProvider =
                        () => Task.FromResult<string?>(
                            accessToken);
                }
            });

        var connection = builder.Build();

        try
        {
            await connection.StartAsync(
                TestContext.Current.CancellationToken);

            return connection;
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);

        if (disposing)
            CleanupDatabase();
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        CleanupDatabase();
    }

    private void CleanupDatabase()
    {
        if (Directory.Exists(_databaseDirectory))
        {
            Directory.Delete(
                _databaseDirectory,
                recursive: true);
        }
    }
}
