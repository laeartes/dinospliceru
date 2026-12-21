namespace DinoSplicer.Api.Services;

public interface IVideoDeletionService
{
    Task<VideoDeletionResult> DeleteAsync(Guid videoId, CancellationToken cancellationToken = default);
}
