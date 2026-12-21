using System.Diagnostics.Metrics;

namespace DinoSplicer.Api.Observability;

public sealed class DinoSplicerMetrics : IDisposable
{
    public const string MeterName = "DinoSplicer.Metrics";

    public const string JobTypeTag = "job_type";
    public const string OutcomeTag = "outcome";
    public const string ReasonTag = "reason";

    public const string MetadataJobType = "metadata";
    public const string CutJobType = "cut";
    public const string CompressionJobType = "compression";
    public const string SpliceJobType = "splice";

    public const string CompletedOutcome = "completed";
    public const string FailedOutcome = "failed";

    public const string UserDeleteReason = "user_delete";
    public const string FailedJobCleanupReason = "failed_job_cleanup";
    public const string ExpiredReason = "expired";

    private readonly Meter _meter;
    private readonly Counter<long> _jobsStarted;
    private readonly Counter<long> _jobsCompleted;
    private readonly Counter<long> _jobsFailed;
    private readonly Histogram<double> _jobDurationSeconds;
    private readonly Histogram<long> _uploadSizeBytes;
    private readonly Counter<long> _cleanupDeletions;

    public DinoSplicerMetrics(IMeterFactory meterFactory)
    {
        _meter = meterFactory.Create(MeterName);

        _jobsStarted = _meter.CreateCounter<long>(
            name: "dinosplicer.jobs.started",
            unit: "{job}",
            description: "Total number of background FFmpeg jobs started."
        );

        _jobsCompleted = _meter.CreateCounter<long>(
            name: "dinosplicer.jobs.completed",
            unit: "{job}",
            description: "Total number of background FFmpeg jobs completed successfully."
        );

        _jobsFailed = _meter.CreateCounter<long>(
            name: "dinosplicer.jobs.failed",
            unit: "{job}",
            description: "Total number of background FFmpeg jobs that failed."
        );

        _jobDurationSeconds = _meter.CreateHistogram<double>(
            name: "dinosplicer.jobs.duration",
            unit: "s",
            description: "Duration of background FFmpeg job execution in seconds."
        );

        _uploadSizeBytes = _meter.CreateHistogram<long>(
            name: "dinosplicer.upload.size",
            unit: "By",
            description: "Size of uploaded video files in bytes."
        );

        _cleanupDeletions = _meter.CreateCounter<long>(
            name: "dinosplicer.cleanup.deletions",
            unit: "{deletion}",
            description: "Total number of videos or partial outputs deleted during cleanup."
        );
    }

    public void RecordJobStarted(string jobType)
    {
        _jobsStarted.Add(1, new KeyValuePair<string, object?>(JobTypeTag, jobType));
    }

    public void RecordJobCompleted(string jobType, double durationSeconds)
    {
        _jobsCompleted.Add(1, new KeyValuePair<string, object?>(JobTypeTag, jobType));
        _jobDurationSeconds.Record(
            durationSeconds,
            new KeyValuePair<string, object?>(JobTypeTag, jobType),
            new KeyValuePair<string, object?>(OutcomeTag, CompletedOutcome)
        );
    }

    public void RecordJobFailed(string jobType, double durationSeconds)
    {
        _jobsFailed.Add(1, new KeyValuePair<string, object?>(JobTypeTag, jobType));
        _jobDurationSeconds.Record(
            durationSeconds,
            new KeyValuePair<string, object?>(JobTypeTag, jobType),
            new KeyValuePair<string, object?>(OutcomeTag, FailedOutcome)
        );
    }

    public void RecordUploadSize(long sizeBytes)
    {
        _uploadSizeBytes.Record(sizeBytes);
    }

    public void RecordCleanupDeletion(string reason, long count = 1)
    {
        _cleanupDeletions.Add(count, new KeyValuePair<string, object?>(ReasonTag, reason));
    }

    public void Dispose()
    {
        _meter.Dispose();
    }
}
