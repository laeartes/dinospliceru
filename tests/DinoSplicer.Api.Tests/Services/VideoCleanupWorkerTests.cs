using DinoSplicer.Api.Data;
using DinoSplicer.Api.Models;
using DinoSplicer.Api.Observability;
using DinoSplicer.Api.Services;

using FluentAssertions;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace DinoSplicer.Api.Tests.Services;

public class VideoCleanupWorkerTests(VideoApiFactory factory) : IClassFixture<VideoApiFactory>
{
    private static readonly DateTime Expired = DateTime.UtcNow.AddHours(-1);
    private static readonly DateTime NotExpired = DateTime.UtcNow.AddHours(47);

    [Fact]
    public async Task Cleanup_ExpiredVideo_DeletesRowFileJobsAndAllOutputFolders()
    {
        Video video = await SeedVideoAsync(Expired);
        SpliceJob spliceJob = await SeedSpliceJobAsync(video.Id, SpliceJobStatus.Ready);
        CutJob cutJob = await SeedCutJobAsync(video.Id, CutJobStatus.Ready);
        CompressionJob compressionJob = await SeedCompressionJobAsync(video.Id, CompressionJobStatus.Ready);
        string spliceFolder = CreateOutputFolder(SpliceProcessingWorker.GetOutputDirectory(factory.StorageDirectory, spliceJob.Id));
        string cutFolder = CreateOutputFolder(CutJob.GetOutputDirectory(factory.StorageDirectory, cutJob.Id));
        string compressionFolder = CreateOutputFolder(CompressionJob.GetOutputDirectory(factory.StorageDirectory, compressionJob.Id));

        await CreateWorker().CleanupExpiredVideosAsync(CancellationToken.None);

        (await VideoExistsAsync(video.Id)).Should().BeFalse();
        File.Exists(GetFilePath(video)).Should().BeFalse();
        (await JobsExistAsync(video.Id)).Should().BeFalse();
        Directory.Exists(spliceFolder).Should().BeFalse();
        Directory.Exists(cutFolder).Should().BeFalse();
        Directory.Exists(compressionFolder).Should().BeFalse();
    }

    [Fact]
    public async Task Cleanup_VideoNotExpiredYet_KeepsRowAndFile()
    {
        Video video = await SeedVideoAsync(NotExpired);

        await CreateWorker().CleanupExpiredVideosAsync(CancellationToken.None);

        (await VideoExistsAsync(video.Id)).Should().BeTrue();
        File.Exists(GetFilePath(video)).Should().BeTrue();
    }

    [Theory]
    [InlineData("splice", false)]
    [InlineData("splice", true)]
    [InlineData("cut", false)]
    [InlineData("cut", true)]
    [InlineData("compression", false)]
    [InlineData("compression", true)]
    public async Task Cleanup_ExpiredVideoWithPendingOrProcessingJob_IsSkipped(string jobType, bool processing)
    {
        Video video = await SeedVideoAsync(Expired);
        await SeedActiveJobAsync(video.Id, jobType, processing);

        await CreateWorker().CleanupExpiredVideosAsync(CancellationToken.None);

        (await VideoExistsAsync(video.Id)).Should().BeTrue();
        File.Exists(GetFilePath(video)).Should().BeTrue();
    }

    [Theory]
    [InlineData(VideoStatus.Uploaded)]
    [InlineData(VideoStatus.Processing)]
    public async Task Cleanup_ExpiredVideoStillBeingProcessed_IsSkipped(VideoStatus status)
    {
        Video video = await SeedVideoAsync(Expired, status);

        await CreateWorker().CleanupExpiredVideosAsync(CancellationToken.None);

        (await VideoExistsAsync(video.Id)).Should().BeTrue();
    }

    [Fact]
    public async Task Cleanup_VideoLeasedByWorker_IsSkippedOthersStillDeletedAndRetriedNextRun()
    {
        Video leasedVideo = await SeedVideoAsync(Expired);
        Video otherVideo = await SeedVideoAsync(Expired);
        IVideoAccessCoordinator coordinator = factory.Services.GetRequiredService<IVideoAccessCoordinator>();
        VideoCleanupWorker worker = CreateWorker();

        using (IDisposable? lease = coordinator.TryAcquireProcessingLease(leasedVideo.Id))
        {
            lease.Should().NotBeNull();

            await worker.CleanupExpiredVideosAsync(CancellationToken.None);

            (await VideoExistsAsync(leasedVideo.Id)).Should().BeTrue();
            File.Exists(GetFilePath(leasedVideo)).Should().BeTrue();
            (await VideoExistsAsync(otherVideo.Id)).Should().BeFalse();
        }

        await worker.CleanupExpiredVideosAsync(CancellationToken.None);

        (await VideoExistsAsync(leasedVideo.Id)).Should().BeFalse();
    }

    [Fact]
    public async Task Cleanup_FilesAlreadyMissingFromDisk_DeletesRowWithoutThrowing()
    {
        Video video = await SeedVideoAsync(Expired, createFile: false);
        await SeedCutJobAsync(video.Id, CutJobStatus.Ready);

        int deletedCount = await CreateWorker().CleanupExpiredVideosAsync(CancellationToken.None);

        deletedCount.Should().BeGreaterThanOrEqualTo(1);
        (await VideoExistsAsync(video.Id)).Should().BeFalse();
    }

    private VideoCleanupWorker CreateWorker()
    {
        return new VideoCleanupWorker(
            factory.Services.GetRequiredService<IServiceScopeFactory>(),
            Options.Create(new VideoRetentionOptions()),
            factory.Services.GetRequiredService<DinoSplicerMetrics>(),
            NullLogger<VideoCleanupWorker>.Instance
        );
    }

    private string GetFilePath(Video video)
    {
        return Path.Combine(factory.StorageDirectory, video.FileName);
    }

    private static string CreateOutputFolder(string folder)
    {
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, "output.mp4"), [1, 2, 3]);
        return folder;
    }

    private async Task<Video> SeedVideoAsync(DateTime expiresAt, VideoStatus status = VideoStatus.Ready, bool createFile = true)
    {
        Video video = new()
        {
            SessionId = VideoApiFactory.DefaultTestSessionId,
            OriginalFileName = "holiday.mp4",
            ContentType = "video/mp4",
            SizeBytes = 1024,
            DurationSeconds = 12.5,
            Status = status,
            ExpiresAt = expiresAt,
        };
        video.FileName = $"{video.Id}.mp4";

        if (createFile)
        {
            Directory.CreateDirectory(factory.StorageDirectory);
            await File.WriteAllBytesAsync(GetFilePath(video), new byte[1024]);
        }

        using IServiceScope scope = factory.Services.CreateScope();
        AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.Videos.Add(video);
        await db.SaveChangesAsync();

        return video;
    }

    private async Task SeedActiveJobAsync(Guid videoId, string jobType, bool processing)
    {
        switch (jobType)
        {
            case "splice":
                await SeedSpliceJobAsync(videoId, processing ? SpliceJobStatus.Processing : SpliceJobStatus.Pending);
                break;
            case "cut":
                await SeedCutJobAsync(videoId, processing ? CutJobStatus.Processing : CutJobStatus.Pending);
                break;
            case "compression":
                await SeedCompressionJobAsync(videoId, processing ? CompressionJobStatus.Processing : CompressionJobStatus.Pending);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(jobType), jobType, null);
        }
    }

    private async Task<SpliceJob> SeedSpliceJobAsync(Guid videoId, SpliceJobStatus status)
    {
        SpliceJob job = new() { SourceVideoId = videoId, Mode = SpliceMode.ByLength, SegmentValue = 5, Status = status };
        await SaveAsync(db => db.SpliceJobs.Add(job));
        return job;
    }

    private async Task<CutJob> SeedCutJobAsync(Guid videoId, CutJobStatus status)
    {
        CutJob job = new() { SourceVideoId = videoId, StartSeconds = 1.0, EndSeconds = 6.0, Mode = CutMode.FastCopy, Status = status };
        await SaveAsync(db => db.CutJobs.Add(job));
        return job;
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
        await SaveAsync(db => db.CompressionJobs.Add(job));
        return job;
    }

    private async Task SaveAsync(Action<AppDbContext> add)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        add(db);
        await db.SaveChangesAsync();
    }

    private async Task<bool> VideoExistsAsync(Guid videoId)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.Videos.AnyAsync(v => v.Id == videoId);
    }

    private async Task<bool> JobsExistAsync(Guid videoId)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.SpliceJobs.AnyAsync(j => j.SourceVideoId == videoId)
            || await db.CutJobs.AnyAsync(j => j.SourceVideoId == videoId)
            || await db.CompressionJobs.AnyAsync(j => j.SourceVideoId == videoId);
    }
}
