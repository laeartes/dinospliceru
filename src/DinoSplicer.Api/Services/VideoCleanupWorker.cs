using DinoSplicer.Api.Data;
using DinoSplicer.Api.Models;
using DinoSplicer.Api.Observability;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace DinoSplicer.Api.Services;

public class VideoCleanupWorker(
    IServiceScopeFactory scopeFactory,
    IOptions<VideoRetentionOptions> retentionOptions,
    DinoSplicerMetrics metrics,
    ILogger<VideoCleanupWorker> logger
) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using PeriodicTimer timer = new(retentionOptions.Value.CleanupInterval);

        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    await CleanupExpiredVideosAsync(stoppingToken);
                }
                catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                {
                    logger.LogError(ex, "Expired video cleanup failed");
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // App is shutting down
        }
    }

    public async Task<int> CleanupExpiredVideosAsync(CancellationToken cancellationToken)
    {
        List<Guid> expiredVideoIds = await FindDeletableExpiredVideoIdsAsync(cancellationToken);

        int deletedCount = 0;
        foreach (Guid videoId in expiredVideoIds)
        {
            try
            {
                using IServiceScope scope = scopeFactory.CreateScope();
                IVideoDeletionService deletionService = scope.ServiceProvider.GetRequiredService<IVideoDeletionService>();

                VideoDeletionResult result = await deletionService.DeleteAsync(videoId, cancellationToken);
                if (result == VideoDeletionResult.Deleted)
                {
                    deletedCount++;
                    metrics.RecordCleanupDeletion(DinoSplicerMetrics.ExpiredReason);
                }
                else
                {
                    logger.LogInformation("Skipped expired video {VideoId}: {Result}", videoId, result);
                }
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Could not delete expired video {VideoId}", videoId);
            }
        }

        if (deletedCount > 0)
        {
            logger.LogInformation("Deleted {Count} expired video(s)", deletedCount);
        }

        return deletedCount;
    }

    private async Task<List<Guid>> FindDeletableExpiredVideoIdsAsync(CancellationToken cancellationToken)
    {
        using IServiceScope scope = scopeFactory.CreateScope();
        AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        DateTime now = DateTime.UtcNow;

        return await db.Videos
            .AsNoTracking()
            .Where(v => v.ExpiresAt <= now)
            .Where(v => v.Status != VideoStatus.Uploaded && v.Status != VideoStatus.Processing)
            .Where(v => !db.SpliceJobs.Any(j => j.SourceVideoId == v.Id
                && (j.Status == SpliceJobStatus.Pending || j.Status == SpliceJobStatus.Processing)))
            .Where(v => !db.CutJobs.Any(j => j.SourceVideoId == v.Id
                && (j.Status == CutJobStatus.Pending || j.Status == CutJobStatus.Processing)))
            .Where(v => !db.CompressionJobs.Any(j => j.SourceVideoId == v.Id
                && (j.Status == CompressionJobStatus.Pending || j.Status == CompressionJobStatus.Processing)))
            .Select(v => v.Id)
            .ToListAsync(cancellationToken);
    }
}
