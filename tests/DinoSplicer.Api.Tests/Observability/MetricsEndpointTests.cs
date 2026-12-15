using System.Net;

using FluentAssertions;

namespace DinoSplicer.Api.Tests.Observability;

public class MetricsEndpointTests(VideoApiFactory factory) : IClassFixture<VideoApiFactory>
{
    [Fact]
    public async Task GetMetrics_ReturnsPrometheusPayloadWithHttpAndRuntimeMetrics()
    {
        using HttpClient client = factory.CreateAnonymousClient();

        // Trigger at least one HTTP request so ASP.NET Core request metrics are populated
        HttpResponseMessage configResponse = await client.GetAsync("/api/config");
        configResponse.StatusCode.Should().Be(HttpStatusCode.OK);

        HttpResponseMessage response = await client.GetAsync("/metrics");
        string body = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType?.MediaType.Should().Be("text/plain");
        body.Should().Contain("# TYPE ");
        body.Should().Contain("http_server_request_duration_seconds");
        body.Should().Contain("dotnet_");
    }
}
