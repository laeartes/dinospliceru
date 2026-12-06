namespace DinoSplicer.Api.Services;

public interface IStartupJobRecoveryService
{
    /// <summary>
    /// Marks orphaned queued or processing videos and jobs as Failed and cleans up partial output directories.
    /// </summary>
    Task<int> RecoverInterruptedJobsAsync(CancellationToken cancellationToken = default);
}
