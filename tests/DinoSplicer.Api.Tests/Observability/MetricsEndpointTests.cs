using System.Net;

using DinoSplicer.Api.Observability;

using FluentAssertions;

using Microsoft.Extensions.DependencyInjection;

namespace DinoSplicer.Api.Tests.Observability;

public class MetricsEndpointTests(VideoApiFactory factory) : IClassFixture<VideoApiFactory>
{
    [Fact]
    public async Task GetMetrics_ReturnsPrometheusPayloadWithHttpRuntimeAndCustomMetrics()
    {
        using HttpClient client = factory.CreateAnonymousClient();

        // Trigger an HTTP request so ASP.NET Core request metrics are populated
        HttpResponseMessage configResponse = await client.GetAsync("/api/config");
        configResponse.StatusCode.Should().Be(HttpStatusCode.OK);

        // Emit custom metrics so all DinoSplicer series appear in the Prometheus scrape output
        DinoSplicerMetrics metrics = factory.Services.GetRequiredService<DinoSplicerMetrics>();
        metrics.RecordJobStarted(DinoSplicerMetrics.CutJobType);
        metrics.RecordJobCompleted(DinoSplicerMetrics.CutJobType, 0.42);
        metrics.RecordJobStarted(DinoSplicerMetrics.CompressionJobType);
        metrics.RecordJobFailed(DinoSplicerMetrics.CompressionJobType, 1.15);
        metrics.RecordUploadSize(1_048_576);
        metrics.RecordCleanupDeletion(DinoSplicerMetrics.UserDeleteReason);

        HttpResponseMessage response = await client.GetAsync("/metrics");
        string body = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType?.MediaType.Should().Be("text/plain");
        body.Should().Contain("# TYPE ");
        body.Should().Contain("http_server_request_duration_seconds");
        body.Should().Contain("dotnet_");
        body.Should().Contain("dinosplicer_jobs_started_total");
        body.Should().Contain("dinosplicer_jobs_completed_total");
        body.Should().Contain("dinosplicer_jobs_failed_total");
        body.Should().Contain("dinosplicer_jobs_duration_seconds");
        body.Should().Contain("dinosplicer_upload_size_bytes");
        body.Should().Contain("dinosplicer_cleanup_deletions_total");
    }
}
