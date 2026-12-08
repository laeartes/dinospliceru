using System.Net;
using System.Net.Http.Json;

using DinoSplicer.Api.Data;
using DinoSplicer.Api.Middleware;
using DinoSplicer.Api.Models;

using FluentAssertions;

using Microsoft.Extensions.DependencyInjection;

namespace DinoSplicer.Api.Tests.Controllers;

public class SessionIsolationTests(VideoApiFactory factory) : IClassFixture<VideoApiFactory>
{
    [Fact]
    public async Task FirstRequestWithoutCookie_IssuesHttpOnlySessionCookieWith48HourMaxAge()
    {
        using HttpClient client = factory.CreateAnonymousClient();

        HttpResponseMessage response = await client.GetAsync("/api/videos");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.TryGetValues("Set-Cookie", out IEnumerable<string>? cookies).Should().BeTrue();
        string sessionCookie = cookies!.Single(c => c.StartsWith($"{SessionCookieMiddleware.CookieName}=", StringComparison.Ordinal));
        sessionCookie.ToLowerInvariant().Should().Contain("httponly");
        sessionCookie.ToLowerInvariant().Should().Contain("samesite=lax");
        sessionCookie.ToLowerInvariant().Should().Contain("max-age=172800");
    }

    [Fact]
    public async Task SubsequentRequestWithValidCookie_PreservesSessionIdAndRefreshes48HourMaxAge()
    {
        Guid existingSessionId = Guid.NewGuid();
        using HttpClient client = factory.CreateSessionClient(existingSessionId);

        HttpResponseMessage response = await client.GetAsync("/api/videos");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.TryGetValues("Set-Cookie", out IEnumerable<string>? cookies).Should().BeTrue();
        string sessionCookie = cookies!.Single(c => c.StartsWith($"{SessionCookieMiddleware.CookieName}=", StringComparison.Ordinal));
        sessionCookie.Should().StartWith($"{SessionCookieMiddleware.CookieName}={existingSessionId:D};");
        sessionCookie.ToLowerInvariant().Should().Contain("httponly");
        sessionCookie.ToLowerInvariant().Should().Contain("samesite=lax");
        sessionCookie.ToLowerInvariant().Should().Contain("max-age=172800");
    }

    [Fact]
    public async Task ListVideos_ReturnsOnlyCallersNonExpiredVideosNewestFirst()
    {
        Guid sessionA = Guid.NewGuid();
        Guid sessionB = Guid.NewGuid();
        DateTime now = DateTime.UtcNow;

        Guid olderVideoId = await SeedVideoAsync(sessionA, "older.mp4", now.AddMinutes(-10), now.AddHours(47));
        Guid newerVideoId = await SeedVideoAsync(sessionA, "newer.mp4", now.AddMinutes(-1), now.AddHours(48));
        await SeedVideoAsync(sessionA, "expired.mp4", now.AddHours(-50), now.AddMinutes(-5));
        await SeedVideoAsync(sessionB, "other_user.mp4", now, now.AddHours(48));

        using HttpClient clientA = factory.CreateSessionClient(sessionA);
        HttpResponseMessage response = await clientA.GetAsync("/api/videos");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        List<VideoResponse>? videos = await response.Content.ReadFromJsonAsync<List<VideoResponse>>();
        videos.Should().NotBeNull();
        videos!.Select(v => v.Id).Should().Equal(newerVideoId, olderVideoId);
    }

    [Fact]
    public async Task CrossSessionAccess_Returns404ForVideoCutCompressSpliceAndJobs()
    {
        Guid sessionA = Guid.NewGuid();
        Guid sessionB = Guid.NewGuid();
        DateTime now = DateTime.UtcNow;

        Guid videoId = await SeedVideoAsync(sessionA, "private.mp4", now, now.AddHours(48));
        (Guid cutJobId, Guid compressionJobId, Guid spliceJobId, Guid spliceOutputId) = await SeedJobsAsync(videoId);

        using HttpClient clientB = factory.CreateSessionClient(sessionB);

        (await clientB.GetAsync($"/api/videos/{videoId}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await clientB.GetAsync($"/api/videos/{videoId}/stream")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await clientB.DeleteAsync($"/api/videos/{videoId}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await clientB.PostAsJsonAsync($"/api/videos/{videoId}/cut", new { startSeconds = 0, endSeconds = 5, mode = "FastCopy" }))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await clientB.PostAsJsonAsync($"/api/videos/{videoId}/compress", new { format = "Mp4", videoCodec = "H264", crf = 23, preset = "Medium" }))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await clientB.PostAsJsonAsync($"/api/videos/{videoId}/splice", new { mode = "ByLength", value = 5 }))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);

        (await clientB.GetAsync($"/api/cut-jobs/{cutJobId}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await clientB.GetAsync($"/api/cut-jobs/{cutJobId}/download")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await clientB.DeleteAsync($"/api/cut-jobs/{cutJobId}")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        (await clientB.GetAsync($"/api/compression-jobs/{compressionJobId}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await clientB.GetAsync($"/api/compression-jobs/{compressionJobId}/download")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await clientB.DeleteAsync($"/api/compression-jobs/{compressionJobId}")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        (await clientB.GetAsync($"/api/splice-jobs/{spliceJobId}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await clientB.DeleteAsync($"/api/splice-jobs/{spliceJobId}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await clientB.GetAsync($"/api/splice-outputs/{spliceOutputId}/download")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task StreamVideo_ReturnsVideoBytesForOwningSessionAndSupportsRanges()
    {
        Guid sessionA = Guid.NewGuid();
        DateTime now = DateTime.UtcNow;
        Guid videoId = await SeedVideoAsync(sessionA, "streamable.mp4", now, now.AddHours(48));

        Directory.CreateDirectory(factory.StorageDirectory);
        byte[] expectedBytes = [0x00, 0x01, 0x02, 0x03, 0x04, 0x05];
        await File.WriteAllBytesAsync(Path.Combine(factory.StorageDirectory, $"{videoId}.mp4"), expectedBytes);

        using HttpClient clientA = factory.CreateSessionClient(sessionA);
        HttpResponseMessage response = await clientA.GetAsync($"/api/videos/{videoId}/stream");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType?.MediaType.Should().Be("video/mp4");
        response.Headers.AcceptRanges.Should().Contain("bytes");
        (await response.Content.ReadAsByteArrayAsync()).Should().Equal(expectedBytes);
    }

    private async Task<Guid> SeedVideoAsync(Guid sessionId, string fileName, DateTime createdAt, DateTime expiresAt)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        Video video = new()
        {
            SessionId = sessionId,
            OriginalFileName = fileName,
            ContentType = "video/mp4",
            SizeBytes = 2048,
            DurationSeconds = 30,
            Resolution = new Resolution(1280, 720),
            Codec = "h264",
            Status = VideoStatus.Ready,
            CreatedAt = createdAt,
            ExpiresAt = expiresAt,
        };
        video.FileName = $"{video.Id}.mp4";

        db.Videos.Add(video);
        await db.SaveChangesAsync();
        return video.Id;
    }

    private async Task<(Guid CutJobId, Guid CompressionJobId, Guid SpliceJobId, Guid SpliceOutputId)> SeedJobsAsync(Guid videoId)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        CutJob cutJob = new()
        {
            SourceVideoId = videoId,
            StartSeconds = 0,
            EndSeconds = 5,
            Mode = CutMode.FastCopy,
            Status = CutJobStatus.Ready,
        };
        CompressionJob compressionJob = new()
        {
            SourceVideoId = videoId,
            Format = OutputContainerFormat.Mp4,
            VideoCodec = VideoCodecOption.H264,
            Crf = 23,
            Preset = EncodingPresetOption.Medium,
            Status = CompressionJobStatus.Ready,
        };
        SpliceJob spliceJob = new()
        {
            SourceVideoId = videoId,
            Mode = SpliceMode.ByLength,
            SegmentValue = 5,
            Status = SpliceJobStatus.Ready,
        };
        SpliceOutput spliceOutput = new()
        {
            SpliceJobId = spliceJob.Id,
            FileName = "part01.mp4",
            StoragePath = $"splices/{spliceJob.Id}/segment_000.mp4",
            SegmentIndex = 1,
            DurationSeconds = 5,
            SizeBytes = 512,
        };

        db.CutJobs.Add(cutJob);
        db.CompressionJobs.Add(compressionJob);
        db.SpliceJobs.Add(spliceJob);
        db.SpliceOutputs.Add(spliceOutput);
        await db.SaveChangesAsync();

        return (cutJob.Id, compressionJob.Id, spliceJob.Id, spliceOutput.Id);
    }
}
