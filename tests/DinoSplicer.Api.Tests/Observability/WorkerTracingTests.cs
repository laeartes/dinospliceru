using System.Diagnostics;

using DinoSplicer.Api.Data;
using DinoSplicer.Api.Exceptions;
using DinoSplicer.Api.Models;
using DinoSplicer.Api.Observability;
using DinoSplicer.Api.Services;

using FluentAssertions;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DinoSplicer.Api.Tests.Observability;

[Collection("WorkerTracing")]
public class WorkerTracingTests(VideoApiFactory factory) : IClassFixture<VideoApiFactory>
{
    [Fact]
    public async Task CutProcessingWorker_OnJobCompletion_EmitsOkSpanAndCorrelatedLogScope()
    {
        CutJob job = await SeedCutJobAsync();
        List<Activity> stoppedActivities = [];
        using ActivityListener listener = CreateListener(stoppedActivities, job.Id);
        CapturingLogger<CutProcessingWorker> logger = new();

        StubCutter cutter = new((_, _, outputDirectory, _) =>
            Task.FromResult(new CutResult(Path.Combine(outputDirectory, "clip.mp4"), 2.0, 1024)));

        CutProcessingWorker worker = CreateCutWorker(cutter, logger);
        await worker.ProcessAsync(job.Id, CancellationToken.None);

        Activity span = stoppedActivities.Should().ContainSingle().Subject;
        span.OperationName.Should().Be("ProcessCutJob");
        span.Status.Should().Be(ActivityStatusCode.Ok);
        span.GetTagItem(DinoSplicerTelemetry.JobTypeTag).Should().Be(DinoSplicerMetrics.CutJobType);
        span.GetTagItem(DinoSplicerTelemetry.JobIdTag).Should().Be(job.Id.ToString("D"));
        span.GetTagItem(DinoSplicerTelemetry.VideoIdTag).Should().Be(job.SourceVideoId.ToString("D"));

        IReadOnlyDictionary<string, object?> scope = logger.CapturedScopes.Should().ContainSingle().Subject;
        scope["JobId"].Should().Be(job.Id);
        scope["VideoId"].Should().Be(job.SourceVideoId);
        scope["TraceId"].Should().Be(span.TraceId.ToString());
        scope["SpanId"].Should().Be(span.SpanId.ToString());
    }

    [Fact]
    public async Task CutProcessingWorker_OnJobFailure_EmitsErrorSpanWithExceptionAndCorrelatedLogScope()
    {
        CutJob job = await SeedCutJobAsync();
        List<Activity> stoppedActivities = [];
        using ActivityListener listener = CreateListener(stoppedActivities, job.Id);
        CapturingLogger<CutProcessingWorker> logger = new();

        StubCutter cutter = new((_, _, _, _) =>
            throw new MediaProcessingException("Simulated FFmpeg cut error."));

        CutProcessingWorker worker = CreateCutWorker(cutter, logger);
        await worker.ProcessAsync(job.Id, CancellationToken.None);

        Activity span = stoppedActivities.Should().ContainSingle().Subject;
        span.OperationName.Should().Be("ProcessCutJob");
        span.Status.Should().Be(ActivityStatusCode.Error);
        span.StatusDescription.Should().Be("Simulated FFmpeg cut error.");
        span.Events.Should().ContainSingle(e => e.Name == "exception");

        IReadOnlyDictionary<string, object?> scope = logger.CapturedScopes.Should().ContainSingle().Subject;
        scope["JobId"].Should().Be(job.Id);
        scope["VideoId"].Should().Be(job.SourceVideoId);
        scope["TraceId"].Should().Be(span.TraceId.ToString());
        scope["SpanId"].Should().Be(span.SpanId.ToString());
    }

    private CutProcessingWorker CreateCutWorker(IVideoCutter cutter, ILogger<CutProcessingWorker> logger)
    {
        IServiceScopeFactory baseScopeFactory = factory.Services.GetRequiredService<IServiceScopeFactory>();
        IServiceScopeFactory overrideScopeFactory = new CutterOverrideScopeFactory(baseScopeFactory, cutter);

        return new CutProcessingWorker(
            new BackgroundJobQueue<CutJob>(),
            new VideoAccessCoordinator(),
            new JobProgressTracker(),
            overrideScopeFactory,
            factory.Services.GetRequiredService<DinoSplicerMetrics>(),
            logger
        );
    }

    private async Task<CutJob> SeedCutJobAsync()
    {
        Video video = new()
        {
            OriginalFileName = "sample.mp4",
            ContentType = "video/mp4",
            SizeBytes = 2048,
            Status = VideoStatus.Ready,
            DurationSeconds = 5.0,
        };
        video.FileName = $"{video.Id}.mp4";

        CutJob job = new()
        {
            SourceVideoId = video.Id,
            StartSeconds = 0.5,
            EndSeconds = 2.5,
            Mode = CutMode.FastCopy,
            Status = CutJobStatus.Pending,
        };

        using IServiceScope scope = factory.Services.CreateScope();
        AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.Videos.Add(video);
        db.CutJobs.Add(job);
        await db.SaveChangesAsync();
        return job;
    }

    private static ActivityListener CreateListener(List<Activity> stoppedActivities, Guid expectedJobId)
    {
        string expectedJobIdText = expectedJobId.ToString("D");
        ActivityListener listener = new()
        {
            ShouldListenTo = source => source.Name == DinoSplicerTelemetry.WorkerActivitySourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity =>
            {
                if (Equals(activity.GetTagItem(DinoSplicerTelemetry.JobIdTag), expectedJobIdText))
                {
                    stoppedActivities.Add(activity);
                }
            },
        };
        ActivitySource.AddActivityListener(listener);
        return listener;
    }

    private sealed class CapturingLogger<T> : ILogger<T>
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

    private sealed class StubCutter(
        Func<Guid, string, string, CancellationToken, Task<CutResult>> handler
    ) : IVideoCutter
    {
        public Task<CutResult> CutAsync(
            Guid jobId,
            string sourcePath,
            string outputDirectory,
            double startSeconds,
            double endSeconds,
            CutMode mode,
            CancellationToken cancellationToken = default
        )
        {
            return handler(jobId, sourcePath, outputDirectory, cancellationToken);
        }
    }

    private sealed class CutterOverrideScopeFactory(
        IServiceScopeFactory inner,
        IVideoCutter cutter
    ) : IServiceScopeFactory
    {
        public IServiceScope CreateScope()
        {
            return new OverrideScope(inner.CreateScope(), cutter);
        }

        private sealed class OverrideScope(IServiceScope innerScope, IVideoCutter cutter) : IServiceScope
        {
            public IServiceProvider ServiceProvider { get; } = new OverrideServiceProvider(innerScope.ServiceProvider, cutter);

            public void Dispose()
            {
                innerScope.Dispose();
            }
        }

        private sealed class OverrideServiceProvider(IServiceProvider innerProvider, IVideoCutter cutter) : IServiceProvider
        {
            public object? GetService(Type serviceType)
            {
                return serviceType == typeof(IVideoCutter) ? cutter : innerProvider.GetService(serviceType);
            }
        }
    }
}
