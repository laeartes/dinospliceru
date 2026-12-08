using DinoSplicer.Api.Data;
using DinoSplicer.Api.Models;
using DinoSplicer.Api.Services;

using FluentAssertions;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace DinoSplicer.Api.Tests.Services;

public class StartupJobRecoveryServiceTests(VideoApiFactory factory) : IClassFixture<VideoApiFactory>
{
    [Fact]
    public async Task ServerRestart_MarksInterruptedVideosAndJobsFailedAndCleansPartialOutputs()
    {
        Video uploadedVideo = CreateVideo(VideoStatus.Uploaded);
        Video processingVideo = CreateVideo(VideoStatus.Processing);
        Video readyVideo = CreateVideo(VideoStatus.Ready);

        CutJob pendingCut = CreateCutJob(readyVideo.Id, CutJobStatus.Pending);
        CutJob processingCut = CreateCutJob(readyVideo.Id, CutJobStatus.Processing);
        CutJob readyCut = CreateCutJob(readyVideo.Id, CutJobStatus.Ready);

        CompressionJob pendingCompression = CreateCompressionJob(readyVideo.Id, CompressionJobStatus.Pending);
        CompressionJob processingCompression = CreateCompressionJob(readyVideo.Id, CompressionJobStatus.Processing);
        CompressionJob readyCompression = CreateCompressionJob(readyVideo.Id, CompressionJobStatus.Ready);

        SpliceJob pendingSplice = CreateSpliceJob(readyVideo.Id, SpliceJobStatus.Pending);
        SpliceJob processingSplice = CreateSpliceJob(readyVideo.Id, SpliceJobStatus.Processing);
        SpliceJob readySplice = CreateSpliceJob(readyVideo.Id, SpliceJobStatus.Ready);

        await using (AsyncServiceScope seedScope = factory.Services.CreateAsyncScope())
        {
            AppDbContext db = seedScope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Videos.AddRange(uploadedVideo, processingVideo, readyVideo);
            db.CutJobs.AddRange(pendingCut, processingCut, readyCut);
            db.CompressionJobs.AddRange(pendingCompression, processingCompression, readyCompression);
            db.SpliceJobs.AddRange(pendingSplice, processingSplice, readySplice);
            await db.SaveChangesAsync();
        }

        string partialCutDir = CreatePartialFile(CutJob.GetOutputDirectory(factory.StorageDirectory, processingCut.Id));
        string partialCompressionDir = CreatePartialFile(CompressionJob.GetOutputDirectory(factory.StorageDirectory, processingCompression.Id));
        string partialSpliceDir = CreatePartialFile(SpliceProcessingWorker.GetOutputDirectory(factory.StorageDirectory, processingSplice.Id));
        string readyCutDir = CreatePartialFile(CutJob.GetOutputDirectory(factory.StorageDirectory, readyCut.Id));

        // Boot a fresh host instance against the same database to trigger Program.cs startup recovery
        using WebApplicationFactory<Program> restartedHost = factory.WithConfiguration(new Dictionary<string, string?>());
        _ = restartedHost.Services;

        await using AsyncServiceScope verifyScope = factory.Services.CreateAsyncScope();
        AppDbContext verifyDb = verifyScope.ServiceProvider.GetRequiredService<AppDbContext>();

        (await verifyDb.Videos.AsNoTracking().SingleAsync(v => v.Id == uploadedVideo.Id)).Status.Should().Be(VideoStatus.Failed);
        (await verifyDb.Videos.AsNoTracking().SingleAsync(v => v.Id == processingVideo.Id)).Status.Should().Be(VideoStatus.Failed);
        (await verifyDb.Videos.AsNoTracking().SingleAsync(v => v.Id == readyVideo.Id)).Status.Should().Be(VideoStatus.Ready);

        foreach (Guid id in new[] { pendingCut.Id, processingCut.Id })
        {
            CutJob recovered = await verifyDb.CutJobs.AsNoTracking().SingleAsync(j => j.Id == id);
            recovered.Status.Should().Be(CutJobStatus.Failed);
            recovered.ErrorMessage.Should().Be(StartupJobRecoveryService.InterruptedErrorMessage);
        }
        (await verifyDb.CutJobs.AsNoTracking().SingleAsync(j => j.Id == readyCut.Id)).Status.Should().Be(CutJobStatus.Ready);

        foreach (Guid id in new[] { pendingCompression.Id, processingCompression.Id })
        {
            CompressionJob recovered = await verifyDb.CompressionJobs.AsNoTracking().SingleAsync(j => j.Id == id);
            recovered.Status.Should().Be(CompressionJobStatus.Failed);
            recovered.ErrorMessage.Should().Be(StartupJobRecoveryService.InterruptedErrorMessage);
        }
        (await verifyDb.CompressionJobs.AsNoTracking().SingleAsync(j => j.Id == readyCompression.Id)).Status.Should().Be(CompressionJobStatus.Ready);

        foreach (Guid id in new[] { pendingSplice.Id, processingSplice.Id })
        {
            SpliceJob recovered = await verifyDb.SpliceJobs.AsNoTracking().SingleAsync(j => j.Id == id);
            recovered.Status.Should().Be(SpliceJobStatus.Failed);
            recovered.ErrorMessage.Should().Be(StartupJobRecoveryService.InterruptedErrorMessage);
        }
        (await verifyDb.SpliceJobs.AsNoTracking().SingleAsync(j => j.Id == readySplice.Id)).Status.Should().Be(SpliceJobStatus.Ready);

        Directory.Exists(partialCutDir).Should().BeFalse();
        Directory.Exists(partialCompressionDir).Should().BeFalse();
        Directory.Exists(partialSpliceDir).Should().BeFalse();
        Directory.Exists(readyCutDir).Should().BeTrue();
    }

    [Fact]
    public async Task ServerRestartWithMigrateOnStartupDisabled_StillRecoversInterruptedJobs()
    {
        Video processingVideo = CreateVideo(VideoStatus.Processing);
        await using (AsyncServiceScope seedScope = factory.Services.CreateAsyncScope())
        {
            AppDbContext db = seedScope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Videos.Add(processingVideo);
            await db.SaveChangesAsync();
        }

        using WebApplicationFactory<Program> restartedHost = factory.WithConfiguration(new Dictionary<string, string?>
        {
            ["Database:MigrateOnStartup"] = "false",
        });
        _ = restartedHost.Services;

        await using AsyncServiceScope verifyScope = factory.Services.CreateAsyncScope();
        AppDbContext verifyDb = verifyScope.ServiceProvider.GetRequiredService<AppDbContext>();
        (await verifyDb.Videos.AsNoTracking().SingleAsync(v => v.Id == processingVideo.Id)).Status.Should().Be(VideoStatus.Failed);
    }

    [Fact]
    public async Task RecoverInterruptedJobsAsync_WhenNoInterruptedJobsExist_ReturnsZero()
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        IStartupJobRecoveryService recoveryService = scope.ServiceProvider.GetRequiredService<IStartupJobRecoveryService>();

        int recovered = await recoveryService.RecoverInterruptedJobsAsync();

        recovered.Should().Be(0);
    }

    private static string CreatePartialFile(string directory)
    {
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "partial.tmp"), "incomplete");
        return directory;
    }

    private static Video CreateVideo(VideoStatus status)
    {
        Guid id = Guid.NewGuid();
        return new Video
        {
            Id = id,
            FileName = $"{id}.mp4",
            OriginalFileName = "sample.mp4",
            ContentType = "video/mp4",
            SizeBytes = 1024,
            DurationSeconds = 30,
            Resolution = new Resolution(1280, 720),
            Codec = "h264",
            Status = status,
        };
    }

    private static CutJob CreateCutJob(Guid sourceVideoId, CutJobStatus status) => new()
    {
        SourceVideoId = sourceVideoId,
        StartSeconds = 0,
        EndSeconds = 5,
        Mode = CutMode.FastCopy,
        Status = status,
    };

    private static CompressionJob CreateCompressionJob(Guid sourceVideoId, CompressionJobStatus status) => new()
    {
        SourceVideoId = sourceVideoId,
        Format = OutputContainerFormat.Mp4,
        VideoCodec = VideoCodecOption.H264,
        Crf = 23,
        Preset = EncodingPresetOption.Medium,
        Status = status,
    };

    private static SpliceJob CreateSpliceJob(Guid sourceVideoId, SpliceJobStatus status) => new()
    {
        SourceVideoId = sourceVideoId,
        Mode = SpliceMode.ByLength,
        SegmentValue = 5,
        Status = status,
    };
}
