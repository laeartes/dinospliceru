using DinoSplicer.Api.Data;
using DinoSplicer.Api.Models;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace DinoSplicer.Api.Services;

/// <summary>
/// Recovers orphaned jobs left in queued or processing states after an unexpected server restart.
/// </summary>
public class StartupJobRecoveryService(
    AppDbContext db,
    IFileSystem fileSystem,
    IOptions<VideoUploadOptions> uploadOptions,
    IWebHostEnvironment environment,
    ILogger<StartupJobRecoveryService> logger
) : IStartupJobRecoveryService
{
    public const string InterruptedErrorMessage = "Processing was interrupted by a server restart. Please retry.";

    public async Task<int> RecoverInterruptedJobsAsync(CancellationToken cancellationToken = default)
    {
        List<Video> videos = await db.Videos
            .Where(v => v.Status == VideoStatus.Uploaded || v.Status == VideoStatus.Processing)
            .ToListAsync(cancellationToken);

        List<CutJob> cutJobs = await db.CutJobs
            .Where(j => j.Status == CutJobStatus.Pending || j.Status == CutJobStatus.Processing)
            .ToListAsync(cancellationToken);

        List<CompressionJob> compressionJobs = await db.CompressionJobs
            .Where(j => j.Status == CompressionJobStatus.Pending || j.Status == CompressionJobStatus.Processing)
            .ToListAsync(cancellationToken);

        List<SpliceJob> spliceJobs = await db.SpliceJobs
            .Where(j => j.Status == SpliceJobStatus.Pending || j.Status == SpliceJobStatus.Processing)
            .ToListAsync(cancellationToken);

        int totalCount = videos.Count + cutJobs.Count + compressionJobs.Count + spliceJobs.Count;
        if (totalCount == 0)
        {
            logger.LogInformation("Startup recovery found no interrupted jobs.");
            return 0;
        }

        foreach (Video video in videos)
        {
            video.Status = VideoStatus.Failed;
        }

        foreach (CutJob job in cutJobs)
        {
            job.Status = CutJobStatus.Failed;
            job.ErrorMessage = InterruptedErrorMessage;
        }

        foreach (CompressionJob job in compressionJobs)
        {
            job.Status = CompressionJobStatus.Failed;
            job.ErrorMessage = InterruptedErrorMessage;
        }

        foreach (SpliceJob job in spliceJobs)
        {
            job.Status = SpliceJobStatus.Failed;
            job.ErrorMessage = InterruptedErrorMessage;
        }

        await db.SaveChangesAsync(cancellationToken);

        string storageDirectory = Path.GetFullPath(uploadOptions.Value.StoragePath, environment.ContentRootPath);
        IEnumerable<string> outputDirectories = cutJobs.Select(j => CutJob.GetOutputDirectory(storageDirectory, j.Id))
            .Concat(compressionJobs.Select(j => CompressionJob.GetOutputDirectory(storageDirectory, j.Id)))
            .Concat(spliceJobs.Select(j => SpliceProcessingWorker.GetOutputDirectory(storageDirectory, j.Id)));

        foreach (string directory in outputDirectories)
        {
            try
            {
                await fileSystem.DeleteDirectoryRecursiveAsync(directory, cancellationToken);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning(ex, "Startup recovery could not clean up partial output directory '{Directory}'.", directory);
            }
        }

        logger.LogWarning(
            "Startup recovery marked {TotalCount} interrupted job(s) as Failed ({VideoCount} video(s), {CutJobCount} cut job(s), {CompressionJobCount} compression job(s), {SpliceJobCount} splice job(s)).",
            totalCount,
            videos.Count,
            cutJobs.Count,
            compressionJobs.Count,
            spliceJobs.Count
        );

        return totalCount;
    }
}
