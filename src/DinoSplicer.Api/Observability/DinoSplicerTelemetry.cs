using System.Diagnostics;

namespace DinoSplicer.Api.Observability;

public static class DinoSplicerTelemetry
{
    public const string WorkerActivitySourceName = "DinoSplicer.Workers";

    public const string JobTypeTag = "job.type";
    public const string JobIdTag = "job.id";
    public const string VideoIdTag = "video.id";

    public static readonly ActivitySource WorkersActivitySource = new(WorkerActivitySourceName);

    public static Activity? StartWorkerActivity(
        string operationName,
        string jobType,
        Guid videoId,
        Guid? jobId = null
    )
    {
        return StartWorkerActivity(WorkersActivitySource, operationName, jobType, videoId, jobId);
    }

    public static Activity? StartWorkerActivity(
        ActivitySource activitySource,
        string operationName,
        string jobType,
        Guid videoId,
        Guid? jobId = null
    )
    {
        Activity? activity = activitySource.StartActivity(operationName, ActivityKind.Internal);
        if (activity is null)
        {
            return null;
        }

        activity.SetTag(JobTypeTag, jobType);
        activity.SetTag(VideoIdTag, videoId.ToString("D"));
        if (jobId.HasValue)
        {
            activity.SetTag(JobIdTag, jobId.Value.ToString("D"));
        }

        return activity;
    }

    public static IDisposable? BeginWorkerLogScope(
        ILogger logger,
        Guid videoId,
        Guid jobId,
        Activity? activity
    )
    {
        Dictionary<string, object?> scopeState = new(StringComparer.Ordinal)
        {
            ["JobId"] = jobId,
            ["VideoId"] = videoId,
        };

        if (activity is not null)
        {
            scopeState["TraceId"] = activity.TraceId.ToString();
            scopeState["SpanId"] = activity.SpanId.ToString();
        }

        return logger.BeginScope(scopeState);
    }

    public static void RecordActivityException(Activity? activity, Exception exception)
    {
        if (activity is null)
        {
            return;
        }

        activity.SetStatus(ActivityStatusCode.Error, exception.Message);
        activity.AddException(exception);
    }
}
