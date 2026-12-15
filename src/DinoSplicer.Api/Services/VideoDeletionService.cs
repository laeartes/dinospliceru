using DinoSplicer.Api.Data;
using DinoSplicer.Api.Models;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace DinoSplicer.Api.Services;

public class VideoDeletionService(
    AppDbContext db,
    IVideoAccessCoordinator accessCoordinator,
    IFileSystem fileSystem,
    IOptions<VideoUploadOptions> uploadOptions,
    IWebHostEnvironment environment
) : IVideoDeletionService
{
    public async Task<VideoDeletionResult> DeleteAsync(Guid videoId, CancellationToken cancellationToken = default)
    {
        if (!accessCoordinator.TryAcquireDelete(videoId))
        {
            return VideoDeletionResult.InUse;
        }

        try
        {
            Video? video = await db.Videos.FirstOrDefaultAsync(v => v.Id == videoId, cancellationToken);
            if (video is null)
            {
                return VideoDeletionResult.NotFound;
            }

            if (video.Status == VideoStatus.Processing)
            {
                return VideoDeletionResult.VideoProcessing;
            }

            List<SpliceJob> spliceJobs = await db.SpliceJobs
                .Where(j => j.SourceVideoId == videoId)
                .ToListAsync(cancellationToken);

            if (spliceJobs.Any(j => j.Status == SpliceJobStatus.Processing))
            {
                return VideoDeletionResult.Splicing;
            }

            List<CutJob> cutJobs = await db.CutJobs
                .AsNoTracking()
                .Where(j => j.SourceVideoId == videoId)
                .ToListAsync(cancellationToken);

            if (cutJobs.Any(j => j.Status == CutJobStatus.Processing))
            {
                return VideoDeletionResult.Cutting;
            }

            List<CompressionJob> compressionJobs = await db.CompressionJobs
                .AsNoTracking()
                .Where(j => j.SourceVideoId == videoId)
                .ToListAsync(cancellationToken);

            if (compressionJobs.Any(j => j.Status == CompressionJobStatus.Processing))
            {
                return VideoDeletionResult.Compressing;
            }

            db.Videos.Remove(video);
            await db.SaveChangesAsync(cancellationToken);

            string storageDirectory = Path.GetFullPath(uploadOptions.Value.StoragePath, environment.ContentRootPath);

            await fileSystem.DeleteFileIfExistsAsync(Path.Combine(storageDirectory, video.FileName), CancellationToken.None);

            foreach (SpliceJob job in spliceJobs)
            {
                await fileSystem.DeleteDirectoryRecursiveAsync(SpliceProcessingWorker.GetOutputDirectory(storageDirectory, job.Id), CancellationToken.None);
            }

            foreach (CutJob job in cutJobs)
            {
                await fileSystem.DeleteDirectoryRecursiveAsync(CutJob.GetOutputDirectory(storageDirectory, job.Id), CancellationToken.None);
            }

            foreach (CompressionJob job in compressionJobs)
            {
                await fileSystem.DeleteDirectoryRecursiveAsync(CompressionJob.GetOutputDirectory(storageDirectory, job.Id), CancellationToken.None);
            }

            return VideoDeletionResult.Deleted;
        }
        finally
        {
            accessCoordinator.CompleteDelete(videoId);
        }
    }
}
