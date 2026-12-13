using System.Net.Mime;

using DinoSplicer.Api.Data;
using DinoSplicer.Api.Exceptions;
using DinoSplicer.Api.Extensions;
using DinoSplicer.Api.Models;
using DinoSplicer.Api.Observability;
using DinoSplicer.Api.Services;

using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace DinoSplicer.Api.Controllers;

[ApiController]
[Route("api/videos")]
public class VideoController(
    AppDbContext db,
    IOptions<VideoUploadOptions> uploadOptions,
    IOptions<VideoRetentionOptions> retentionOptions,
    IWebHostEnvironment environment,
    IBackgroundJobQueue<Video> processingQueue,
    IVideoAccessCoordinator accessCoordinator,
    IFileSystem fileSystem,
    ISessionContext sessionContext,
    IContentTypeProvider contentTypeProvider,
    IVideoMetadataExtractor metadataExtractor,
    DinoSplicerMetrics metrics,
    ILogger<VideoController> logger
) : ApiControllerBase

{
    private readonly VideoUploadOptions _options = uploadOptions.Value;

    [HttpPost]
    [Consumes("multipart/form-data")]
    public async Task<IActionResult> Upload(CancellationToken cancellationToken)
    {
        IFormCollection form;
        try
        {
            form = await Request.ReadFormAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is InvalidDataException or BadHttpRequestException)
        {
            int limitStatusCode = ex is BadHttpRequestException badRequest
                ? badRequest.StatusCode
                : StatusCodes.Status413PayloadTooLarge;

            string limitCode = limitStatusCode == StatusCodes.Status413PayloadTooLarge
                ? ApiErrorCodes.FileTooLarge
                : ApiErrorCodes.InvalidUpload;

            return ApiErrorResult(
                limitStatusCode,
                $"The request is too large or malformed. Maximum file size is {_options.MaxFileSizeBytes} bytes.",
                limitCode
            );
        }

        if (form.Files.Count != 1)
        {
            throw new DomainValidationException(
                $"Exactly one file must be uploaded per request, but {form.Files.Count} were received.",
                ApiErrorCodes.InvalidFileCount
            );
        }

        IFormFile file = form.Files[0];

        if (!file.IsValidVideoFile(
                _options.AllowedExtensions,
                _options.AllowedContentTypes,
                _options.MaxFileSizeBytes,
                out VideoFileError reason,
                out string? error
        ))

        {
            int statusCode = reason switch
            {
                VideoFileError.TooLarge => StatusCodes.Status413PayloadTooLarge,
                VideoFileError.ExtensionNotAllowed or VideoFileError.ContentTypeNotAllowed => StatusCodes.Status415UnsupportedMediaType,
                _ => StatusCodes.Status400BadRequest,
            };

            return ApiErrorResult(statusCode, error, ApiErrorCodes.ForVideoFileError(reason));
        }

        string storageDirectory = Path.GetFullPath(_options.StoragePath, environment.ContentRootPath);
        await fileSystem.CreateDirectoryIfNotExistsAsync(storageDirectory, cancellationToken);

        DateTime now = DateTime.UtcNow;
        Video video = new()
        {
            SessionId = sessionContext.SessionId,
            OriginalFileName = Path.GetFileName(file.FileName),
            ContentType = file.ContentType,
            SizeBytes = file.Length,
            Status = VideoStatus.Uploaded,
            CreatedAt = now,
            ExpiresAt = now.Add(retentionOptions.Value.RetentionPeriod),
        };
        video.FileName = $"{video.Id}{Path.GetExtension(file.FileName).ToLowerInvariant()}";
        string fullPath = Path.Combine(storageDirectory, video.FileName);

        try
        {
            await using (Stream source = file.OpenReadStream())
            await using (FileStream destination = new(
                fullPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, bufferSize: 81920, useAsync: true
            ))

            {
                await source.CopyToAsync(destination, cancellationToken);
            }

            db.Videos.Add(video);
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is Microsoft.EntityFrameworkCore.DbUpdateException
                                or Npgsql.NpgsqlException
                                or System.Net.Sockets.SocketException
                                or System.IO.IOException)
        {
            await fileSystem.DeleteFileIfExistsAsync(fullPath, CancellationToken.None);
            return ApiErrorResult(
                StatusCodes.Status500InternalServerError,
                "Couldn't connect to database or save video record. Please ensure the database is running and migrations are applied.",
                ApiErrorCodes.DatabaseError
            );
        }
        catch
        {
            await fileSystem.DeleteFileIfExistsAsync(fullPath, CancellationToken.None);
            throw;
        }

        metrics.RecordUploadSize(video.SizeBytes);

        await processingQueue.EnqueueAsync(video.Id, CancellationToken.None);

        VideoUploadResponse response = new(video.Id, video.OriginalFileName, video.SizeBytes, video.Status.ToString());
        return Created($"/api/videos/{video.Id}", response);
    }

    [HttpPost("from-job")]
    public async Task<ActionResult<VideoResponse>> PromoteFromJob(
        [FromBody] PromoteJobOutputRequest request,
        CancellationToken cancellationToken
    )
    {
        if (request.Id == Guid.Empty)
        {
            throw new DomainValidationException(
                "A valid job or output id must be provided.",
                ApiErrorCodes.ValidationFailed
            );
        }

        DateTime now = DateTime.UtcNow;
        Guid sessionId = sessionContext.SessionId;
        PromotedJobSource source = await ResolvePromotedJobSourceAsync(request, sessionId, now, cancellationToken);

        string storageDirectory = Path.GetFullPath(_options.StoragePath, environment.ContentRootPath);
        string sourceFullPath = Path.Combine(storageDirectory, source.RelativeStoragePath);
        if (!await fileSystem.FileExistsAsync(sourceFullPath, cancellationToken))
        {
            throw new ResourceNotFoundException(
                "The output file for this job no longer exists on the server.",
                source.MissingFileErrorCode
            );
        }

        await fileSystem.CreateDirectoryIfNotExistsAsync(storageDirectory, cancellationToken);

        if (!contentTypeProvider.TryGetContentType(source.OriginalFileName, out string? contentType))
        {
            contentType = MediaTypeNames.Application.Octet;
        }

        Video video = new()
        {
            SessionId = sessionId,
            OriginalFileName = source.OriginalFileName,
            ContentType = contentType,
            Status = VideoStatus.Ready,
            CreatedAt = now,
            ExpiresAt = now.Add(Video.RetentionPeriod),
        };
        video.FileName = $"{video.Id}{Path.GetExtension(source.OriginalFileName).ToLowerInvariant()}";
        string destinationPath = Path.Combine(storageDirectory, video.FileName);

        try
        {
            await fileSystem.CopyFileAsync(sourceFullPath, destinationPath, cancellationToken);
            video.SizeBytes = await fileSystem.GetFileLengthAsync(destinationPath, cancellationToken);

            await PopulatePromotedMetadataAsync(video, destinationPath, source, cancellationToken);

            db.Videos.Add(video);
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is Microsoft.EntityFrameworkCore.DbUpdateException
                                or Npgsql.NpgsqlException
                                or System.Net.Sockets.SocketException
                                or System.IO.IOException)
        {
            await fileSystem.DeleteFileIfExistsAsync(destinationPath, CancellationToken.None);
            return ApiErrorResult(
                StatusCodes.Status500InternalServerError,
                "Couldn't save the promoted video record. Please try again shortly.",
                ApiErrorCodes.DatabaseError
            );
        }
        catch
        {
            await fileSystem.DeleteFileIfExistsAsync(destinationPath, CancellationToken.None);
            throw;
        }

        return Created($"/api/videos/{video.Id}", VideoResponse.FromVideo(video));
    }

    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<VideoResponse>>> List(CancellationToken cancellationToken)
    {
        DateTime now = DateTime.UtcNow;
        Guid sessionId = sessionContext.SessionId;

        List<Video> videos = await db.Videos
            .AsNoTracking()
            .Where(v => v.SessionId == sessionId && v.ExpiresAt > now)
            .OrderByDescending(v => v.CreatedAt)
            .ToListAsync(cancellationToken);

        return videos.Select(VideoResponse.FromVideo).ToList();
    }

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<VideoResponse>> GetById(Guid id, CancellationToken cancellationToken)
    {
        DateTime now = DateTime.UtcNow;
        Guid sessionId = sessionContext.SessionId;

        Video video = await db.Videos
            .AsNoTracking()
            .FirstOrDefaultAsync(v => v.Id == id && v.SessionId == sessionId && v.ExpiresAt > now, cancellationToken)
            ?? throw CreateVideoNotFoundException(id);

        return VideoResponse.FromVideo(video);
    }

    [HttpGet("{id:guid}/stream")]
    public async Task<IActionResult> Stream(Guid id, CancellationToken cancellationToken)
    {
        DateTime now = DateTime.UtcNow;
        Guid sessionId = sessionContext.SessionId;

        Video video = await db.Videos
            .AsNoTracking()
            .FirstOrDefaultAsync(v => v.Id == id && v.SessionId == sessionId && v.ExpiresAt > now, cancellationToken)
            ?? throw CreateVideoNotFoundException(id);

        if (video.Status != VideoStatus.Ready)
        {
            throw new ResourceConflictException(
                $"The video is {video.Status}; it must be Ready before it can be previewed.",
                ApiErrorCodes.VideoNotReady
            );
        }

        string storageDirectory = Path.GetFullPath(_options.StoragePath, environment.ContentRootPath);
        string fullPath = Path.Combine(storageDirectory, video.FileName);
        if (!await fileSystem.FileExistsAsync(fullPath, cancellationToken))
        {
            throw CreateVideoNotFoundException(id);
        }

        string contentType = string.IsNullOrWhiteSpace(video.ContentType)
            ? "application/octet-stream"
            : video.ContentType;

        return PhysicalFile(fullPath, contentType, enableRangeProcessing: true);
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
    {
        if (!accessCoordinator.TryAcquireDelete(id))
        {
            throw new ResourceConflictException(
                "The video is currently in use and cannot be deleted. Try again shortly.",
                ApiErrorCodes.VideoProcessing
            );
        }

        try
        {
            DateTime now = DateTime.UtcNow;
            Guid sessionId = sessionContext.SessionId;

            Video video = await db.Videos
                .FirstOrDefaultAsync(v => v.Id == id && v.SessionId == sessionId && v.ExpiresAt > now, cancellationToken)
                ?? throw CreateVideoNotFoundException(id);

            // FFmpeg may have the file open while processing, so deleting now could fail or break the job
            if (video.Status == VideoStatus.Processing)
            {
                throw new ResourceConflictException(
                    "The video cannot be deleted while it is being processed. Try again once processing has finished.",
                    ApiErrorCodes.VideoProcessing
                );
            }

            List<SpliceJob> spliceJobs = await db.SpliceJobs
                .Where(j => j.SourceVideoId == id)
                .ToListAsync(cancellationToken);

            // Same reason as above: FFmpeg reads the video while splicing it
            if (spliceJobs.Any(j => j.Status == SpliceJobStatus.Processing))
            {
                throw new ResourceConflictException(
                    "The video cannot be deleted while it is being spliced. Try again once splicing has finished.",
                    ApiErrorCodes.VideoSplicing
                );
            }

            List<CutJob> cutJobs = await db.CutJobs
                .AsNoTracking()
                .Where(j => j.SourceVideoId == id)
                .ToListAsync(cancellationToken);

            if (cutJobs.Any(j => j.Status == CutJobStatus.Processing))
            {
                throw new ResourceConflictException(
                    "The video cannot be deleted while it is being cut. Try again once cutting has finished.",
                    ApiErrorCodes.VideoCutting
                );
            }

            List<CompressionJob> compressionJobs = await db.CompressionJobs
                .AsNoTracking()
                .Where(j => j.SourceVideoId == id)
                .ToListAsync(cancellationToken);

            if (compressionJobs.Any(j => j.Status == CompressionJobStatus.Processing))
            {
                throw new ResourceConflictException(
                    "The video cannot be deleted while it is being compressed. Try again once compression has finished.",
                    ApiErrorCodes.VideoCompressing
                );
            }

            // Remove the DB row first: if the file delete then fails we are left with an orphan file,
            // which is harmless, instead of a row pointing at a file that no longer exists
            db.Videos.Remove(video);
            await db.SaveChangesAsync(cancellationToken);

            // Same path as built in Upload, keep the two in sync
            string storageDirectory = Path.GetFullPath(_options.StoragePath, environment.ContentRootPath);
            string fullPath = Path.Combine(storageDirectory, video.FileName);

            await fileSystem.DeleteFileIfExistsAsync(fullPath, CancellationToken.None);

            // The database deletes the splice jobs together with the video, their segment files are removed here
            foreach (SpliceJob job in spliceJobs)
            {
                string outputDirectory = SpliceProcessingWorker.GetOutputDirectory(storageDirectory, job.Id);
                await fileSystem.DeleteDirectoryRecursiveAsync(outputDirectory, CancellationToken.None);
            }

            foreach (CutJob job in cutJobs)
            {
                string outputDirectory = CutJob.GetOutputDirectory(storageDirectory, job.Id);
                await fileSystem.DeleteDirectoryRecursiveAsync(outputDirectory, CancellationToken.None);
            }

            foreach (CompressionJob job in compressionJobs)
            {
                string outputDirectory = CompressionJob.GetOutputDirectory(storageDirectory, job.Id);
                await fileSystem.DeleteDirectoryRecursiveAsync(outputDirectory, CancellationToken.None);
            }

            metrics.RecordCleanupDeletion(DinoSplicerMetrics.UserDeleteReason);

            return NoContent();
        }
        finally
        {
            accessCoordinator.CompleteDelete(id);
        }
    }

    private async Task<PromotedJobSource> ResolvePromotedJobSourceAsync(
        PromoteJobOutputRequest request,
        Guid sessionId,
        DateTime now,
        CancellationToken cancellationToken
    )
    {
        string normalizedType = request.JobType.Trim().ToLowerInvariant();
        return normalizedType switch
        {
            "cut" => await ResolveCutSourceAsync(request.Id, sessionId, now, cancellationToken),
            "compression" => await ResolveCompressionSourceAsync(request.Id, sessionId, now, cancellationToken),
            "splice" => await ResolveSpliceSourceAsync(request.Id, sessionId, now, cancellationToken),
            _ => throw new DomainValidationException(
                $"Unsupported job type '{request.JobType}'. Allowed values: cut, compression, splice.",
                ApiErrorCodes.InvalidJobType
            ),
        };
    }

    private async Task<PromotedJobSource> ResolveCutSourceAsync(
        Guid jobId,
        Guid sessionId,
        DateTime now,
        CancellationToken cancellationToken
    )
    {
        CutJob job = await db.CutJobs
            .AsNoTracking()
            .Include(j => j.SourceVideo)
            .FirstOrDefaultAsync(
                j => j.Id == jobId && j.SourceVideo != null && j.SourceVideo.SessionId == sessionId && j.SourceVideo.ExpiresAt > now,
                cancellationToken
            )
            ?? throw new ResourceNotFoundException($"No cut job with id '{jobId}' exists.", ApiErrorCodes.CutJobNotFound);

        if (job.Status != CutJobStatus.Ready)
        {
            throw new ResourceConflictException(
                $"The cut job is {job.Status}; it must be Ready before its output can be used in the workspace.",
                ApiErrorCodes.CutJobNotReady
            );
        }

        if (string.IsNullOrWhiteSpace(job.OutputStoragePath) || string.IsNullOrWhiteSpace(job.OutputFileName))
        {
            throw new ResourceNotFoundException(
                "The file for this cut job no longer exists on the server.",
                ApiErrorCodes.CutOutputFileMissing
            );
        }

        return new PromotedJobSource(
            job.OutputStoragePath,
            job.OutputFileName,
            job.OutputDurationSeconds,
            job.SourceVideo!.Resolution,
            job.SourceVideo.Codec,
            ApiErrorCodes.CutOutputFileMissing
        );
    }

    private async Task<PromotedJobSource> ResolveCompressionSourceAsync(
        Guid jobId,
        Guid sessionId,
        DateTime now,
        CancellationToken cancellationToken
    )
    {
        CompressionJob job = await db.CompressionJobs
            .AsNoTracking()
            .Include(j => j.SourceVideo)
            .FirstOrDefaultAsync(
                j => j.Id == jobId && j.SourceVideo != null && j.SourceVideo.SessionId == sessionId && j.SourceVideo.ExpiresAt > now,
                cancellationToken
            )
            ?? throw new ResourceNotFoundException($"No compression job with id '{jobId}' exists.", ApiErrorCodes.CompressionJobNotFound);

        if (job.Status != CompressionJobStatus.Ready)
        {
            throw new ResourceConflictException(
                $"The compression job is {job.Status}; it must be Ready before its output can be used in the workspace.",
                ApiErrorCodes.CompressionJobNotReady
            );
        }

        if (string.IsNullOrWhiteSpace(job.OutputStoragePath) || string.IsNullOrWhiteSpace(job.OutputFileName))
        {
            throw new ResourceNotFoundException(
                "The file for this compression job no longer exists on the server.",
                ApiErrorCodes.CompressionOutputFileMissing
            );
        }

        Resolution? fallbackResolution = job.TargetWidth.HasValue && job.TargetHeight.HasValue
            ? new Resolution(job.TargetWidth.Value, job.TargetHeight.Value)
            : job.SourceVideo!.Resolution;

        return new PromotedJobSource(
            job.OutputStoragePath,
            job.OutputFileName,
            job.OutputDurationSeconds,
            fallbackResolution,
            job.VideoCodec.ToString().ToLowerInvariant(),
            ApiErrorCodes.CompressionOutputFileMissing
        );
    }

    private async Task<PromotedJobSource> ResolveSpliceSourceAsync(
        Guid outputId,
        Guid sessionId,
        DateTime now,
        CancellationToken cancellationToken
    )
    {
        SpliceOutput output = await db.SpliceOutputs
            .AsNoTracking()
            .Include(o => o.SpliceJob)
            .ThenInclude(j => j!.SourceVideo)
            .FirstOrDefaultAsync(
                o => o.Id == outputId
                    && o.SpliceJob != null
                    && o.SpliceJob.SourceVideo != null
                    && o.SpliceJob.SourceVideo.SessionId == sessionId
                    && o.SpliceJob.SourceVideo.ExpiresAt > now,
                cancellationToken
            )
            ?? throw new ResourceNotFoundException($"No splice output with id '{outputId}' exists.", ApiErrorCodes.SpliceOutputNotFound);

        if (output.SpliceJob!.Status != SpliceJobStatus.Ready)
        {
            throw new ResourceConflictException(
                $"The splice job is {output.SpliceJob.Status}; it must be Ready before its outputs can be used in the workspace.",
                ApiErrorCodes.SpliceJobNotReady
            );
        }

        if (string.IsNullOrWhiteSpace(output.StoragePath) || string.IsNullOrWhiteSpace(output.FileName))
        {
            throw new ResourceNotFoundException(
                "The file for this splice output no longer exists on the server.",
                ApiErrorCodes.SpliceOutputFileMissing
            );
        }

        return new PromotedJobSource(
            output.StoragePath,
            output.FileName,
            output.DurationSeconds,
            output.SpliceJob.SourceVideo!.Resolution,
            output.SpliceJob.SourceVideo.Codec,
            ApiErrorCodes.SpliceOutputFileMissing
        );
    }

    private async Task PopulatePromotedMetadataAsync(
        Video video,
        string destinationPath,
        PromotedJobSource source,
        CancellationToken cancellationToken
    )
    {
        try
        {
            VideoMetadata metadata = await metadataExtractor.ExtractMetadata(
                filePath: destinationPath,
                extractCodec: true,
                timeout: TimeSpan.FromSeconds(_options.MetadataTimeoutSeconds),
                cancellationToken: cancellationToken
            );

            video.DurationSeconds = metadata.Duration.TotalSeconds;
            video.Resolution = metadata.Resolution;
            video.Codec = metadata.Codec;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Inline metadata extraction failed for promoted video {VideoId}; using job metadata fallback", video.Id);
            video.DurationSeconds = source.FallbackDurationSeconds;
            video.Resolution = source.FallbackResolution;
            video.Codec = source.FallbackCodec;
        }
    }

    private static ResourceNotFoundException CreateVideoNotFoundException(Guid id)
    {
        return new ResourceNotFoundException(
            $"No video with id '{id}' exists.",
            ApiErrorCodes.VideoNotFound
        );
    }

    private sealed record PromotedJobSource(
        string RelativeStoragePath,
        string OriginalFileName,
        double? FallbackDurationSeconds,
        Resolution? FallbackResolution,
        string? FallbackCodec,
        string MissingFileErrorCode
    );
}
