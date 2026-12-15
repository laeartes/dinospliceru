using System.Diagnostics;

using DinoSplicer.Api.Data;
using DinoSplicer.Api.Exceptions;
using DinoSplicer.Api.Models;
using DinoSplicer.Api.Observability;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace DinoSplicer.Api.Services;

public class SpliceProcessingWorker(
    IBackgroundJobQueue<SpliceJob> queue,
    IServiceScopeFactory scopeFactory,
    ILogger<SpliceProcessingWorker> logger,
    IVideoAccessCoordinator accessCoordinator,
    DinoSplicerMetrics metrics
) : BackgroundService
{
    // Segments are stored under <storage>/splices/<job id>/
    public const string OutputDirectoryName = "splices";

    public static string GetOutputDirectory(string storageDirectory, Guid jobId)
    {
        return Path.Combine(storageDirectory, OutputDirectoryName, jobId.ToString());
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (Guid jobId in queue.DequeueAllAsync(stoppingToken))
        {
            try
            {
                await ProcessAsync(jobId, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Unexpected error while processing splice job {JobId}", jobId);
            }
        }
    }

    public async Task ProcessAsync(Guid jobId, CancellationToken cancellationToken)
    {
        using IServiceScope scope = scopeFactory.CreateScope();
        AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        IVideoSplicer splicer = scope.ServiceProvider.GetRequiredService<IVideoSplicer>();
        IFileSystem fileSystem = scope.ServiceProvider.GetRequiredService<IFileSystem>();
        VideoUploadOptions options = scope.ServiceProvider.GetRequiredService<IOptions<VideoUploadOptions>>().Value;
        IWebHostEnvironment environment = scope.ServiceProvider.GetRequiredService<IWebHostEnvironment>();

        SpliceJob? job = await db.SpliceJobs
            .Include(j => j.SourceVideo)
            .FirstOrDefaultAsync(j => j.Id == jobId, cancellationToken);
        if (job is null || job.SourceVideo is null)
        {
            logger.LogWarning("Splice job {JobId} no longer exists, skipping", jobId);
            return;
        }

        Video video = job.SourceVideo;

        using IDisposable? lease = accessCoordinator.TryAcquireProcessingLease(video.Id);
        if (lease is null)
        {
            logger.LogInformation("Source video {VideoId} for splice job {JobId} is being deleted, skipping", video.Id, jobId);

            // Leaving the job Pending would strand it forever if the delete does not go through
            if (job.Status is not (SpliceJobStatus.Ready or SpliceJobStatus.Failed))
            {
                job.Status = SpliceJobStatus.Failed;
                job.ErrorMessage = "The source video is being deleted.";
                await db.SaveChangesAsync(CancellationToken.None);
            }

            return;
        }

        // Re-check existence under the lease in case a delete completed right before the lease was acquired
        if (!await db.Videos.AnyAsync(v => v.Id == video.Id, cancellationToken))
        {
            logger.LogWarning("Source video {VideoId} for splice job {JobId} was deleted before splicing started, skipping", video.Id, jobId);
            return;
        }

        if (job.Status is SpliceJobStatus.Ready or SpliceJobStatus.Failed)
        {
            logger.LogInformation("Splice job {JobId} is already {Status}, skipping", jobId, job.Status);
            return;
        }

        // A job that is already Processing was interrupted by a shutdown, so its partial output gets replaced
        bool resuming = job.Status == SpliceJobStatus.Processing;
        job.Status = SpliceJobStatus.Processing;
        await db.SaveChangesAsync(cancellationToken);

        using Activity? activity = DinoSplicerTelemetry.StartWorkerActivity(
            "ProcessSpliceJob",
            DinoSplicerMetrics.SpliceJobType,
            video.Id,
            job.Id
        );
        using IDisposable? logScope = DinoSplicerTelemetry.BeginWorkerLogScope(logger, video.Id, job.Id, activity);

        logger.LogInformation("Started splice job {JobId} for video {VideoId}", job.Id, video.Id);
        metrics.RecordJobStarted(DinoSplicerMetrics.SpliceJobType);
        long startedAt = Stopwatch.GetTimestamp();

        string storageDirectory = Path.GetFullPath(options.StoragePath, environment.ContentRootPath);
        string outputDirectory = GetOutputDirectory(storageDirectory, job.Id);

        try
        {
            string sourcePath = Path.Combine(storageDirectory, video.FileName);

            IReadOnlyList<SpliceSegment> segments = resuming
                ? await splicer.Splice(sourcePath, outputDirectory, job.Mode, job.SegmentValue, overwriteExisting: true, cancellationToken: cancellationToken)
                : await splicer.Splice(sourcePath, outputDirectory, job.Mode, job.SegmentValue, cancellationToken: cancellationToken);

            string baseName = Path.GetFileNameWithoutExtension(video.OriginalFileName);
            foreach (SpliceSegment segment in segments)
            {
                string segmentFileName = Path.GetFileName(segment.FilePath);

                // Added through the DbSet: SpliceOutput sets its own Id, so EF would treat one that is only
                // reachable through job.Outputs as an existing row and update it instead of inserting it
                db.SpliceOutputs.Add(new SpliceOutput
                {
                    SpliceJobId = job.Id,
                    FileName = $"{baseName}_part{segment.Index:D2}{Path.GetExtension(segmentFileName)}",
                    StoragePath = Path.Combine(OutputDirectoryName, job.Id.ToString(), segmentFileName),
                    SegmentIndex = segment.Index,
                    DurationSeconds = segment.DurationSeconds,
                    SizeBytes = segment.SizeBytes,
                });
            }

            job.Status = SpliceJobStatus.Ready;
            activity?.SetStatus(ActivityStatusCode.Ok);
            metrics.RecordJobCompleted(DinoSplicerMetrics.SpliceJobType, Stopwatch.GetElapsedTime(startedAt).TotalSeconds);
            logger.LogInformation("Completed splice job {JobId} for video {VideoId}", job.Id, video.Id);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The job stays Processing so it is resumed on the next startup
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Splicing failed for job {JobId}", jobId);
            DinoSplicerTelemetry.RecordActivityException(activity, ex);
            metrics.RecordJobFailed(DinoSplicerMetrics.SpliceJobType, Stopwatch.GetElapsedTime(startedAt).TotalSeconds);
            job.Status = SpliceJobStatus.Failed;
            job.ErrorMessage = ex is MediaProcessingException ? ex.Message : "The video could not be spliced.";

            await fileSystem.DeleteDirectoryRecursiveAsync(outputDirectory, CancellationToken.None);
            metrics.RecordCleanupDeletion(DinoSplicerMetrics.FailedJobCleanupReason);
        }

        await db.SaveChangesAsync(CancellationToken.None);
    }
}
