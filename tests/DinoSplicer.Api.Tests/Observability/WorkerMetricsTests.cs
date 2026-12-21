using System.Diagnostics.Metrics;

using DinoSplicer.Api.Data;
using DinoSplicer.Api.Exceptions;
using DinoSplicer.Api.Models;
using DinoSplicer.Api.Observability;
using DinoSplicer.Api.Services;

using FluentAssertions;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace DinoSplicer.Api.Tests.Observability;

public class WorkerMetricsTests(VideoApiFactory factory) : IClassFixture<VideoApiFactory>
{
    [Fact]
    public async Task CutProcessingWorker_OnJobCompletion_RecordsStartedCompletedAndDurationMetrics()
    {
        CutJob job = await SeedCutJobAsync();
        using ServiceProvider provider = new ServiceCollection().AddMetrics().BuildServiceProvider();
        IMeterFactory meterFactory = provider.GetRequiredService<IMeterFactory>();
        using DinoSplicerMetrics metrics = new(meterFactory);

        List<(string Name, long Value, string? JobType, string? Reason)> counters = [];
        List<(string Name, double Value, string? JobType, string? Outcome)> histograms = [];

        using MeterListener listener = CreateListener(meterFactory, counters, histograms);

        StubCutter cutter = new((_, _, outputDirectory, _) =>
            Task.FromResult(new CutResult(Path.Combine(outputDirectory, "clip.mp4"), 2.0, 1024)));

        CutProcessingWorker worker = CreateCutWorker(cutter, metrics);
        await worker.ProcessAsync(job.Id, CancellationToken.None);

        counters.Should().ContainSingle(c =>
            c.Name == "dinosplicer.jobs.started" && c.Value == 1 && c.JobType == DinoSplicerMetrics.CutJobType);
        counters.Should().ContainSingle(c =>
            c.Name == "dinosplicer.jobs.completed" && c.Value == 1 && c.JobType == DinoSplicerMetrics.CutJobType);
        counters.Should().NotContain(c => c.Name == "dinosplicer.jobs.failed");
        histograms.Should().ContainSingle(h =>
            h.Name == "dinosplicer.jobs.duration"
            && h.Value >= 0
            && h.JobType == DinoSplicerMetrics.CutJobType
            && h.Outcome == DinoSplicerMetrics.CompletedOutcome);
    }

    [Fact]
    public async Task CutProcessingWorker_OnJobFailure_RecordsStartedFailedDurationAndCleanupMetrics()
    {
        CutJob job = await SeedCutJobAsync();
        using ServiceProvider provider = new ServiceCollection().AddMetrics().BuildServiceProvider();
        IMeterFactory meterFactory = provider.GetRequiredService<IMeterFactory>();
        using DinoSplicerMetrics metrics = new(meterFactory);

        List<(string Name, long Value, string? JobType, string? Reason)> counters = [];
        List<(string Name, double Value, string? JobType, string? Outcome)> histograms = [];

        using MeterListener listener = CreateListener(meterFactory, counters, histograms);

        StubCutter cutter = new((_, _, _, _) =>
            throw new MediaProcessingException("Simulated FFmpeg failure."));

        CutProcessingWorker worker = CreateCutWorker(cutter, metrics);
        await worker.ProcessAsync(job.Id, CancellationToken.None);

        counters.Should().ContainSingle(c =>
            c.Name == "dinosplicer.jobs.started" && c.Value == 1 && c.JobType == DinoSplicerMetrics.CutJobType);
        counters.Should().ContainSingle(c =>
            c.Name == "dinosplicer.jobs.failed" && c.Value == 1 && c.JobType == DinoSplicerMetrics.CutJobType);
        counters.Should().NotContain(c => c.Name == "dinosplicer.jobs.completed");
        counters.Should().ContainSingle(c =>
            c.Name == "dinosplicer.cleanup.deletions"
            && c.Value == 1
            && c.Reason == DinoSplicerMetrics.FailedJobCleanupReason);
        histograms.Should().ContainSingle(h =>
            h.Name == "dinosplicer.jobs.duration"
            && h.Value >= 0
            && h.JobType == DinoSplicerMetrics.CutJobType
            && h.Outcome == DinoSplicerMetrics.FailedOutcome);
    }

    private CutProcessingWorker CreateCutWorker(IVideoCutter cutter, DinoSplicerMetrics metrics)
    {
        IServiceScopeFactory baseScopeFactory = factory.Services.GetRequiredService<IServiceScopeFactory>();
        IServiceScopeFactory overrideScopeFactory = new CutterOverrideScopeFactory(baseScopeFactory, cutter);

        return new CutProcessingWorker(
            new BackgroundJobQueue<CutJob>(),
            new VideoAccessCoordinator(),
            new JobProgressTracker(),
            overrideScopeFactory,
            metrics,
            NullLogger<CutProcessingWorker>.Instance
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

    private static MeterListener CreateListener(
        IMeterFactory scope,
        List<(string Name, long Value, string? JobType, string? Reason)> counters,
        List<(string Name, double Value, string? JobType, string? Outcome)> histograms
    )
    {
        MeterListener listener = new()
        {
            InstrumentPublished = (instrument, meterListener) =>
            {
                if (instrument.Meter.Name == DinoSplicerMetrics.MeterName
                    && ReferenceEquals(instrument.Meter.Scope, scope))
                {
                    meterListener.EnableMeasurementEvents(instrument);
                }
            },
        };

        listener.SetMeasurementEventCallback<long>((instrument, measurement, tags, _) =>
        {
            string? jobType = GetTag(tags, DinoSplicerMetrics.JobTypeTag);
            string? reason = GetTag(tags, DinoSplicerMetrics.ReasonTag);
            counters.Add((instrument.Name, measurement, jobType, reason));
        });

        listener.SetMeasurementEventCallback<double>((instrument, measurement, tags, _) =>
        {
            string? jobType = GetTag(tags, DinoSplicerMetrics.JobTypeTag);
            string? outcome = GetTag(tags, DinoSplicerMetrics.OutcomeTag);
            histograms.Add((instrument.Name, measurement, jobType, outcome));
        });

        listener.Start();
        return listener;
    }

    private static string? GetTag(ReadOnlySpan<KeyValuePair<string, object?>> tags, string key)
    {
        foreach (KeyValuePair<string, object?> tag in tags)
        {
            if (tag.Key == key)
            {
                return tag.Value?.ToString();
            }
        }

        return null;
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
