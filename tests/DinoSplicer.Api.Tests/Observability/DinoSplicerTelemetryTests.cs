using System.Diagnostics;

using DinoSplicer.Api.Observability;

using FluentAssertions;

using Microsoft.Extensions.Logging;

namespace DinoSplicer.Api.Tests.Observability;

[Collection("WorkerTracing")]
public class DinoSplicerTelemetryTests
{
    [Fact]
    public void StartWorkerActivity_WithListenerAndJobId_CreatesSpanWithExpectedTags()
    {
        Guid videoId = Guid.NewGuid();
        Guid jobId = Guid.NewGuid();
        List<Activity> stoppedActivities = [];
        using ActivityListener listener = CreateListener(stoppedActivities, videoId);

        using (Activity? activity = DinoSplicerTelemetry.StartWorkerActivity(
            "ProcessCutJob",
            DinoSplicerMetrics.CutJobType,
            videoId,
            jobId
        ))
        {
            activity.Should().NotBeNull();
            activity!.SetStatus(ActivityStatusCode.Ok);
        }

        Activity recorded = stoppedActivities.Should().ContainSingle().Subject;
        recorded.OperationName.Should().Be("ProcessCutJob");
        recorded.Status.Should().Be(ActivityStatusCode.Ok);
        recorded.GetTagItem(DinoSplicerTelemetry.JobTypeTag).Should().Be(DinoSplicerMetrics.CutJobType);
        recorded.GetTagItem(DinoSplicerTelemetry.VideoIdTag).Should().Be(videoId.ToString("D"));
        recorded.GetTagItem(DinoSplicerTelemetry.JobIdTag).Should().Be(jobId.ToString("D"));
    }

    [Fact]
    public void StartWorkerActivity_WithoutJobId_OmitsJobIdTag()
    {
        Guid videoId = Guid.NewGuid();
        List<Activity> stoppedActivities = [];
        using ActivityListener listener = CreateListener(stoppedActivities, videoId);

        using (Activity? activity = DinoSplicerTelemetry.StartWorkerActivity(
            "ProcessVideoMetadata",
            DinoSplicerMetrics.MetadataJobType,
            videoId
        ))
        {
            activity.Should().NotBeNull();
        }

        Activity recorded = stoppedActivities.Should().ContainSingle().Subject;
        recorded.GetTagItem(DinoSplicerTelemetry.VideoIdTag).Should().Be(videoId.ToString("D"));
        recorded.GetTagItem(DinoSplicerTelemetry.JobIdTag).Should().BeNull();
    }

    [Fact]
    public void StartWorkerActivity_WithoutListener_ReturnsNullAndHelpersHandleNullSafely()
    {
        using ActivitySource unlistenedSource = new("DinoSplicer.Tests.Unlistened");

        Activity? activity = DinoSplicerTelemetry.StartWorkerActivity(
            unlistenedSource,
            "ProcessCutJob",
            DinoSplicerMetrics.CutJobType,
            Guid.NewGuid(),
            Guid.NewGuid()
        );

        activity.Should().BeNull();

        Action recordException = () => DinoSplicerTelemetry.RecordActivityException(null, new InvalidOperationException("boom"));
        recordException.Should().NotThrow();
    }

    [Fact]
    public void RecordActivityException_WithActivity_SetsErrorStatusAndAddsExceptionEvent()
    {
        Guid videoId = Guid.NewGuid();
        List<Activity> stoppedActivities = [];
        using ActivityListener listener = CreateListener(stoppedActivities, videoId);

        InvalidOperationException exception = new("FFmpeg exited with code 1");

        using (Activity? activity = DinoSplicerTelemetry.StartWorkerActivity(
            "ProcessCompressionJob",
            DinoSplicerMetrics.CompressionJobType,
            videoId,
            Guid.NewGuid()
        ))
        {
            DinoSplicerTelemetry.RecordActivityException(activity, exception);
        }

        Activity recorded = stoppedActivities.Should().ContainSingle().Subject;
        recorded.Status.Should().Be(ActivityStatusCode.Error);
        recorded.StatusDescription.Should().Be("FFmpeg exited with code 1");
        recorded.Events.Should().ContainSingle(e => e.Name == "exception");
    }

    [Fact]
    public void BeginWorkerLogScope_WithAndWithoutActivity_CapturesStructuredCorrelationFields()
    {
        Guid videoId = Guid.NewGuid();
        Guid jobId = Guid.NewGuid();
        List<Activity> stoppedActivities = [];
        using ActivityListener listener = CreateListener(stoppedActivities, videoId);

        CapturingLogger logger = new();

        using (Activity? activity = DinoSplicerTelemetry.StartWorkerActivity(
            "ProcessSpliceJob",
            DinoSplicerMetrics.SpliceJobType,
            videoId,
            jobId
        ))
        using (DinoSplicerTelemetry.BeginWorkerLogScope(logger, videoId, jobId, activity))
        {
            IReadOnlyDictionary<string, object?> scopeWithTrace = logger.CapturedScopes.Should().ContainSingle().Subject;
            scopeWithTrace["JobId"].Should().Be(jobId);
            scopeWithTrace["VideoId"].Should().Be(videoId);
            scopeWithTrace["TraceId"].Should().Be(activity!.TraceId.ToString());
            scopeWithTrace["SpanId"].Should().Be(activity.SpanId.ToString());
        }

        using (DinoSplicerTelemetry.BeginWorkerLogScope(logger, videoId, jobId, activity: null))
        {
            IReadOnlyDictionary<string, object?> scopeWithoutTrace = logger.CapturedScopes.Last();
            scopeWithoutTrace["JobId"].Should().Be(jobId);
            scopeWithoutTrace["VideoId"].Should().Be(videoId);
            scopeWithoutTrace.Should().NotContainKey("TraceId");
            scopeWithoutTrace.Should().NotContainKey("SpanId");
        }
    }

    private static ActivityListener CreateListener(List<Activity> stoppedActivities, Guid expectedVideoId)
    {
        string expectedVideoIdText = expectedVideoId.ToString("D");
        ActivityListener listener = new()
        {
            ShouldListenTo = source => source.Name == DinoSplicerTelemetry.WorkerActivitySourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity =>
            {
                if (Equals(activity.GetTagItem(DinoSplicerTelemetry.VideoIdTag), expectedVideoIdText))
                {
                    stoppedActivities.Add(activity);
                }
            },
        };
        ActivitySource.AddActivityListener(listener);
        return listener;
    }

    private sealed class CapturingLogger : ILogger
    {
        public List<IReadOnlyDictionary<string, object?>> CapturedScopes { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull
        {
            if (state is IReadOnlyDictionary<string, object?> dict)
            {
                CapturedScopes.Add(dict);
            }

            return NullDisposable.Instance;
        }

        public bool IsEnabled(LogLevel logLevel)
        {
            return true;
        }

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter
        )
        {
        }

        private sealed class NullDisposable : IDisposable
        {
            public static readonly NullDisposable Instance = new();

            public void Dispose()
            {
            }
        }
    }
}
