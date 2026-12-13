using DinoSplicer.Api.Data;
using DinoSplicer.Api.Exceptions;
using DinoSplicer.Api.Extensions;
using DinoSplicer.Api.Models;
using DinoSplicer.Api.Services;

using Microsoft.AspNetCore.Mvc;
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
    ISessionContext sessionContext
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

        await processingQueue.EnqueueAsync(video.Id, CancellationToken.None);

        VideoUploadResponse response = new(video.Id, video.OriginalFileName, video.SizeBytes, video.Status.ToString());
        return Created($"/api/videos/{video.Id}", response);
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

            return NoContent();
        }
        finally
        {
            accessCoordinator.CompleteDelete(id);
        }
    }

    private static ResourceNotFoundException CreateVideoNotFoundException(Guid id)
    {
        return new ResourceNotFoundException(
            $"No video with id '{id}' exists.",
            ApiErrorCodes.VideoNotFound
        );
    }
}
