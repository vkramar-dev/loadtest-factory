using LoadTestFactory.Measurements;
using LoadTestFactory.Metrics;

namespace LoadTestFactory.Tests;

public class DeterministicStatisticsTests
{
    [Fact]
    public async Task Full_segment_and_the_following_sample_are_both_preserved()
    {
        using var run = new TestRun();
        var scenario = new TestScenario<int>("capacity", 1, _ => Task.CompletedTask);
        const long elapsed = 5;
        for (int i = 0; i < MetricsCollector.Capacity + 1; ++i)
        {
            var sample = new Measurement(scenario.Id, run.Start + 10, elapsed);
            run.Collector.AddMeasurement(ref sample);
        }

        var metrics = await run.ReadWindowAsync(2, scenario);
        Assert.Equal(MetricsCollector.Capacity + 1L, metrics.Overall.TotalCount);
        Assert.Equal(metrics.Overall.TotalCount, run.Collector.CompletedMeasurementCount);
        Assert.Equal(0L, metrics.CompletionTail.TotalCount);
        double expectedNs = elapsed * 1_000_000_000.0 / Stopwatch.Frequency;
        Assert.NotNull(metrics.Overall.Latency.MeanNanoseconds);
        Assert.True(Math.Abs(metrics.Overall.Latency.MeanNanoseconds.Value - expectedNs) < 0.001,
            $"mean {metrics.Overall.Latency.MeanNanoseconds} ns, expected {expectedNs} ns");
        Assert.Equal(metrics.Overall.TotalCount, metrics.Overall.Timeline.Sum(second => second.TotalCount));
    }

    [Fact]
    public async Task Two_full_segments_preserve_every_sample()
    {
        using var run = new TestRun();
        var scenario = new TestScenario<int>("capacity-two", 1, _ => Task.CompletedTask);
        int count = MetricsCollector.Capacity * 2;
        for (int i = 0; i < count; ++i)
        {
            var sample = new Measurement(scenario.Id, run.Start + 10, 7);
            run.Collector.AddMeasurement(ref sample);
        }

        var metrics = await run.ReadWindowAsync(2, scenario);
        Assert.Equal(count, metrics.Overall.TotalCount);
        Assert.Equal(2, run.Collector.GetCompletedSegmentFiles().Length);
        Assert.Equal((long)count, run.Collector.CompletedMeasurementCount);
    }

    [Fact]
    public async Task Concurrent_writers_on_one_collector_do_not_lose_or_duplicate_samples()
    {
        using var run = new TestRun();
        var scenario = new TestScenario<int>("shared", 1, _ => Task.CompletedTask);
        const int writers = 8;
        const int perWriter = 40_000;
        int errorsA = 0, errorsB = 0, errorsC = 0;

        Parallel.For(0, writers, writer =>
        {
            for (int i = 0; i < perWriter; ++i)
            {
                var sample = new Measurement(scenario.Id, run.Start + 20, 11);
                if ((i + writer) % 17 != 0)
                {
                    run.Collector.AddMeasurement(ref sample);
                    continue;
                }

                string error = (i % 3) switch
                {
                    0 => "Alpha",
                    1 => "Beta",
                    _ => "Gamma"
                };
                if (error == "Alpha") Interlocked.Increment(ref errorsA);
                else if (error == "Beta") Interlocked.Increment(ref errorsB);
                else Interlocked.Increment(ref errorsC);
                run.Collector.AddMeasurementWithError(ref sample, error);
            }
        });

        var metrics = await run.ReadWindowAsync(2, scenario);
        long expected = (long)writers * perWriter;
        Assert.Equal(expected, metrics.Overall.TotalCount);
        Assert.Equal(errorsA + errorsB + errorsC, metrics.Overall.FailedCount);
        Assert.Equal(expected - metrics.Overall.FailedCount, metrics.Overall.SuccessCount);
        Assert.Equal(errorsA, metrics.Overall.Errors.Single(error => error.ExceptionType == "Alpha").Count);
        Assert.Equal(errorsB, metrics.Overall.Errors.Single(error => error.ExceptionType == "Beta").Count);
        Assert.Equal(errorsC, metrics.Overall.Errors.Single(error => error.ExceptionType == "Gamma").Count);
        double expectedNs = 11 * 1_000_000_000.0 / Stopwatch.Frequency;
        Assert.True(Math.Abs(metrics.Overall.Latency.MeanNanoseconds!.Value - expectedNs) < 0.001);
        
    }

    [Fact]
    public async Task Error_type_indexes_are_not_aliased_across_collectors()
    {
        var directory = IndependentSupport.Temp("codes");
        GlobalState.CaptureState();
        MetricsCollector first = null;
        MetricsCollector second = null;
        try
        {
            first = new MetricsCollector(0, directory.FullName);
            second = new MetricsCollector(1, directory.FullName);
            var scenario = new TestScenario<int>("codes", 1, _ => Task.CompletedTask);
            long start = Stopwatch.GetTimestamp();
            var alpha = new Measurement(scenario.Id, start + 5, 5);
            var beta = new Measurement(scenario.Id, start + 5, 9);
            first.AddMeasurementWithError(ref alpha, "Alpha");
            second.AddMeasurementWithError(ref beta, "Beta");
            first.Complete();
            second.Complete();

            var metrics = await MetricsProcessor.ProcessAsync(
                [first, second], [scenario], start, start + Stopwatch.Frequency, 1);

            Assert.Equal(2L, metrics.Overall.FailedCount);
            Assert.Equal(0L, metrics.Overall.SuccessCount);
            var errors = metrics.Overall.Errors.OrderBy(error => error.ExceptionType).ToArray();
            Assert.Equal(["Alpha", "Beta"], errors.Select(error => error.ExceptionType).ToArray());
            Assert.All(errors, error => Assert.Equal(1L, error.Count));
            double expectedNs = (5 + 9) / 2.0 * 1_000_000_000.0 / Stopwatch.Frequency;
            Assert.True(Math.Abs(metrics.Overall.Latency.MeanNanoseconds!.Value - expectedNs) < 0.001);
        }
        finally
        {
            first?.Dispose();
            second?.Dispose();
            GlobalState.ReleaseState();
            directory.Delete(true);
        }
    }

    [Fact]
    public async Task Fractional_mean_latency_keeps_sub_tick_nanoseconds()
    {
        using var run = new TestRun();
        var scenario = new TestScenario<int>("mean", 1, _ => Task.CompletedTask);
        var first = new Measurement(scenario.Id, run.Start + 5, 1);
        var second = new Measurement(scenario.Id, run.Start + 6, 2);
        run.Collector.AddMeasurement(ref first);
        run.Collector.AddMeasurement(ref second);

        var metrics = await run.ReadWindowAsync(1, scenario);
        double expectedNs = 1.5 * 1_000_000_000.0 / Stopwatch.Frequency;
        Assert.Equal(2L, metrics.Overall.TotalCount);
        Assert.True(Math.Abs(metrics.Overall.Latency.MeanNanoseconds!.Value - expectedNs) < 1e-6,
            $"mean {metrics.Overall.Latency.MeanNanoseconds} ns, expected {expectedNs} ns");
    }

    [Fact]
    public async Task Throughput_min_and_peak_follow_per_second_completion_counts()
    {
        using var run = new TestRun();
        var scenario = new TestScenario<int>("rps", 1, _ => Task.CompletedTask);
        long frequency = Stopwatch.Frequency;
        void Add(int second, int count)
        {
            for (int i = 0; i < count; ++i)
            {
                var sample = new Measurement(scenario.Id, run.Start + second * frequency + 1_000, 100);
                run.Collector.AddMeasurement(ref sample);
            }
        }

        Add(0, 10);
        Add(1, 30);
        var metrics = await run.ReadWindowAsync(2, scenario);
        Assert.Equal(40L, metrics.Overall.TotalCount);
        Assert.Equal(20d, metrics.Overall.Throughput.Mean, 9);
        Assert.Equal(10d, metrics.Overall.Throughput.Min, 9);
        Assert.Equal(30d, metrics.Overall.Throughput.Peak, 9);
        Assert.Equal(10L, metrics.Overall.Timeline[0].TotalCount);
        Assert.Equal(30L, metrics.Overall.Timeline[1].TotalCount);
    }

    [Fact]
    public void Histogram_percentiles_match_nearest_rank_below_2048_ticks()
    {
        var histogram = new LatencyHistogram();
        const int count = 1000;
        for (long tick = 1; tick <= count; ++tick)
            histogram.Record(tick);

        // NIST nearest-rank: the value at rank ceil(p * N) in the ordered sample.
        long NearestRank(double percentile)
        {
            long rank = Math.Max(1, (long)Math.Ceiling(count * percentile));
            return rank;
        }

        Assert.Equal(NearestRank(0.50), histogram.EstimatePercentile(0.50));
        Assert.Equal(NearestRank(0.90), histogram.EstimatePercentile(0.90));
        Assert.Equal(NearestRank(0.95), histogram.EstimatePercentile(0.95));
        Assert.Equal(NearestRank(0.99), histogram.EstimatePercentile(0.99));
        Assert.Equal(NearestRank(0.999), histogram.EstimatePercentile(0.999));
    }

    [Fact]
    public void Histogram_quantization_stays_inside_a_twentieth_of_a_percent()
    {
        const long ticks = 5_000_000;
        var histogram = new LatencyHistogram();
        for (int i = 0; i < 1000; ++i)
            histogram.Record(ticks);

        long estimate = histogram.EstimatePercentile(0.50);
        double relativeError = Math.Abs(estimate - ticks) / (double)ticks;
        
        Assert.True(relativeError < 0.0005, $"relative error {relativeError:P4}");
    }

    [Fact]
    public void Merged_histograms_keep_the_combined_nearest_rank()
    {
        var left = new LatencyHistogram();
        var right = new LatencyHistogram();
        for (long tick = 1; tick <= 100; ++tick)
            left.Record(tick);
        for (long tick = 101; tick <= 200; ++tick)
            right.Record(tick);
        left.MergeFrom(right);

        long rank = (long)Math.Ceiling(200 * 0.50);
        Assert.Equal(rank, left.EstimatePercentile(0.50));
        Assert.Equal(200L, left.Count);
    }

    [Fact]
    public async Task Stepped_samples_stay_in_the_step_where_they_started()
    {
        var directory = IndependentSupport.Temp("step-math");
        GlobalState.CaptureState();
        MetricsCollector collector = null;
        try
        {
            collector = new MetricsCollector(0, directory.FullName);
            var scenario = new TestScenario<int>("step", 1, _ => Task.CompletedTask);
            int callId = GlobalState.MeasuredCallIds.GetOrAdd("step-call", _ => GlobalState.AllocateId());
            long origin = Stopwatch.GetTimestamp();
            long frequency = Stopwatch.Frequency;
            const int duration = 13;
            const int steps = 2;
            const int parallel = 4;

            void AddScenario(long startTick, long elapsed, string error = null)
            {
                var sample = new Measurement(scenario.Id, origin + startTick, elapsed);
                if (error == null)
                    collector.AddMeasurement(ref sample);
                else
                    collector.AddMeasurementWithError(ref sample, error);
            }

            void AddCall(long startTick, long elapsed)
            {
                var sample = new Measurement(callId, origin + startTick, elapsed);
                collector.AddMeasurement(ref sample);
            }

            AddScenario(0, 100, "EarlyStepError");
            AddScenario(frequency, 100);
            AddScenario(3 * frequency, 100);
            AddScenario(6 * frequency - 1000, 500);
            AddScenario(6 * frequency - 10, 100);
            AddCall(0, 50);

            long step1 = 6 * frequency;
            AddScenario(step1, 100);
            AddScenario(step1 + frequency, 100);
            AddScenario(9 * frequency, 100);
            AddScenario(13 * frequency - 100, 50);
            AddCall(step1, 50);

            collector.Complete();
            DateTimeOffset startedAtUtc = DateTimeOffset.UtcNow;
            LoadTestStepResult[] result = await MetricsProcessor.ProcessSteppedAsync(
                [collector], [scenario], origin, origin + duration * frequency,
                duration, steps, parallel, startedAtUtc, CancellationToken.None);

            Assert.Equal(2, result.Length);
            LoadTestStepResult first = result[0];
            LoadTestStepResult second = result[1];
            Assert.Equal(2, first.WorkerCount);
            Assert.Equal(4, second.WorkerCount);
            Assert.Equal(TimeSpan.FromSeconds(6), first.MeasurementDuration);
            Assert.Equal(TimeSpan.FromSeconds(7), second.MeasurementDuration);
            Assert.Equal(startedAtUtc, first.MeasurementStartedAtUtc);
            Assert.Equal(startedAtUtc.AddSeconds(6), second.MeasurementStartedAtUtc);

            Assert.Equal(4L, first.OverallStatistics.TotalCount);
            Assert.Equal(1L, first.OverallStatistics.FailedCount);
            Assert.Equal("EarlyStepError", Assert.Single(first.OverallStatistics.Errors).ExceptionType);
            Assert.Equal(1L, first.CompletionTail.TotalCount);
            Assert.Equal(1L, IndependentSupport.Accounted(Assert.Single(first.MeasuredCalls)));

            Assert.Equal(4L, second.OverallStatistics.TotalCount);
            Assert.Equal(0L, second.CompletionTail.TotalCount);
            Assert.Equal(1L, IndependentSupport.Accounted(Assert.Single(second.MeasuredCalls)));

            Assert.Equal(6, first.OverallStatistics.Timeline.Count);
            Assert.Equal(7, second.OverallStatistics.Timeline.Count);
            Assert.Equal(1L, first.OverallStatistics.Timeline[0].FailedCount);
            Assert.Equal(1L, second.OverallStatistics.Timeline[0].TotalCount);
            Assert.Equal(1d, first.OverallStatistics.Throughput.Peak);
            Assert.Equal(1d, second.OverallStatistics.Throughput.Peak);
            Assert.Equal(0d, first.OverallStatistics.Throughput.Min);
            Assert.Equal(0d, second.OverallStatistics.Throughput.Min);
            Assert.Equal(4d / 6, first.OverallStatistics.Throughput.Mean);
            Assert.Equal(4d / 7, second.OverallStatistics.Throughput.Mean);

            long scenarios = result.Sum(step => step.OverallStatistics.TotalCount + step.CompletionTail.TotalCount);
            long calls = result.Sum(step => step.MeasuredCalls.Sum(IndependentSupport.Accounted));
            Assert.Equal(9L, scenarios);
            Assert.Equal(2L, calls);
            Assert.Equal(scenarios + calls, collector.CompletedMeasurementCount);
            Assert.All(result, step =>
                Assert.Equal(step.OverallStatistics.TotalCount, step.OverallStatistics.Timeline.Sum(second => second.TotalCount)));
        }
        finally
        {
            collector?.Dispose();
            GlobalState.ReleaseState();
            directory.Delete(true);
        }
    }

    [Fact]
    public void Worker_activation_delays_follow_whole_step_groups()
    {
        Assert.Equal([0, 0, 5, 5, 10, 10, 10], LoadTestContext<int>.BuildWorkerActivationOffsets(7, 3, 17));
        Assert.Equal([0, 5], LoadTestContext<int>.BuildWorkerActivationOffsets(2, 2, 10));
        Assert.Equal([0, 0, 5, 5], LoadTestContext<int>.BuildWorkerActivationOffsets(4, 2, 10));
    }
}
