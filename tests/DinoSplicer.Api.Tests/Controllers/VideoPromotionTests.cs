using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using DinoSplicer.Api.Data;
using DinoSplicer.Api.Models;

using FluentAssertions;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace DinoSplicer.Api.Tests.Controllers;

public class VideoPromotionTests(VideoApiFactory factory) : IClassFixture<VideoApiFactory>
{
    private const string PromoteUrl = "/api/videos/from-job";

    [Fact]
    public async Task PromoteFromJob_ReadyCutJob_Returns201CopiesFileAndPopulatesMetadata()
    {
        HttpClient client = factory.CreateClient();
        Guid sourceVideoId = await SeedSourceVideoAsync(VideoApiFactory.DefaultTestSessionId);
        Guid jobId = await SeedCutJobAsync(sourceVideoId, CutJobStatus.Ready, createOutputFile: true, useRealSampleVideo: true);

        DateTime beforeRequest = DateTime.UtcNow;
        HttpResponseMessage response = await client.PostAsJsonAsync(PromoteUrl, new PromoteJobOutputRequest("cut", jobId));

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        VideoResponse? promoted = await response.Content.ReadFromJsonAsync<VideoResponse>();
        promoted.Should().NotBeNull();
        promoted!.Id.Should().NotBeEmpty();
        promoted.Id.Should().NotBe(sourceVideoId);
        promoted.FileName.Should().Be("clip_cut.mp4");
        promoted.ContentType.Should().Be("video/mp4");
        promoted.Status.Should().Be(nameof(VideoStatus.Ready));
        promoted.SizeBytes.Should().BeGreaterThan(0);
        promoted.DurationSeconds.Should().BeGreaterThan(0);
        promoted.Resolution.Should().NotBeNull();
        promoted.Codec.Should().NotBeNullOrWhiteSpace();
        promoted.ExpiresAt.Should().NotBeNull();
        promoted.ExpiresAt!.Value.Should().BeAfter(beforeRequest.AddHours(47));
        response.Headers.Location!.ToString().Should().EndWith($"/api/videos/{promoted.Id}");

        string copiedPath = Path.Combine(factory.StorageDirectory, $"{promoted.Id}.mp4");
        File.Exists(copiedPath).Should().BeTrue();

        List<VideoResponse>? sessionVideos = await client.GetFromJsonAsync<List<VideoResponse>>("/api/videos");
        sessionVideos.Should().Contain(v => v.Id == promoted.Id);
    }

    [Fact]
    public async Task PromoteFromJob_ReadyCompressionJob_Returns201CopiesFileAndPopulatesMetadata()
    {
        HttpClient client = factory.CreateClient();
        Guid sourceVideoId = await SeedSourceVideoAsync(VideoApiFactory.DefaultTestSessionId);
        Guid jobId = await SeedCompressionJobAsync(sourceVideoId, CompressionJobStatus.Ready, createOutputFile: true);

        HttpResponseMessage response = await client.PostAsJsonAsync(PromoteUrl, new PromoteJobOutputRequest("compression", jobId));

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        string json = await response.Content.ReadAsStringAsync();
        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement resolutionElement = doc.RootElement.GetProperty("resolution");
        resolutionElement.GetProperty("width").GetInt32().Should().Be(1280);
        resolutionElement.GetProperty("height").GetInt32().Should().Be(720);

        VideoResponse? promoted = JsonSerializer.Deserialize<VideoResponse>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        promoted.Should().NotBeNull();
        promoted!.FileName.Should().Be("clip_compressed.webm");
        promoted.ContentType.Should().Be("video/webm");
        promoted.Status.Should().Be(nameof(VideoStatus.Ready));
        promoted.SizeBytes.Should().Be(2048);
        promoted.DurationSeconds.Should().Be(9.5);
        promoted.Codec.Should().Be("vp9");

        string copiedPath = Path.Combine(factory.StorageDirectory, $"{promoted.Id}.webm");
        File.Exists(copiedPath).Should().BeTrue();
    }

    [Fact]
    public async Task PromoteFromJob_ReadySpliceOutput_Returns201CopiesFileAndPopulatesMetadata()
    {
        HttpClient client = factory.CreateClient();
        Guid sourceVideoId = await SeedSourceVideoAsync(VideoApiFactory.DefaultTestSessionId);
        Guid outputId = await SeedSpliceOutputAsync(sourceVideoId, SpliceJobStatus.Ready, createOutputFile: true);

        HttpResponseMessage response = await client.PostAsJsonAsync(PromoteUrl, new PromoteJobOutputRequest("splice", outputId));

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        string json = await response.Content.ReadAsStringAsync();
        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement resolutionElement = doc.RootElement.GetProperty("resolution");
        resolutionElement.GetProperty("width").GetInt32().Should().Be(1920);
        resolutionElement.GetProperty("height").GetInt32().Should().Be(1080);

        VideoResponse? promoted = JsonSerializer.Deserialize<VideoResponse>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        promoted.Should().NotBeNull();
        promoted!.FileName.Should().Be("segment_001.mp4");
        promoted.ContentType.Should().Be("video/mp4");
        promoted.Status.Should().Be(nameof(VideoStatus.Ready));
        promoted.SizeBytes.Should().Be(1536);
        promoted.DurationSeconds.Should().Be(5.0);
        promoted.Codec.Should().Be("h264");

        string copiedPath = Path.Combine(factory.StorageDirectory, $"{promoted.Id}.mp4");
        File.Exists(copiedPath).Should().BeTrue();
    }

    [Theory]
    [InlineData(CutJobStatus.Pending)]
    [InlineData(CutJobStatus.Processing)]
    [InlineData(CutJobStatus.Failed)]
    public async Task PromoteFromJob_IncompleteCutJob_Returns409(CutJobStatus status)
    {
        HttpClient client = factory.CreateClient();
        Guid sourceVideoId = await SeedSourceVideoAsync(VideoApiFactory.DefaultTestSessionId);
        Guid jobId = await SeedCutJobAsync(sourceVideoId, status, createOutputFile: false);

        HttpResponseMessage response = await client.PostAsJsonAsync(PromoteUrl, new PromoteJobOutputRequest("cut", jobId));

        await response.ShouldBeApiErrorAsync(HttpStatusCode.Conflict, ApiErrorCodes.CutJobNotReady);
    }

    [Theory]
    [InlineData(CompressionJobStatus.Pending)]
    [InlineData(CompressionJobStatus.Processing)]
    [InlineData(CompressionJobStatus.Failed)]
    public async Task PromoteFromJob_IncompleteCompressionJob_Returns409(CompressionJobStatus status)
    {
        HttpClient client = factory.CreateClient();
        Guid sourceVideoId = await SeedSourceVideoAsync(VideoApiFactory.DefaultTestSessionId);
        Guid jobId = await SeedCompressionJobAsync(sourceVideoId, status, createOutputFile: false);

        HttpResponseMessage response = await client.PostAsJsonAsync(PromoteUrl, new PromoteJobOutputRequest("compression", jobId));

        await response.ShouldBeApiErrorAsync(HttpStatusCode.Conflict, ApiErrorCodes.CompressionJobNotReady);
    }

    [Theory]
    [InlineData(SpliceJobStatus.Pending)]
    [InlineData(SpliceJobStatus.Processing)]
    [InlineData(SpliceJobStatus.Failed)]
    public async Task PromoteFromJob_IncompleteSpliceJob_Returns409(SpliceJobStatus status)
    {
        HttpClient client = factory.CreateClient();
        Guid sourceVideoId = await SeedSourceVideoAsync(VideoApiFactory.DefaultTestSessionId);
        Guid outputId = await SeedSpliceOutputAsync(sourceVideoId, status, createOutputFile: false);

        HttpResponseMessage response = await client.PostAsJsonAsync(PromoteUrl, new PromoteJobOutputRequest("splice", outputId));

        await response.ShouldBeApiErrorAsync(HttpStatusCode.Conflict, ApiErrorCodes.SpliceJobNotReady);
    }

    [Theory]
    [InlineData("cut", ApiErrorCodes.CutJobNotFound)]
    [InlineData("compression", ApiErrorCodes.CompressionJobNotFound)]
    [InlineData("splice", ApiErrorCodes.SpliceOutputNotFound)]
    public async Task PromoteFromJob_MissingJobOrOutput_Returns404(string jobType, string expectedCode)
    {
        HttpClient client = factory.CreateClient();

        HttpResponseMessage response = await client.PostAsJsonAsync(PromoteUrl, new PromoteJobOutputRequest(jobType, Guid.NewGuid()));

        await response.ShouldBeApiErrorAsync(HttpStatusCode.NotFound, expectedCode);
    }

    [Fact]
    public async Task PromoteFromJob_AnotherSessionOutputs_Returns404()
    {
        Guid ownerSession = Guid.NewGuid();
        Guid otherSession = Guid.NewGuid();
        HttpClient otherClient = factory.CreateSessionClient(otherSession);

        Guid sourceVideoId = await SeedSourceVideoAsync(ownerSession);
        Guid cutJobId = await SeedCutJobAsync(sourceVideoId, CutJobStatus.Ready, createOutputFile: true);
        Guid compressionJobId = await SeedCompressionJobAsync(sourceVideoId, CompressionJobStatus.Ready, createOutputFile: true);
        Guid spliceOutputId = await SeedSpliceOutputAsync(sourceVideoId, SpliceJobStatus.Ready, createOutputFile: true);

        HttpResponseMessage cutRes = await otherClient.PostAsJsonAsync(PromoteUrl, new PromoteJobOutputRequest("cut", cutJobId));
        HttpResponseMessage compRes = await otherClient.PostAsJsonAsync(PromoteUrl, new PromoteJobOutputRequest("compression", compressionJobId));
        HttpResponseMessage spliceRes = await otherClient.PostAsJsonAsync(PromoteUrl, new PromoteJobOutputRequest("splice", spliceOutputId));

        await cutRes.ShouldBeApiErrorAsync(HttpStatusCode.NotFound, ApiErrorCodes.CutJobNotFound);
        await compRes.ShouldBeApiErrorAsync(HttpStatusCode.NotFound, ApiErrorCodes.CompressionJobNotFound);
        await spliceRes.ShouldBeApiErrorAsync(HttpStatusCode.NotFound, ApiErrorCodes.SpliceOutputNotFound);
    }

    [Fact]
    public async Task PromoteFromJob_OutputFileMissingOnDisk_Returns404()
    {
        HttpClient client = factory.CreateClient();
        Guid sourceVideoId = await SeedSourceVideoAsync(VideoApiFactory.DefaultTestSessionId);
        Guid jobId = await SeedCutJobAsync(sourceVideoId, CutJobStatus.Ready, createOutputFile: false);

        HttpResponseMessage response = await client.PostAsJsonAsync(PromoteUrl, new PromoteJobOutputRequest("cut", jobId));

        await response.ShouldBeApiErrorAsync(HttpStatusCode.NotFound, ApiErrorCodes.CutOutputFileMissing);
    }

    [Fact]
    public async Task PromoteFromJob_ExpiredSourceVideo_Returns404()
    {
        HttpClient client = factory.CreateClient();
        Guid sourceVideoId = await SeedSourceVideoAsync(
            VideoApiFactory.DefaultTestSessionId,
            expiresAt: DateTime.UtcNow.AddMinutes(-5)
        );
        Guid jobId = await SeedCutJobAsync(sourceVideoId, CutJobStatus.Ready, createOutputFile: true);

        HttpResponseMessage response = await client.PostAsJsonAsync(PromoteUrl, new PromoteJobOutputRequest("cut", jobId));

        await response.ShouldBeApiErrorAsync(HttpStatusCode.NotFound, ApiErrorCodes.CutJobNotFound);
    }

    [Fact]
    public async Task PromoteFromJob_InvalidJobType_Returns400()
    {
        HttpClient client = factory.CreateClient();

        HttpResponseMessage response = await client.PostAsJsonAsync(PromoteUrl, new PromoteJobOutputRequest("invalid", Guid.NewGuid()));

        await response.ShouldBeApiErrorAsync(HttpStatusCode.BadRequest, ApiErrorCodes.InvalidJobType);
    }

    [Fact]
    public async Task PromoteFromJob_EmptyId_Returns400()
    {
        HttpClient client = factory.CreateClient();

        HttpResponseMessage response = await client.PostAsJsonAsync(PromoteUrl, new PromoteJobOutputRequest("cut", Guid.Empty));

        await response.ShouldBeApiErrorAsync(HttpStatusCode.BadRequest, ApiErrorCodes.ValidationFailed);
    }

    private async Task<Guid> SeedSourceVideoAsync(Guid sessionId, DateTime? expiresAt = null)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        Video video = new()
        {
            SessionId = sessionId,
            OriginalFileName = "clip.mp4",
            ContentType = "video/mp4",
            SizeBytes = 4096,
            DurationSeconds = 20.0,
            Resolution = new Resolution(1920, 1080),
            Codec = "h264",
            Status = VideoStatus.Ready,
            ExpiresAt = expiresAt ?? DateTime.UtcNow.Add(Video.RetentionPeriod),
        };
        video.FileName = $"{video.Id}.mp4";

        db.Videos.Add(video);
        await db.SaveChangesAsync();
        return video.Id;
    }

    private async Task<Guid> SeedCutJobAsync(
        Guid sourceVideoId,
        CutJobStatus status,
        bool createOutputFile,
        bool useRealSampleVideo = false
    )
    {
        using IServiceScope scope = factory.Services.CreateScope();
        AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        Guid jobId = Guid.NewGuid();
        string relativePath = Path.Combine(CutJob.OutputDirectoryName, jobId.ToString(), "clip_cut.mp4");
        CutJob job = new()
        {
            Id = jobId,
            SourceVideoId = sourceVideoId,
            StartSeconds = 1.0,
            EndSeconds = 6.0,
            Mode = CutMode.FastCopy,
            Status = status,
            OutputFileName = "clip_cut.mp4",
            OutputStoragePath = relativePath,
            OutputDurationSeconds = 5.0,
            OutputSizeBytes = 1024,
        };

        db.CutJobs.Add(job);
        await db.SaveChangesAsync();

        if (createOutputFile)
        {
            string fullPath = Path.Combine(factory.StorageDirectory, relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
            if (useRealSampleVideo)
            {
                string samplePath = await SampleVideo.GetPathAsync();
                File.Copy(samplePath, fullPath, overwrite: true);
            }
            else
            {
                await File.WriteAllBytesAsync(fullPath, new byte[1024]);
            }
        }

        return jobId;
    }

    private async Task<Guid> SeedCompressionJobAsync(
        Guid sourceVideoId,
        CompressionJobStatus status,
        bool createOutputFile
    )
    {
        using IServiceScope scope = factory.Services.CreateScope();
        AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        Guid jobId = Guid.NewGuid();
        string relativePath = Path.Combine(CompressionJob.OutputDirectoryName, jobId.ToString(), "clip_compressed.webm");
        CompressionJob job = new()
        {
            Id = jobId,
            SourceVideoId = sourceVideoId,
            Format = OutputContainerFormat.Webm,
            VideoCodec = VideoCodecOption.Vp9,
            Crf = 30,
            TargetWidth = 1280,
            TargetHeight = 720,
            Preset = EncodingPresetOption.Medium,
            Status = status,
            OutputFileName = "clip_compressed.webm",
            OutputStoragePath = relativePath,
            OutputDurationSeconds = 9.5,
            OutputSizeBytes = 2048,
        };

        db.CompressionJobs.Add(job);
        await db.SaveChangesAsync();

        if (createOutputFile)
        {
            string fullPath = Path.Combine(factory.StorageDirectory, relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
            await File.WriteAllBytesAsync(fullPath, new byte[2048]);
        }

        return jobId;
    }

    private async Task<Guid> SeedSpliceOutputAsync(
        Guid sourceVideoId,
        SpliceJobStatus status,
        bool createOutputFile
    )
    {
        using IServiceScope scope = factory.Services.CreateScope();
        AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        Guid jobId = Guid.NewGuid();
        Guid outputId = Guid.NewGuid();
        string relativePath = Path.Combine("splices", jobId.ToString(), "segment_001.mp4");

        SpliceJob job = new()
        {
            Id = jobId,
            SourceVideoId = sourceVideoId,
            Mode = SpliceMode.ByLength,
            SegmentValue = 5,
            Status = status,
        };

        SpliceOutput output = new()
        {
            Id = outputId,
            SpliceJobId = jobId,
            FileName = "segment_001.mp4",
            StoragePath = relativePath,
            SegmentIndex = 1,
            DurationSeconds = 5.0,
            SizeBytes = 1536,
        };

        db.SpliceJobs.Add(job);
        db.SpliceOutputs.Add(output);
        await db.SaveChangesAsync();

        if (createOutputFile)
        {
            string fullPath = Path.Combine(factory.StorageDirectory, relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
            await File.WriteAllBytesAsync(fullPath, new byte[1536]);
        }

        return outputId;
    }
}
