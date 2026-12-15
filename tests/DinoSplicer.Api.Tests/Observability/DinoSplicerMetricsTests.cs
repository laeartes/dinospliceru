using System.Diagnostics.Metrics;

using DinoSplicer.Api.Observability;

using FluentAssertions;

using Microsoft.Extensions.DependencyInjection;

namespace DinoSplicer.Api.Tests.Observability;

public class DinoSplicerMetricsTests
{
    [Fact]
    public void RecordJobMetrics_CompletedAndFailed_EmitExpectedCountersAndDurationHistogram()
    {
        using ServiceProvider provider = new ServiceCollection().AddMetrics().BuildServiceProvider();
        IMeterFactory meterFactory = provider.GetRequiredService<IMeterFactory>();
        using DinoSplicerMetrics metrics = new(meterFactory);

        List<RecordedMeasurement<long>> longMeasurements = [];
        List<RecordedMeasurement<double>> doubleMeasurements = [];

        using MeterListener listener = CreateListener(meterFactory, longMeasurements, doubleMeasurements);

        metrics.RecordJobStarted(DinoSplicerMetrics.CutJobType);
        metrics.RecordJobCompleted(DinoSplicerMetrics.CutJobType, 1.25);
        metrics.RecordJobStarted(DinoSplicerMetrics.CompressionJobType);
        metrics.RecordJobFailed(DinoSplicerMetrics.CompressionJobType, 3.5);

        longMeasurements.Should().ContainSingle(m =>
            m.InstrumentName == "dinosplicer.jobs.started"
            && m.Value == 1
            && m.HasTag(DinoSplicerMetrics.JobTypeTag, DinoSplicerMetrics.CutJobType));

        longMeasurements.Should().ContainSingle(m =>
            m.InstrumentName == "dinosplicer.jobs.completed"
            && m.Value == 1
            && m.HasTag(DinoSplicerMetrics.JobTypeTag, DinoSplicerMetrics.CutJobType));

        longMeasurements.Should().ContainSingle(m =>
            m.InstrumentName == "dinosplicer.jobs.failed"
            && m.Value == 1
            && m.HasTag(DinoSplicerMetrics.JobTypeTag, DinoSplicerMetrics.CompressionJobType));

        doubleMeasurements.Should().ContainSingle(m =>
            m.InstrumentName == "dinosplicer.jobs.duration"
            && m.Value == 1.25
            && m.HasTag(DinoSplicerMetrics.JobTypeTag, DinoSplicerMetrics.CutJobType)
            && m.HasTag(DinoSplicerMetrics.OutcomeTag, DinoSplicerMetrics.CompletedOutcome));

        doubleMeasurements.Should().ContainSingle(m =>
            m.InstrumentName == "dinosplicer.jobs.duration"
            && m.Value == 3.5
            && m.HasTag(DinoSplicerMetrics.JobTypeTag, DinoSplicerMetrics.CompressionJobType)
            && m.HasTag(DinoSplicerMetrics.OutcomeTag, DinoSplicerMetrics.FailedOutcome));
    }

    [Fact]
    public void RecordUploadSizeAndCleanupDeletion_EmitExpectedMeasurementsAndTags()
    {
        using ServiceProvider provider = new ServiceCollection().AddMetrics().BuildServiceProvider();
        IMeterFactory meterFactory = provider.GetRequiredService<IMeterFactory>();
        using DinoSplicerMetrics metrics = new(meterFactory);

        List<RecordedMeasurement<long>> longMeasurements = [];
        List<RecordedMeasurement<double>> doubleMeasurements = [];

        using MeterListener listener = CreateListener(meterFactory, longMeasurements, doubleMeasurements);

        metrics.RecordUploadSize(2_048_000);
        metrics.RecordCleanupDeletion(DinoSplicerMetrics.UserDeleteReason, 2);

        longMeasurements.Should().ContainSingle(m =>
            m.InstrumentName == "dinosplicer.upload.size"
            && m.Value == 2_048_000);

        longMeasurements.Should().ContainSingle(m =>
            m.InstrumentName == "dinosplicer.cleanup.deletions"
            && m.Value == 2
            && m.HasTag(DinoSplicerMetrics.ReasonTag, DinoSplicerMetrics.UserDeleteReason));
    }

    private static MeterListener CreateListener(
        IMeterFactory scope,
        List<RecordedMeasurement<long>> longMeasurements,
        List<RecordedMeasurement<double>> doubleMeasurements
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
            longMeasurements.Add(new RecordedMeasurement<long>(instrument.Name, measurement, ToDictionary(tags))));

        listener.SetMeasurementEventCallback<double>((instrument, measurement, tags, _) =>
            doubleMeasurements.Add(new RecordedMeasurement<double>(instrument.Name, measurement, ToDictionary(tags))));

        listener.Start();
        return listener;
    }

    private static Dictionary<string, object?> ToDictionary(ReadOnlySpan<KeyValuePair<string, object?>> tags)
    {
        Dictionary<string, object?> result = new(StringComparer.Ordinal);
        foreach (KeyValuePair<string, object?> tag in tags)
        {
            result[tag.Key] = tag.Value;
        }

        return result;
    }

    private sealed record RecordedMeasurement<T>(string InstrumentName, T Value, Dictionary<string, object?> Tags)
    {
        public bool HasTag(string key, object? expectedValue)
        {
            return Tags.TryGetValue(key, out object? actualValue) && Equals(actualValue, expectedValue);
        }
    }
}
