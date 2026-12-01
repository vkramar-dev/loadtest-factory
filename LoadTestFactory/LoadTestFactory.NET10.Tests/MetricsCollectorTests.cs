using System.Runtime.InteropServices;
using LoadTestFactory.Measurements;

namespace LoadTestFactory.Tests;

public class MetricsCollectorTests
{
    [Fact]
    public void Completion_is_idempotent_and_rejects_later_writes()
    {
        using var run = new TestRun();
        var sample = new Measurement(1, run.Start, 1);
        run.Collector.AddMeasurement(ref sample);
        run.Collector.Complete();
        string file = Assert.Single(run.Collector.GetCompletedSegmentFiles());
        Assert.Equal(24, new FileInfo(file).Length);
        Assert.Equal(1L, run.Collector.CompletedMeasurementCount);
        run.Collector.Complete();
        Assert.Equal(file, Assert.Single(run.Collector.GetCompletedSegmentFiles()));
        Assert.Throws<InvalidOperationException>(() => run.Collector.AddMeasurement(ref sample));
        run.Collector.Dispose();
        run.Collector.Dispose();
        // On Windows this requires all writer handles to have been closed.
        using var exclusive = File.Open(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    }

    [Fact]
    public void Empty_collector_completion_creates_no_segments()
    {
        using var run = new TestRun();
        run.Collector.Complete();
        Assert.Empty(run.Collector.GetCompletedSegmentFiles());
        Assert.Equal(0L, run.Collector.CompletedMeasurementCount);
    }

    [Fact]
    public void Atomic_progress_counters_exclude_tail_completions()
    {
        using var run = new TestRun();
        Parallel.For(0, 100_000, i => run.Collector.RecordScenarioCompletion(i % 3 == 0, i % 5 != 0));
        long expected = Enumerable.Range(0, 100_000).LongCount(i => i % 5 != 0);
        long failed = Enumerable.Range(0, 100_000).LongCount(i => i % 5 != 0 && i % 3 == 0);
        Assert.Equal(expected, run.Collector.GetCompletedExecutions());
        Assert.Equal(failed, run.Collector.GetFailedExecutions());
    }
}
