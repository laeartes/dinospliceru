using System.Globalization;

using DinoSplicer.Api.Data;
using DinoSplicer.Api.Middleware;

using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

using Testcontainers.PostgreSql;

namespace DinoSplicer.Api.Tests;

public class VideoApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    public const long TestMaxFileSizeBytes = 1024 * 1024;
    public static readonly Guid DefaultTestSessionId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:18-alpine")
        .WithDatabase("dinosplicer_test")
        .WithUsername("postgres")
        .WithPassword("postgres")
        .Build();

    public string StorageDirectory { get; } = Path.Combine(Path.GetTempPath(), "dinosplicer-tests", Guid.NewGuid().ToString("N"));

    protected override void ConfigureClient(HttpClient client)
    {
        base.ConfigureClient(client);
        client.DefaultRequestHeaders.Add("Cookie", $"{SessionCookieMiddleware.CookieName}={DefaultTestSessionId:D}");
    }

    public HttpClient CreateAnonymousClient()
    {
        HttpClient client = CreateClient();
        client.DefaultRequestHeaders.Remove("Cookie");
        return client;
    }

    public HttpClient CreateSessionClient(Guid sessionId)
    {
        HttpClient client = CreateAnonymousClient();
        client.DefaultRequestHeaders.Add("Cookie", $"{SessionCookieMiddleware.CookieName}={sessionId:D}");
        return client;
    }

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

        using IServiceScope scope = Services.CreateScope();
        AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await db.Database.MigrateAsync();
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
