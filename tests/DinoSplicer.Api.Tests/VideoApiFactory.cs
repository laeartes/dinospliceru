using System.Globalization;

using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;

using Testcontainers.PostgreSql;

namespace DinoSplicer.Api.Tests;

public class VideoApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    public const long TestMaxFileSizeBytes = 1024 * 1024;
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:18-alpine")
        .WithDatabase("dinosplicer_test")
        .WithUsername("postgres")
        .WithPassword("postgres")
        .Build();

    public string StorageDirectory { get; } = Path.Combine(Path.GetTempPath(), "dinosplicer-tests", Guid.NewGuid().ToString("N"));

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:DefaultConnection"] = _postgres.GetConnectionString(),
            ["VideoUpload:StoragePath"] = StorageDirectory,
            ["VideoUpload:MaxFileSizeBytes"] = TestMaxFileSizeBytes.ToString(CultureInfo.InvariantCulture),
        }));
    }

    // Config arrays merge by index: an override at index N replaces or appends that one item,
    // it does not clear the rest of the array from appsettings.json
    public WebApplicationFactory<Program> WithConfiguration(IDictionary<string, string?> overrides)
    {
        return WithWebHostBuilder(builder =>
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(overrides)));
    }

    public async Task InitializeAsync()
    {
        await _postgres.StartAsync();

        // Trigger host startup so Program.cs applies EF Core migrations before tests run
        _ = Services;
    }

    public new async Task DisposeAsync()
    {
        await base.DisposeAsync();
        await _postgres.DisposeAsync();

        if (Directory.Exists(StorageDirectory))
        {
            Directory.Delete(StorageDirectory, recursive: true);
        }
    }
}
