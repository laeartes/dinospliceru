namespace DinoSplicer.Api.Models;

public record VideoResponse(
    Guid Id,
    string FileName,
    string ContentType,
    long SizeBytes,
    double? DurationSeconds,
    Resolution? Resolution,
    string? Codec,
    string Status,
    DateTime CreatedAt,
    DateTime? ExpiresAt = null
)
{
    // FileName is the user's original name, matching VideoUploadResponse.
    // The generated on-disk name stays internal.
    public static VideoResponse FromVideo(Video video)
    {
        return new VideoResponse(
            video.Id,
            video.OriginalFileName,
            video.ContentType,
            video.SizeBytes,
            video.DurationSeconds,
            video.Resolution,
            video.Codec,
            video.Status.ToString(),
            video.CreatedAt,
            video.ExpiresAt
        );
    }
}
