using DinoSplicer.Api.Data;
using DinoSplicer.Api.Models;
using DinoSplicer.Api.Observability;
using DinoSplicer.Api.Services;

using FluentAssertions;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace DinoSplicer.Api.Tests.Services;

public class VideoProcessingWorkerTests(WorkerlessVideoApiFactory factory) : IClassFixture<WorkerlessVideoApiFactory>
{
    private async Task<Video> SeedVideoAsync(VideoStatus status, DateTime? createdAt = null)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        Video video = new()
        {
            OriginalFileName = "test.mp4",
            FileName = $"{Guid.NewGuid()}.mp4",
            ContentType = "video/mp4",
            SizeBytes = 1024,
            Status = status,
            CreatedAt = createdAt ?? DateTime.UtcNow,
        };

        db.Videos.Add(video);
        await db.SaveChangesAsync();
        return video;
    }

    private async Task<VideoStatus> GetStatusAsync(Guid id)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Video video = await db.Videos.FindAsync([id]) ?? throw new InvalidOperationException("Video not found");
        return video.Status;
    }

    private VideoProcessingWorker CreateWorker(
        IBackgroundJobQueue<Video> queue,
        IVideoMetadataExtractor? extractor = null,
        IVideoAccessCoordinator? accessCoordinator = null
    )
    {
        IServiceScopeFactory scopeFactory = factory.Services.GetRequiredService<IServiceScopeFactory>();
        if (extractor is not null)
        {
            scopeFactory = new ExtractorOverrideScopeFactory(scopeFactory, extractor);
        }

        ILogger<VideoProcessingWorker> logger = NullLogger<VideoProcessingWorker>.Instance;
        DinoSplicerMetrics metrics = factory.Services.GetRequiredService<DinoSplicerMetrics>();
        return new VideoProcessingWorker(queue, scopeFactory, logger, accessCoordinator ?? new VideoAccessCoordinator(), metrics);
    }

    private static async Task<List<Guid>> DequeueAsync(IBackgroundJobQueue<Video> queue, int count)
    {
        using CancellationTokenSource cts = new(TimeSpan.FromSeconds(5));
        List<Guid> ids = [];
        await foreach (Guid id in queue.DequeueAllAsync(cts.Token))
        {
            ids.Add(id);
            if (ids.Count == count)
            {
                break;
            }
        }

        return ids;
    }

    [Theory]
    [InlineData(VideoStatus.Ready)]
    [InlineData(VideoStatus.Failed)]
    public async Task ProcessAsync_AlreadyFinishedVideo_IsSkipped(VideoStatus status)
    {
        Video video = await SeedVideoAsync(status);
        VideoProcessingWorker worker = CreateWorker(new BackgroundJobQueue<Video>(), new HangingExtractor(new TaskCompletionSource()));

        await worker.ProcessAsync(video.Id, CancellationToken.None);

        (await GetStatusAsync(video.Id)).Should().Be(status);
    }

    [Fact]
    public async Task ProcessAsync_CancellationRequested_RevertsToUploadedAndRethrows()
    {
        TaskCompletionSource extractorStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Video video = await SeedVideoAsync(VideoStatus.Uploaded);
        VideoProcessingWorker worker = CreateWorker(new BackgroundJobQueue<Video>(), new HangingExtractor(extractorStarted));

        using CancellationTokenSource cts = new();
        Task processTask = worker.ProcessAsync(video.Id, cts.Token);

        await extractorStarted.Task;
        await cts.CancelAsync();

        await FluentActions.Awaiting(() => processTask).Should().ThrowAsync<OperationCanceledException>();
        // (await GetStatusAsync(video.Id)).Should().Be(VideoStatus.Uploaded); // temp change 
        (await GetStatusAsync(video.Id)).Should().Be(VideoStatus.Uploaded, $"video id is {video.Id}"); // can delete later probably, but this was changed for diagnostic purposes
    }

    [Fact]
    public async Task ProcessAsync_HoldsProcessingLeaseWhileRunning_AndReleasesLeaseWhenFinished()
    {
        TaskCompletionSource extractorStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource releaseExtractor = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Video video = await SeedVideoAsync(VideoStatus.Uploaded);
        VideoAccessCoordinator coordinator = new();
        VideoProcessingWorker worker = CreateWorker(
            new BackgroundJobQueue<Video>(),
            new GatedExtractor(extractorStarted, releaseExtractor),
            coordinator
        );

        Task processTask = worker.ProcessAsync(video.Id, CancellationToken.None);
        await extractorStarted.Task;

        // While worker is running, delete is blocked by the active processing lease
        coordinator.TryAcquireDelete(video.Id).Should().BeFalse();

        releaseExtractor.SetResult();
        await processTask;

        // Once worker finishes, lease is disposed and delete succeeds
        coordinator.TryAcquireDelete(video.Id).Should().BeTrue();
        coordinator.CompleteDelete(video.Id);
    }

    [Fact]
    public async Task ProcessAsync_WhenDeleteLockIsHeld_RequeuesVideoAndProcessesOnceDeleteCompletes()
    {
        TaskCompletionSource extractorStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource releaseExtractor = new(TaskCreationOptions.RunContinuationsAsynchronously);
        releaseExtractor.SetResult();

        Video video = await SeedVideoAsync(VideoStatus.Uploaded);
        BackgroundJobQueue<Video> queue = new();
        VideoAccessCoordinator coordinator = new();
        VideoProcessingWorker worker = CreateWorker(
            queue,
            new GatedExtractor(extractorStarted, releaseExtractor),
            coordinator
        );

        coordinator.TryAcquireDelete(video.Id).Should().BeTrue();

        await worker.ProcessAsync(video.Id, CancellationToken.None);

        (await GetStatusAsync(video.Id)).Should().Be(VideoStatus.Uploaded);
        List<Guid> requeued = await DequeueAsync(queue, 1);
        requeued.Should().ContainSingle().Which.Should().Be(video.Id);

        // Simulate the delete failing and releasing the lock without removing the row
        coordinator.CompleteDelete(video.Id);

        await worker.ProcessAsync(requeued[0], CancellationToken.None);

        (await GetStatusAsync(video.Id)).Should().Be(VideoStatus.Ready);
    }

    private sealed class GatedExtractor(TaskCompletionSource started, TaskCompletionSource gate) : IVideoMetadataExtractor
    {
        public async Task<VideoMetadata> ExtractMetadata(
            string filePath,
            bool extractCodec = true,
            TimeSpan? timeout = null,
            CancellationToken cancellationToken = default
        )
        {
            started.TrySetResult();
            await gate.Task.WaitAsync(cancellationToken);
            return new VideoMetadata(TimeSpan.FromSeconds(5), new Resolution(320, 240), "h264");
        }
    }

    private sealed class HangingExtractor(TaskCompletionSource started) : IVideoMetadataExtractor
    {
        public async Task<VideoMetadata> ExtractMetadata(
            string filePath,
            bool extractCodec = true,
            TimeSpan? timeout = null,
            CancellationToken cancellationToken = default
        )
        {
            started.TrySetResult();
            await Task.Delay(Timeout.Infinite, cancellationToken);
            throw new InvalidOperationException("Unreachable");
        }
    }

    private sealed class ExtractorOverrideScopeFactory(IServiceScopeFactory inner, IVideoMetadataExtractor extractor) : IServiceScopeFactory
    {
        public IServiceScope CreateScope() => new OverrideScope(inner.CreateScope(), extractor);

        private sealed class OverrideScope(IServiceScope innerScope, IVideoMetadataExtractor extractor) : IServiceScope, IServiceProvider
        {
            public IServiceProvider ServiceProvider => this;

            public object? GetService(Type serviceType) =>
                serviceType == typeof(IVideoMetadataExtractor) ? extractor : innerScope.ServiceProvider.GetService(serviceType);

            public void Dispose() => innerScope.Dispose();
        }
    }
}
