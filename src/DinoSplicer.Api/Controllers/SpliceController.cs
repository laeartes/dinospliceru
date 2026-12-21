using DinoSplicer.Api.Data;
using DinoSplicer.Api.Exceptions;
using DinoSplicer.Api.Models;
using DinoSplicer.Api.Services;

using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace DinoSplicer.Api.Controllers;

[ApiController]
[Route("api/videos/{id:guid}/splice")]
public class SpliceController(
    AppDbContext db,
    IBackgroundJobQueue<SpliceJob> spliceQueue,
    ISpliceRequestValidator validator,
    IVideoAccessCoordinator accessCoordinator,
    ISessionContext sessionContext
) : ApiControllerBase
{
    [HttpPost]
    public async Task<IActionResult> CreateSplice(Guid id, SpliceRequest request, CancellationToken cancellationToken)
    {
        using IDisposable? lease = accessCoordinator.TryAcquireProcessingLease(id);
        if (lease is null)
        {
            throw new ResourceConflictException(
                "The video is currently being deleted and cannot be spliced.",
                ApiErrorCodes.VideoProcessing
            );
        }

        DateTime now = DateTime.UtcNow;
        Guid sessionId = sessionContext.SessionId;

        Video video = await db.Videos
            .AsNoTracking()
            .FirstOrDefaultAsync(v => v.Id == id && v.SessionId == sessionId && v.ExpiresAt > now, cancellationToken)
            ?? throw new ResourceNotFoundException($"No video with id '{id}' exists.", ApiErrorCodes.VideoNotFound);

        if (video.Status != VideoStatus.Ready)
        {
            throw new ResourceConflictException(
                $"The video is {video.Status}; it must be Ready before it can be spliced.",
                ApiErrorCodes.VideoNotReady
            );
        }

        string? valueError = validator.Validate(request.Mode, request.Value, video);
        if (valueError is not null)
        {
            throw new DomainValidationException(valueError, ApiErrorCodes.InvalidSpliceValue);
        }

        SpliceJob job = new()
        {
            SourceVideoId = video.Id,
            Mode = request.Mode,
            SegmentValue = request.Value,
        };
        db.SpliceJobs.Add(job);
        await db.SaveChangesAsync(cancellationToken);

        await spliceQueue.EnqueueAsync(job.Id, CancellationToken.None);

        return Accepted(SpliceJobResponse.FromJob(job));
    }
}
