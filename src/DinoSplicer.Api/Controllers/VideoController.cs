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
    IVideoDeletionService deletionService,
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
        DateTime now = DateTime.UtcNow;
        Guid sessionId = sessionContext.SessionId;

        // Only the owning session may delete, and to the user an expired video is already gone
        bool ownsVideo = await db.Videos
            .AnyAsync(v => v.Id == id && v.SessionId == sessionId && v.ExpiresAt > now, cancellationToken);
        if (!ownsVideo)
        {
            throw CreateVideoNotFoundException(id);
        }

        VideoDeletionResult result = await deletionService.DeleteAsync(id, cancellationToken);

        return result switch
        {
            VideoDeletionResult.Deleted => NoContent(),
            VideoDeletionResult.NotFound => throw CreateVideoNotFoundException(id),
            VideoDeletionResult.InUse => throw new ResourceConflictException(
                "The video is currently in use and cannot be deleted. Try again shortly.",
                ApiErrorCodes.VideoProcessing),
            VideoDeletionResult.VideoProcessing => throw new ResourceConflictException(
                "The video cannot be deleted while it is being processed. Try again once processing has finished.",
                ApiErrorCodes.VideoProcessing),
            VideoDeletionResult.Splicing => throw new ResourceConflictException(
                "The video cannot be deleted while it is being spliced. Try again once splicing has finished.",
                ApiErrorCodes.VideoSplicing),
            VideoDeletionResult.Cutting => throw new ResourceConflictException(
                "The video cannot be deleted while it is being cut. Try again once cutting has finished.",
                ApiErrorCodes.VideoCutting),
            VideoDeletionResult.Compressing => throw new ResourceConflictException(
                "The video cannot be deleted while it is being compressed. Try again once compression has finished.",
                ApiErrorCodes.VideoCompressing),
            _ => throw new InvalidOperationException($"Unexpected video deletion result '{result}'."),
        };
    }

    private static ResourceNotFoundException CreateVideoNotFoundException(Guid id)
    {
        return new ResourceNotFoundException(
            $"No video with id '{id}' exists.",
            ApiErrorCodes.VideoNotFound
        );
    }
}
