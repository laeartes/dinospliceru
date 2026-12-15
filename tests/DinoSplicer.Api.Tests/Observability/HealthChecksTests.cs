using System.Net;

using FluentAssertions;

using Microsoft.AspNetCore.Mvc.Testing;

namespace DinoSplicer.Api.Tests.Observability;

public class HealthChecksTests(VideoApiFactory factory) : IClassFixture<VideoApiFactory>
{
    [Fact]
    public async Task GetHealth_WhenApiAndDatabaseAreReachable_Returns200Healthy()
    {
        using HttpClient client = factory.CreateAnonymousClient();

        HttpResponseMessage response = await client.GetAsync("/health");
        string body = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        body.Should().Be("Healthy");
    }

    [Fact]
    public async Task GetHealth_WhenDatabaseIsUnreachable_Returns503Unhealthy()
    {
        using WebApplicationFactory<Program> brokenFactory = factory.WithConfiguration(new Dictionary<string, string?>
        {
            ["ConnectionStrings:DefaultConnection"] = "Host=127.0.0.1;Port=1;Database=dinosplicer;Username=postgres;Password=postgres;Timeout=1",
            ["Database:MigrateOnStartup"] = "false",
            ["Database:RecoverInterruptedJobsOnStartup"] = "false",
        });
        using HttpClient client = brokenFactory.CreateClient();

        HttpResponseMessage response = await client.GetAsync("/health");
        string body = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        body.Should().Be("Unhealthy");
    }
}
