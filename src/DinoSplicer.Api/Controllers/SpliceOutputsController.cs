using System.Net.Mime;

using DinoSplicer.Api.Data;
using DinoSplicer.Api.Exceptions;
using DinoSplicer.Api.Models;
using DinoSplicer.Api.Services;

using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace DinoSplicer.Api.Controllers;

[ApiController]
[Route("api/splice-outputs")]
public class SpliceOutputsController(
    AppDbContext db,
    IOptions<VideoUploadOptions> uploadOptions,
    IWebHostEnvironment environment,
    IContentTypeProvider contentTypeProvider,
    IFileSystem fileSystem,
    ISessionContext sessionContext
) : ApiControllerBase
{
    private readonly VideoUploadOptions _options = uploadOptions.Value;

    [HttpGet("{id:guid}/download")]
    public async Task<IActionResult> Download(Guid id, CancellationToken cancellationToken)
    {
        DateTime now = DateTime.UtcNow;
        Guid sessionId = sessionContext.SessionId;

        SpliceOutput output = await db.SpliceOutputs
            .AsNoTracking()
            .Include(o => o.SpliceJob)
            .FirstOrDefaultAsync(
                o => o.Id == id
                    && o.SpliceJob != null
                    && o.SpliceJob.SourceVideo != null
                    && o.SpliceJob.SourceVideo.SessionId == sessionId
                    && o.SpliceJob.SourceVideo.ExpiresAt > now,
                cancellationToken
            )
            ?? throw new ResourceNotFoundException(
                $"No splice output with id '{id}' exists.",
                ApiErrorCodes.SpliceOutputNotFound
            );

        SpliceJob job = output.SpliceJob!;
        if (job.Status != SpliceJobStatus.Ready)
        {
            throw new ResourceConflictException(
                $"The splice job is {job.Status}; it must be Ready before its outputs can be downloaded.",
                ApiErrorCodes.SpliceJobNotReady
            );
        }

        string storageDirectory = Path.GetFullPath(_options.StoragePath, environment.ContentRootPath);
        string filePath = Path.Combine(storageDirectory, output.StoragePath);
        if (!await fileSystem.FileExistsAsync(filePath, cancellationToken))
        {
            throw new ResourceNotFoundException(
                "The file for this splice output no longer exists on the server.",
                ApiErrorCodes.SpliceOutputFileMissing
            );
        }

        // Segments keep the source video's extension, so the extension tells the content type
        if (!contentTypeProvider.TryGetContentType(output.FileName, out string? contentType))
        {
            contentType = MediaTypeNames.Application.Octet;
        }

        return PhysicalFile(filePath, contentType, output.FileName, enableRangeProcessing: true);
    }
}
