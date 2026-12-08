using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

using DinoSplicer.Api.Data;
using DinoSplicer.Api.Models;
using DinoSplicer.Api.Services;

using FluentAssertions;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace DinoSplicer.Api.Tests.Controllers;

public class VideoControllerTests(VideoApiFactory factory) : IClassFixture<VideoApiFactory>
{
    private const string UploadUrl = "/api/videos";
    private const int SeededFileSizeBytes = 1024;

    [Fact]
    public async Task Upload_ValidFIle_Returns201WithVideoRecord()
    {
        HttpClient client = factory.CreateClient();

        HttpResponseMessage response = await client.PostAsync(UploadUrl, CreateUpload(("clip.mp4", "video/mp4", 1024)));

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        VideoUploadResponse? body = await response.Content.ReadFromJsonAsync<VideoUploadResponse>();
        body.Should().NotBeNull();
        body!.Id.Should().NotBeEmpty();
        body.FileName.Should().Be("clip.mp4");
        body.SizeBytes.Should().Be(1024);
        body.Status.Should().Be(nameof(VideoStatus.Uploaded));
        response.Headers.Location!.ToString().Should().EndWith(body.Id.ToString());
    }

    [Fact]
    public async Task Upload_FileOverMaxSize_Returns413()
    {
        HttpClient client = factory.CreateClient();
        int oversized = (int)VideoApiFactory.TestMaxFileSizeBytes + 1;

        HttpResponseMessage response = await client.PostAsync(UploadUrl, CreateUpload(("big.mp4", "video/mp4", oversized)));

        ApiError error = await response.ShouldBeApiErrorAsync(HttpStatusCode.RequestEntityTooLarge, ApiErrorCodes.FileTooLarge);
        error.Error.Should().Contain("maximum allowed size");
    }

    [Theory]
    [InlineData("notes.txt", "text/plain", ApiErrorCodes.UnsupportedFileExtension)]
    [InlineData("clip.avi", "video/x-msvideo", ApiErrorCodes.UnsupportedFileExtension)]
    [InlineData("clip.mp4", "text/plain", ApiErrorCodes.UnsupportedContentType)]
    public async Task Upload_InvalidExtensionOrContentType_Returns415(string fileName, string contentType, string expectedCode)
    {
        HttpClient client = factory.CreateClient();

        HttpResponseMessage response = await client.PostAsync(UploadUrl, CreateUpload((fileName, contentType, 1024)));

        await response.ShouldBeApiErrorAsync(HttpStatusCode.UnsupportedMediaType, expectedCode);
    }

    [Theory]
    [InlineData("video/x-matroska")]
    [InlineData("video/matroska")]
    public async Task Upload_MkvWithEitherMatroskaContentType_Returns201(string contentType)
    {
        HttpClient client = factory.CreateClient();

        HttpResponseMessage response = await client.PostAsync(UploadUrl, CreateUpload(("clip.mkv", contentType, 1024)));

        response.StatusCode.Should().Be(HttpStatusCode.Created);
    }

    [Fact]
    public async Task Upload_ValidAviFile_Returns201()
    {
        HttpClient client = factory.CreateClient();

        HttpResponseMessage response = await client.PostAsync(UploadUrl, CreateUpload(("clip.avi", "video/x-msvideo", 1024)));

        response.StatusCode.Should().Be(HttpStatusCode.Created);
    }

    [Fact]
    public async Task Upload_FormatAddedInConfig_Returns201()
    {
        await using WebApplicationFactory<Program> customFactory = factory.WithConfiguration(new Dictionary<string, string?>
        {
            ["VideoUpload:AllowedExtensions:5"] = ".flv",
            ["VideoUpload:AllowedContentTypes:6"] = "video/x-flv",
        });
        HttpClient client = customFactory.CreateClient();

        HttpResponseMessage response = await client.PostAsync(UploadUrl, CreateUpload(("clip.flv", "video/x-flv", 1024)));

        response.StatusCode.Should().Be(HttpStatusCode.Created);
    }

    [Fact]
    public async Task Upload_MaxSizeLoweredInConfig_Returns413()
    {
        await using WebApplicationFactory<Program> customFactory = factory.WithConfiguration(new Dictionary<string, string?>
        {
            ["VideoUpload:MaxFileSizeBytes"] = "512",
        });
        HttpClient client = customFactory.CreateClient();

        HttpResponseMessage response = await client.PostAsync(UploadUrl, CreateUpload(("clip.mp4", "video/mp4", 1024)));

        await response.ShouldBeApiErrorAsync(HttpStatusCode.RequestEntityTooLarge, ApiErrorCodes.FileTooLarge);
    }

    [Fact]
    public async Task Upload_MultipleFiles_Returns400()
    {
        HttpClient client = factory.CreateClient();

        HttpResponseMessage response = await client.PostAsync(
            UploadUrl,
            CreateUpload(("a.mp4", "video/mp4", 1024), ("b.mp4", "video/mp4", 1024)));

        ApiError error = await response.ShouldBeApiErrorAsync(HttpStatusCode.BadRequest, ApiErrorCodes.InvalidFileCount);
        error.Error.Should().Contain("Exactly one file");
    }

    [Fact]
    public async Task Upload_NoFile_Returns400()
    {
        HttpClient client = factory.CreateClient();

        HttpResponseMessage response = await client.PostAsync(UploadUrl, CreateUpload());

        await response.ShouldBeApiErrorAsync(HttpStatusCode.BadRequest, ApiErrorCodes.ValidationFailed);
    }

    [Fact]
    public async Task Upload_ValidFile_CreatesMatchingDbRowAndFileOnDisk()
    {
        HttpClient client = factory.CreateClient();

        HttpResponseMessage response = await client.PostAsync(UploadUrl, CreateUpload(("holiday.webm", "video/webm", 2048)));
        VideoUploadResponse body = (await response.Content.ReadFromJsonAsync<VideoUploadResponse>())!;

        using IServiceScope scope = factory.Services.CreateScope();
        AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Video? video = await db.Videos.SingleOrDefaultAsync(v => v.Id == body.Id);

        video.Should().NotBeNull();
        video!.OriginalFileName.Should().Be("holiday.webm");
        video.FileName.Should().Be($"{body.Id}.webm");
        video.ContentType.Should().Be("video/webm");
        video.SizeBytes.Should().Be(2048);
        video.Status.Should().BeOneOf(VideoStatus.Uploaded, VideoStatus.Processing, VideoStatus.Failed);

        string fullPath = Path.Combine(factory.StorageDirectory, video.FileName);
        File.Exists(fullPath).Should().BeTrue();
        new FileInfo(fullPath).Length.Should().Be(2048);
    }

    [Fact]
    public async Task GetById_ExistingId_Returns200WithVideo()
    {
        Video video = await SeedVideoAsync();
        HttpClient client = factory.CreateClient();

        HttpResponseMessage response = await client.GetAsync(VideoUrl(video.Id));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        VideoResponse? body = await response.Content.ReadFromJsonAsync<VideoResponse>();
        body.Should().NotBeNull();
        body!.Id.Should().Be(video.Id);
        body.FileName.Should().Be(video.OriginalFileName);
        body.ContentType.Should().Be(video.ContentType);
        body.SizeBytes.Should().Be(video.SizeBytes);
        body.DurationSeconds.Should().Be(video.DurationSeconds);
        body.Resolution.Should().BeNull();
        body.Codec.Should().BeNull();
        body.Status.Should().Be(nameof(VideoStatus.Uploaded));
        // Postgres stores microseconds, DateTime has 100ns ticks, so an exact match can fail
        body.CreatedAt.Should().BeCloseTo(video.CreatedAt, TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task GetById_MissingId_Returns404()
    {
        HttpClient client = factory.CreateClient();

        HttpResponseMessage response = await client.GetAsync(VideoUrl(Guid.NewGuid()));

        await response.ShouldBeApiErrorAsync(HttpStatusCode.NotFound, ApiErrorCodes.VideoNotFound);
    }

    [Fact]
    public async Task GetById_MalformedId_Returns404()
    {
        HttpClient client = factory.CreateClient();

        HttpResponseMessage response = await client.GetAsync("/api/videos/not-a-guid");

        await response.ShouldBeApiErrorAsync(HttpStatusCode.NotFound, ApiErrorCodes.NotFound);
    }

    [Fact]
    public async Task Stream_RangeRequest_Returns206WithRequestedBytes()
    {
        Video video = await SeedVideoAsync(VideoStatus.Ready);
        HttpClient client = factory.CreateClient();
        using HttpRequestMessage request = new(HttpMethod.Get, StreamUrl(video.Id));
        request.Headers.Range = new RangeHeaderValue(2, 5);

        HttpResponseMessage response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.PartialContent);
        response.Content.Headers.ContentType?.MediaType.Should().Be("video/mp4");
        response.Content.Headers.ContentRange.Should().BeEquivalentTo(new ContentRangeHeaderValue(2, 5, SeededFileSizeBytes));
        response.Content.Headers.ContentLength.Should().Be(4);
    }

    [Theory]
    [InlineData(VideoStatus.Uploaded)]
    [InlineData(VideoStatus.Processing)]
    [InlineData(VideoStatus.Failed)]
    public async Task Stream_VideoNotReady_Returns409(VideoStatus status)
    {
        Video video = await SeedVideoAsync(status);
        HttpClient client = factory.CreateClient();

        HttpResponseMessage response = await client.GetAsync(StreamUrl(video.Id));

        await response.ShouldBeApiErrorAsync(HttpStatusCode.Conflict, ApiErrorCodes.VideoNotReady);
    }

    [Fact]
    public async Task Stream_FileMissingFromDisk_Returns404()
    {
        Video video = await SeedVideoAsync(VideoStatus.Ready, createFile: false);
        HttpClient client = factory.CreateClient();

        HttpResponseMessage response = await client.GetAsync(StreamUrl(video.Id));

        await response.ShouldBeApiErrorAsync(HttpStatusCode.NotFound, ApiErrorCodes.VideoNotFound);
    }

    [Fact]
    public async Task Stream_ExpiredVideo_Returns404()
    {
        Video video = await SeedVideoAsync(VideoStatus.Ready, expiresAt: DateTime.UtcNow.AddMinutes(-1));
        HttpClient client = factory.CreateClient();

        HttpResponseMessage response = await client.GetAsync(StreamUrl(video.Id));

        await response.ShouldBeApiErrorAsync(HttpStatusCode.NotFound, ApiErrorCodes.VideoNotFound);
    }

    [Fact]
    public async Task Delete_ExistingId_Returns204AndRemovesRowAndFile()
    {
        Video video = await SeedVideoAsync();
        HttpClient client = factory.CreateClient();

        HttpResponseMessage response = await client.DeleteAsync(VideoUrl(video.Id));

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await VideoExistsInDbAsync(video.Id)).Should().BeFalse();
        File.Exists(GetFilePath(video)).Should().BeFalse();
    }

    [Fact]
    public async Task Delete_MissingId_Returns404()
    {
        HttpClient client = factory.CreateClient();

        HttpResponseMessage response = await client.DeleteAsync(VideoUrl(Guid.NewGuid()));

        await response.ShouldBeApiErrorAsync(HttpStatusCode.NotFound, ApiErrorCodes.VideoNotFound);
    }

    [Fact]
    public async Task Delete_FileAlreadyMissingFromDisk_Returns204AndRemovesRow()
    {
        Video video = await SeedVideoAsync(createFile: false);
        HttpClient client = factory.CreateClient();

        HttpResponseMessage response = await client.DeleteAsync(VideoUrl(video.Id));

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await VideoExistsInDbAsync(video.Id)).Should().BeFalse();
    }

    [Fact]
    public async Task Delete_VideoIsProcessing_Returns409AndKeepsRowAndFile()
    {
        Video video = await SeedVideoAsync(VideoStatus.Processing);
        HttpClient client = factory.CreateClient();

        HttpResponseMessage response = await client.DeleteAsync(VideoUrl(video.Id));

        await response.ShouldBeApiErrorAsync(HttpStatusCode.Conflict, ApiErrorCodes.VideoProcessing);
        (await VideoExistsInDbAsync(video.Id)).Should().BeTrue();
        File.Exists(GetFilePath(video)).Should().BeTrue();
    }

    [Fact]
    public async Task Delete_WhileWorkerHoldsActiveProcessingLease_Returns409BeforeTouchingDbOrDiskAndSucceedsOnceReleased()
    {
        // Seed as Ready in the DB to prove the in-memory lease alone blocks deletion (closing the TOCTOU window)
        Video video = await SeedVideoAsync(VideoStatus.Ready);
        IVideoAccessCoordinator coordinator = factory.Services.GetRequiredService<IVideoAccessCoordinator>();
        HttpClient client = factory.CreateClient();

        using (IDisposable? lease = coordinator.TryAcquireProcessingLease(video.Id))
        {
            lease.Should().NotBeNull();

            HttpResponseMessage conflictResponse = await client.DeleteAsync(VideoUrl(video.Id));

            await conflictResponse.ShouldBeApiErrorAsync(HttpStatusCode.Conflict, ApiErrorCodes.VideoProcessing);
            (await VideoExistsInDbAsync(video.Id)).Should().BeTrue();
            File.Exists(GetFilePath(video)).Should().BeTrue();
        }

        HttpResponseMessage deleteResponse = await client.DeleteAsync(VideoUrl(video.Id));

        deleteResponse.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await VideoExistsInDbAsync(video.Id)).Should().BeFalse();
        File.Exists(GetFilePath(video)).Should().BeFalse();
    }

    [Fact]
    public async Task Delete_VideoIsBeingSpliced_Returns409AndKeepsRowAndFile()
    {
        Video video = await SeedVideoAsync(VideoStatus.Ready);
        await SeedSpliceJobAsync(video.Id, SpliceJobStatus.Processing);
        HttpClient client = factory.CreateClient();

        HttpResponseMessage response = await client.DeleteAsync(VideoUrl(video.Id));

        await response.ShouldBeApiErrorAsync(HttpStatusCode.Conflict, ApiErrorCodes.VideoSplicing);
        (await VideoExistsInDbAsync(video.Id)).Should().BeTrue();
        File.Exists(GetFilePath(video)).Should().BeTrue();
    }

    [Fact]
    public async Task Delete_VideoWithSplicedSegments_Returns204AndRemovesSegmentFiles()
    {
        Video video = await SeedVideoAsync(VideoStatus.Ready);
        SpliceJob job = await SeedSpliceJobAsync(video.Id, SpliceJobStatus.Ready);
        string outputDirectory = SpliceProcessingWorker.GetOutputDirectory(factory.StorageDirectory, job.Id);
        Directory.CreateDirectory(outputDirectory);
        await File.WriteAllBytesAsync(Path.Combine(outputDirectory, "segment_000.mp4"), new byte[SeededFileSizeBytes]);
        HttpClient client = factory.CreateClient();

        HttpResponseMessage response = await client.DeleteAsync(VideoUrl(video.Id));

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        Directory.Exists(outputDirectory).Should().BeFalse();
    }

    [Fact]
    public async Task Delete_VideoIsBeingCut_Returns409AndKeepsRowAndFiles()
    {
        Video video = await SeedVideoAsync(VideoStatus.Ready);
        CutJob job = await SeedCutJobAsync(video.Id, CutJobStatus.Processing);
        string outputDirectory = CutJob.GetOutputDirectory(factory.StorageDirectory, job.Id);
        Directory.CreateDirectory(outputDirectory);
        HttpClient client = factory.CreateClient();

        HttpResponseMessage response = await client.DeleteAsync(VideoUrl(video.Id));

        await response.ShouldBeApiErrorAsync(HttpStatusCode.Conflict, ApiErrorCodes.VideoCutting);
        (await VideoExistsInDbAsync(video.Id)).Should().BeTrue();
        (await CutJobsExistForVideoAsync(video.Id)).Should().BeTrue();
        File.Exists(GetFilePath(video)).Should().BeTrue();
        Directory.Exists(outputDirectory).Should().BeTrue();
    }

    [Fact]
    public async Task Delete_VideoWithCutOutputs_Returns204AndRemovesCutFoldersAndJobRows()
    {
        Video video = await SeedVideoAsync(VideoStatus.Ready);
        CutJob readyJob = await SeedCutJobAsync(video.Id, CutJobStatus.Ready);
        CutJob failedJobWithoutFolder = await SeedCutJobAsync(video.Id, CutJobStatus.Failed);
        string outputDirectory = CutJob.GetOutputDirectory(factory.StorageDirectory, readyJob.Id);
        Directory.CreateDirectory(outputDirectory);
        await File.WriteAllBytesAsync(Path.Combine(outputDirectory, "holiday_cut.mp4"), new byte[SeededFileSizeBytes]);
        HttpClient client = factory.CreateClient();

        HttpResponseMessage response = await client.DeleteAsync(VideoUrl(video.Id));

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await VideoExistsInDbAsync(video.Id)).Should().BeFalse();
        (await CutJobsExistForVideoAsync(video.Id)).Should().BeFalse();
        Directory.Exists(outputDirectory).Should().BeFalse();
        Directory.Exists(CutJob.GetOutputDirectory(factory.StorageDirectory, failedJobWithoutFolder.Id)).Should().BeFalse();
    }

    [Fact]
    public async Task Delete_VideoIsBeingCompressed_Returns409AndKeepsRowAndFiles()
    {
        Video video = await SeedVideoAsync(VideoStatus.Ready);
        CompressionJob job = await SeedCompressionJobAsync(video.Id, CompressionJobStatus.Processing);
        string outputDirectory = CompressionJob.GetOutputDirectory(factory.StorageDirectory, job.Id);
        Directory.CreateDirectory(outputDirectory);
        HttpClient client = factory.CreateClient();

        HttpResponseMessage response = await client.DeleteAsync(VideoUrl(video.Id));

        await response.ShouldBeApiErrorAsync(HttpStatusCode.Conflict, ApiErrorCodes.VideoCompressing);
        (await VideoExistsInDbAsync(video.Id)).Should().BeTrue();
        (await CompressionJobsExistForVideoAsync(video.Id)).Should().BeTrue();
        File.Exists(GetFilePath(video)).Should().BeTrue();
        Directory.Exists(outputDirectory).Should().BeTrue();
    }

    [Fact]
    public async Task Delete_VideoWithCompressionOutputs_Returns204AndRemovesCompressionFoldersAndJobRows()
    {
        Video video = await SeedVideoAsync(VideoStatus.Ready);
        CompressionJob readyJob = await SeedCompressionJobAsync(video.Id, CompressionJobStatus.Ready);
        CompressionJob failedJobWithoutFolder = await SeedCompressionJobAsync(video.Id, CompressionJobStatus.Failed);
        string outputDirectory = CompressionJob.GetOutputDirectory(factory.StorageDirectory, readyJob.Id);
        Directory.CreateDirectory(outputDirectory);
        await File.WriteAllBytesAsync(Path.Combine(outputDirectory, "holiday_compressed.mp4"), new byte[SeededFileSizeBytes]);
        HttpClient client = factory.CreateClient();

        HttpResponseMessage response = await client.DeleteAsync(VideoUrl(video.Id));

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await VideoExistsInDbAsync(video.Id)).Should().BeFalse();
        (await CompressionJobsExistForVideoAsync(video.Id)).Should().BeFalse();
        Directory.Exists(outputDirectory).Should().BeFalse();
        Directory.Exists(CompressionJob.GetOutputDirectory(factory.StorageDirectory, failedJobWithoutFolder.Id)).Should().BeFalse();
    }

    [Fact]
    public async Task Upload_ValidVideoFile_BackgroundWorkerExtractsMetadataAndSetsReadyStatus()
    {
        string fixturePath = Path.Combine(AppContext.BaseDirectory, "assets", "sample_320x240.mp4");
        byte[] videoBytes = await File.ReadAllBytesAsync(fixturePath);
        HttpClient client = factory.CreateClient();

        HttpResponseMessage uploadResponse = await client.PostAsync(
            UploadUrl,
            CreateUpload("sample.mp4", "video/mp4", videoBytes)
        );

        uploadResponse.StatusCode.Should().Be(HttpStatusCode.Created);
        VideoUploadResponse uploadBody = (await uploadResponse.Content.ReadFromJsonAsync<VideoUploadResponse>())!;

        JsonElement finalVideo = await PollUntilFinishedAsync(client, uploadBody.Id, TimeSpan.FromSeconds(10));

        finalVideo.GetProperty("status").GetString().Should().Be(nameof(VideoStatus.Ready));
        finalVideo.GetProperty("durationSeconds").GetDouble().Should().BeApproximately(1.0, 0.1);
        finalVideo.GetProperty("resolution").GetProperty("width").GetInt32().Should().Be(320);
        finalVideo.GetProperty("resolution").GetProperty("height").GetInt32().Should().Be(240);
        finalVideo.GetProperty("codec").GetString().Should().Be("h264");
    }

    [Fact]
    public async Task Upload_CorruptedVideoFile_BackgroundWorkerSetsFailedStatusWithoutCrashing()
    {
        byte[] corruptedBytes = "not-a-real-video-stream-content"u8.ToArray();
        HttpClient client = factory.CreateClient();

        HttpResponseMessage uploadResponse = await client.PostAsync(
            UploadUrl,
            CreateUpload("corrupt.mp4", "video/mp4", corruptedBytes)
        );

        uploadResponse.StatusCode.Should().Be(HttpStatusCode.Created);
        VideoUploadResponse uploadBody = (await uploadResponse.Content.ReadFromJsonAsync<VideoUploadResponse>())!;

        JsonElement finalVideo = await PollUntilFinishedAsync(client, uploadBody.Id, TimeSpan.FromSeconds(10));

        finalVideo.GetProperty("status").GetString().Should().Be(nameof(VideoStatus.Failed));
        finalVideo.GetProperty("durationSeconds").ValueKind.Should().Be(JsonValueKind.Null);
        finalVideo.GetProperty("resolution").ValueKind.Should().Be(JsonValueKind.Null);
        finalVideo.GetProperty("codec").ValueKind.Should().Be(JsonValueKind.Null);
    }

    private static MultipartFormDataContent CreateUpload(string fileName, string contentType, byte[] fileBytes)
    {
        MultipartFormDataContent content = new();
        ByteArrayContent fileContent = new(fileBytes);
        fileContent.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        content.Add(fileContent, "file", fileName);
        return content;
    }

    private static async Task<JsonElement> PollUntilFinishedAsync(HttpClient client, Guid id, TimeSpan timeout)
    {
        using CancellationTokenSource cts = new(timeout);
        while (!cts.IsCancellationRequested)
        {
            HttpResponseMessage response = await client.GetAsync(VideoUrl(id), cts.Token);
            if (response.IsSuccessStatusCode)
            {
                JsonElement video = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: cts.Token);
                string? status = video.GetProperty("status").GetString();
                if (status is nameof(VideoStatus.Ready) or nameof(VideoStatus.Failed))
                {
                    return video;
                }
            }

            await Task.Delay(100, cts.Token);
        }

        throw new TimeoutException($"Video {id} did not finish processing within {timeout}.");
    }

    private static MultipartFormDataContent CreateUpload(params (string FileName, string ContentType, int SizeBytes)[] files)
    {
        MultipartFormDataContent content = new();
        foreach ((string fileName, string contentType, int sizeBytes) in files)
        {
            ByteArrayContent fileContent = new(new byte[sizeBytes]);
            fileContent.Headers.ContentType = new MediaTypeHeaderValue(contentType);
            content.Add(fileContent, "file", fileName);
        }

        return content;
    }

    private static string VideoUrl(Guid id)
    {
        return $"/api/videos/{id}";
    }

    private static string StreamUrl(Guid id)
    {
        return $"/api/videos/{id}/stream";
    }

    private string GetFilePath(Video video)
    {
        return Path.Combine(factory.StorageDirectory, video.FileName);
    }

    // Inserts the row directly instead of going through POST, so these tests don't depend on upload
    private async Task<Video> SeedVideoAsync(
        VideoStatus status = VideoStatus.Uploaded,
        bool createFile = true,
        DateTime? expiresAt = null)
    {
        Video video = new()
        {
            SessionId = VideoApiFactory.DefaultTestSessionId,
            OriginalFileName = "holiday.mp4",
            ContentType = "video/mp4",
            SizeBytes = SeededFileSizeBytes,
            DurationSeconds = 12.5,
            Status = status,
        };
        if (expiresAt is not null)
        {
            video.ExpiresAt = expiresAt.Value;
        }
        video.FileName = $"{video.Id}.mp4";

        if (createFile)
        {
            Directory.CreateDirectory(factory.StorageDirectory);
            await File.WriteAllBytesAsync(GetFilePath(video), new byte[SeededFileSizeBytes]);
        }

        using IServiceScope scope = factory.Services.CreateScope();
        AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.Videos.Add(video);
        await db.SaveChangesAsync();

        return video;
    }

    private async Task<SpliceJob> SeedSpliceJobAsync(Guid videoId, SpliceJobStatus status)
    {
        SpliceJob job = new()
        {
            SourceVideoId = videoId,
            Mode = SpliceMode.ByLength,
            SegmentValue = 5,
            Status = status,
        };

        using IServiceScope scope = factory.Services.CreateScope();
        AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.SpliceJobs.Add(job);
        await db.SaveChangesAsync();

        return job;
    }

    private async Task<CutJob> SeedCutJobAsync(Guid videoId, CutJobStatus status)
    {
        CutJob job = new()
        {
            SourceVideoId = videoId,
            StartSeconds = 1.0,
            EndSeconds = 6.0,
            Mode = CutMode.FastCopy,
            Status = status,
        };

        using IServiceScope scope = factory.Services.CreateScope();
        AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.CutJobs.Add(job);
        await db.SaveChangesAsync();

        return job;
    }

    private async Task<bool> VideoExistsInDbAsync(Guid id)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.Videos.AnyAsync(v => v.Id == id);
    }

    private async Task<bool> CutJobsExistForVideoAsync(Guid videoId)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.CutJobs.AnyAsync(j => j.SourceVideoId == videoId);
    }

    private async Task<CompressionJob> SeedCompressionJobAsync(Guid videoId, CompressionJobStatus status)
    {
        CompressionJob job = new()
        {
            SourceVideoId = videoId,
            Format = OutputContainerFormat.Mp4,
            VideoCodec = VideoCodecOption.H264,
            Crf = 23,
            Preset = EncodingPresetOption.Medium,
            Status = status,
        };

        using IServiceScope scope = factory.Services.CreateScope();
        AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.CompressionJobs.Add(job);
        await db.SaveChangesAsync();

        return job;
    }

    private async Task<bool> CompressionJobsExistForVideoAsync(Guid videoId)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.CompressionJobs.AnyAsync(j => j.SourceVideoId == videoId);
    }
}
