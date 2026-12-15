using System.Diagnostics;

using DinoSplicer.Api.Data;
using DinoSplicer.Api.Models;
using DinoSplicer.Api.Observability;

using Microsoft.Extensions.Options;

namespace DinoSplicer.Api.Services;

public class VideoProcessingWorker(
    IBackgroundJobQueue<Video> queue,
    IServiceScopeFactory scopeFactory,
    ILogger<VideoProcessingWorker> logger,
    IVideoAccessCoordinator accessCoordinator,
    DinoSplicerMetrics metrics
) : BackgroundService
{
    private static readonly TimeSpan LeaseRetryDelay = TimeSpan.FromMilliseconds(50);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (Guid videoId in queue.DequeueAllAsync(stoppingToken))
        {
            try
            {
                await ProcessAsync(videoId, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Unexpected error while processing video {VideoId}", videoId);
            }
        }
    }

    public async Task ProcessAsync(Guid videoId, CancellationToken cancellationToken)
    {
        using IDisposable? lease = accessCoordinator.TryAcquireProcessingLease(videoId);
        if (lease is null)
        {
            logger.LogInformation("Video {VideoId} is currently being deleted, requeuing metadata extraction", videoId);
            await Task.Delay(LeaseRetryDelay, cancellationToken);
            await queue.EnqueueAsync(videoId, cancellationToken);
            return;
        }

        using IServiceScope scope = scopeFactory.CreateScope();
        AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        IVideoMetadataExtractor extractor = scope.ServiceProvider.GetRequiredService<IVideoMetadataExtractor>();
        VideoUploadOptions options = scope.ServiceProvider.GetRequiredService<IOptions<VideoUploadOptions>>().Value;
        IWebHostEnvironment environment = scope.ServiceProvider.GetRequiredService<IWebHostEnvironment>();

        Video? video = await db.Videos.FindAsync([videoId], cancellationToken);
        if (video is null)
        {
            logger.LogWarning("Video {VideoId} no longer exists, skipping metadata extraction", videoId);
            return;
        }

        if (video.Status is VideoStatus.Ready or VideoStatus.Failed)
        {
            logger.LogInformation("Video {VideoId} is already {Status}, skipping", videoId, video.Status);
            return;
        }

        video.Status = VideoStatus.Processing;
        await db.SaveChangesAsync(cancellationToken);

        using Activity? activity = DinoSplicerTelemetry.StartWorkerActivity(
            "ProcessVideoMetadata",
            DinoSplicerMetrics.MetadataJobType,
            video.Id
        );
        using IDisposable? logScope = DinoSplicerTelemetry.BeginWorkerLogScope(logger, video.Id, video.Id, activity);

        logger.LogInformation("Started metadata extraction for video {VideoId}", video.Id);
        metrics.RecordJobStarted(DinoSplicerMetrics.MetadataJobType);
        long startedAt = Stopwatch.GetTimestamp();

        string filePath = Path.Combine(Path.GetFullPath(options.StoragePath, environment.ContentRootPath), video.FileName);

        try
        {
            VideoMetadata metadata = await extractor.ExtractMetadata(
                filePath: filePath,
                extractCodec: true,
                timeout: TimeSpan.FromSeconds(options.MetadataTimeoutSeconds),
                cancellationToken: cancellationToken
            );

            video.DurationSeconds = metadata.Duration.TotalSeconds;
            video.Resolution = metadata.Resolution;
            video.Codec = metadata.Codec;
            video.Status = VideoStatus.Ready;
            activity?.SetStatus(ActivityStatusCode.Ok);
            metrics.RecordJobCompleted(DinoSplicerMetrics.MetadataJobType, Stopwatch.GetElapsedTime(startedAt).TotalSeconds);
            logger.LogInformation("Completed metadata extraction for video {VideoId}", video.Id);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            video.Status = VideoStatus.Uploaded;
            await db.SaveChangesAsync(CancellationToken.None);
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Metadata extraction failed for video {VideoId}", videoId);
            video.Status = VideoStatus.Failed;
            DinoSplicerTelemetry.RecordActivityException(activity, ex);
            metrics.RecordJobFailed(DinoSplicerMetrics.MetadataJobType, Stopwatch.GetElapsedTime(startedAt).TotalSeconds);
        }

        await db.SaveChangesAsync(CancellationToken.None);
    }
}
