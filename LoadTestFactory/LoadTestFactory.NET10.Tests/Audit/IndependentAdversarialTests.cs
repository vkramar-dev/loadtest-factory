using System.Collections.Concurrent;
using System.Text.Json;
using LoadTestFactory.Fragmentation;
using LoadTestFactory.Measurements;
using LoadTestFactory.Metrics;
using LoadTestFactory.Notifications;
using LoadTestFactory.Reports;

namespace LoadTestFactory.Tests;

[Trait("Category", "Audit")]
public class IndependentAdversarialTests
{
    [Fact]
    [Trait("Issue", "LTF-003")]
    public async Task Null_call_handler_is_rejected_before_recording()
    {
        var cases = from measuring in new[] { false, true }
                    from generic in new[] { false, true }
                    select new { measuring, generic };
        await Assert.AllAsync(cases, async c =>
        {
            using var run = new TestRun();
            if (!c.measuring) MetricsCollector.Current.Value = null;
            var error = await Record.ExceptionAsync(() => c.generic
                ? MeasuredCall.AsyncRun<int>("null-handler", null)
                : MeasuredCall.AsyncRun("null-handler", null));
            var result = await run.ReadAsync();
            Assert.Multiple(
                () => Assert.IsType<ArgumentNullException>(error),
                () => Assert.Empty(result.MeasuredCalls));
        });
    }

    [Fact]
    [Trait("Issue", "LTF-004")]
    public async Task Invalid_call_name_is_rejected_in_both_phases()
    {
        var cases = from name in new string[] { null, "" }
                    from measuring in new[] { false, true }
                    from generic in new[] { false, true }
                    select new { name, measuring, generic };
        await Assert.AllAsync(cases, async c =>
        {
            using var run = new TestRun();
            if (!c.measuring) MetricsCollector.Current.Value = null;
            int executions = 0;
            Task Handler() { ++executions; return Task.CompletedTask; }
#pragma warning disable CA1857
            Exception error = await Record.ExceptionAsync(() => c.generic
                ? MeasuredCall.AsyncRun(c.name, () => { ++executions; return Task.FromResult(42); })
                : MeasuredCall.AsyncRun(c.name, Handler));
#pragma warning restore CA1857
            Assert.Multiple(
                () => Assert.IsAssignableFrom<ArgumentException>(error),
                () => Assert.Equal(0, executions));
        });
    }

    [Fact]
    public async Task Nested_and_fanned_out_calls_preserve_exact_counts_and_exception_identity()
    {
        using var run = new TestRun();
        const int repetitions = 300;
        var failures = new ConcurrentBag<Exception>();
        await Task.WhenAll(Enumerable.Range(0, repetitions).Select(async i =>
        {
            await MeasuredCall.AsyncRun("outer", async () =>
            {
                await Task.WhenAll(Enumerable.Range(0, 8).Select(async j =>
                {
                    if (j == 0)
                    {
                        var expected = new InvalidOperationException($"{i}/{j}");
                        var actual = await Record.ExceptionAsync(() => MeasuredCall.AsyncRun("child", () => throw expected));
                        Assert.Same(expected, actual);
                        failures.Add(actual);
                    }
                    else
                    {
                        int value = await MeasuredCall.AsyncRun("child", async () => { await Task.Yield(); return j; });
                        Assert.Equal(j, value);
                    }
                }));
            });
        }));
        var result = await run.ReadAsync();
        Assert.Empty(result.Scenarios);
        Assert.Equal(0, result.Overall.TotalCount);
        var outer = Assert.Single(result.MeasuredCalls, x => x.Name == "outer").Statistics;
        var child = Assert.Single(result.MeasuredCalls, x => x.Name == "child").Statistics;
        Assert.Equal(repetitions, outer.SuccessCount);
        Assert.Equal(repetitions * 8, child.TotalCount);
        Assert.Equal(failures.Count, child.FailedCount);
        Assert.Equal(repetitions, Assert.Single(child.Errors).Count);
    }

    [Theory]
    [InlineData(7)]
    [InlineData(31)]
    [InlineData(173)]
    public async Task Seeded_samples_match_independent_sorted_statistics(int seed)
    {
        using var run = new TestRun();
        var scenario = new TestScenario<int>("oracle", 1, _ => Task.CompletedTask);
        var random = new Random(seed);
        var samples = Enumerable.Range(0, 5000).Select(_ => (long)random.Next(0, 2000)).ToArray();
        long[] buckets = new long[4];
        for (int i = 0; i < samples.Length; ++i)
        {
            int second = random.Next(4);
            ++buckets[second];
            var sample = new Measurement(scenario.Id, run.Start + second * Stopwatch.Frequency + 10000, samples[i]);
            if (i % 7 == 0) run.Collector.AddMeasurementWithError(ref sample, "Controlled");
            else run.Collector.AddMeasurement(ref sample);
        }
        var result = (await run.ReadWindowAsync(4, scenario)).Overall;
        var sorted = samples.Order().ToArray();
        Assert.Equal(samples.Length, result.TotalCount);
        Assert.Equal((samples.Length + 6) / 7, result.FailedCount);
        Assert.Equal(samples.Average() * 1e9 / Stopwatch.Frequency, result.Latency.MeanNanoseconds!.Value, 5);
        TimeSpan At(double p) => TimeSpan.FromSeconds(sorted[(int)Math.Ceiling(p * sorted.Length) - 1] / (double)Stopwatch.Frequency);
        Assert.Equal(At(.5), result.Latency.P50);
        Assert.Equal(At(.9), result.Latency.P90);
        Assert.Equal(At(.95), result.Latency.P95);
        Assert.Equal(At(.99), result.Latency.P99);
        Assert.Equal(At(.999), result.Latency.P999);
        Assert.Equal(TimeSpan.FromSeconds(sorted[0] / (double)Stopwatch.Frequency), result.Latency.Top5Min[0].Duration);
        Assert.Equal(TimeSpan.FromSeconds(sorted[^1] / (double)Stopwatch.Frequency), result.Latency.Top5Max[0].Duration);
        Assert.Equal(buckets, result.Timeline.Select(x => x.TotalCount));
        Assert.Equal(samples.Length / 4.0, result.Throughput.Mean);
        Assert.Equal(buckets.Min(), result.Throughput.Min);
        Assert.Equal(buckets.Max(), result.Throughput.Peak);
    }

    [Fact]
    public async Task Measurement_bucket_boundaries_are_half_open()
    {
        using var run = new TestRun();
        var scenario = new TestScenario<int>("boundaries", 1, _ => Task.CompletedTask);
        long f = Stopwatch.Frequency;
        foreach (long finish in new[] { 0L, f - 1, f, 2 * f - 1, 2 * f, 3 * f })
        {
            var sample = new Measurement(scenario.Id, run.Start + finish, 0);
            run.Collector.AddMeasurement(ref sample);
        }
        var result = await run.ReadWindowAsync(2, scenario);
        Assert.Equal(new long[] { 2, 2 }, result.Overall.Timeline.Select(x => x.TotalCount));
        Assert.Equal(2, result.CompletionTail.TotalCount);
        Assert.Equal(TimeSpan.FromSeconds(2), result.CompletionTail.FirstCompletionAt);
        Assert.Equal(TimeSpan.FromSeconds(3), result.CompletionTail.LastCompletionAt);
    }

    [Fact]
    public async Task Failed_storage_releases_collector_and_public_runner_guard()
    {
        var directory = IndependentSupport.Temp("storage-failure");
        string blocked = Path.Combine(directory.FullName, "blocked");
        File.WriteAllText(blocked, "file, not directory");
        try
        {
            await Assert.ThrowsAsync<IOException>(() => LoadTestRunner.RunAsync(1, 0, 1,
                _ => Task.CompletedTask, blocked, false, false));
            GlobalState.CaptureState();
            GlobalState.ReleaseState();
            using var collector = new MetricsCollector(0, blocked);
            var sample = new Measurement(1, Stopwatch.GetTimestamp(), 1);
            collector.AddMeasurement(ref sample);
            Assert.ThrowsAny<IOException>(() => collector.Complete());
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public async Task Cancellation_during_measurement_cleans_files_and_allows_next_run()
    {
        var directory = IndependentSupport.Temp("cancel-measure");
        using var cts = new CancellationTokenSource();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            var running = LoadTestRunner.RunAsync(4, 0, 20, async _ =>
            {
                entered.TrySetResult();
                await Task.Delay(10);
            }, directory.FullName, false, false, cts.Token);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            cts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
            IndependentSupport.AssertNoMeasurementFiles(directory.FullName);
            int count = 0;
            var next = await LoadTestRunner.RunAsync(1, 0, 1, async _ =>
            {
                ++count;
                await Task.Delay(5);
            }, directory.FullName, false, false);
            Assert.Equal(count, IndependentSupport.Accounted(next.OverallStatistics, next.CompletionTail));
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public async Task Precancelled_processing_rejects_without_consuming_segments()
    {
        using var run = new TestRun();
        var scenario = new TestScenario<int>("cancel-processing", 1, _ => Task.CompletedTask);
        var sample = new Measurement(scenario.Id, run.Start + 10, 1);
        run.Collector.AddMeasurement(ref sample);
        run.Collector.Complete();
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => MetricsProcessor.ProcessAsync(
            [run.Collector], [scenario], run.Start, run.Start + Stopwatch.Frequency, 1, cts.Token));
        Assert.Equal(1, (await run.ReadWindowAsync(1, scenario)).Overall.TotalCount);
    }

    [Fact]
    public async Task Cancellation_at_public_processing_boundary_cleans_all_segments()
    {
        var directory = IndependentSupport.Temp("cancel-processing-boundary");
        using var cts = new CancellationTokenSource();
        EventHandler<LoadTestProgressEventArgs> handler = (_, e) =>
        {
            if (e.Phase == LoadTestPhase.Completed) cts.Cancel();
        };
        LoadTestRunner.ProgressChanged += handler;
        try
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => LoadTestRunner.RunAsync(
                1, 0, 1, _ => Task.Delay(5), directory.FullName, false, false, cts.Token));
            IndependentSupport.AssertNoMeasurementFiles(directory.FullName);
            GlobalState.CaptureState();
            GlobalState.ReleaseState();
        }
        finally { LoadTestRunner.ProgressChanged -= handler; directory.Delete(true); }
    }

    [Fact]
    [Trait("Issue", "LTF-005")]
    public void Console_summary_preserves_caught_measured_call_error_details()
    {
        var result = new LoadTestResult
        {
            MeasuredCalls = [new MeasuredCallResult
            {
                Name = "recovered-call", Statistics = new ExecutionStatistics
                {
                    TotalCount = 1, FailedCount = 1,
                    Errors = [new ErrorStatistics { ExceptionType = "UniqueCallFailure", Count = 1 }]
                }
            }]
        };
        string summary = result.ToString();
        Assert.Contains("recovered-call", summary);
        Assert.Contains("UniqueCallFailure", summary);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(23)]
    public async Task Truncated_measurement_segments_are_rejected(int length)
    {
        using var run = new TestRun();
        var scenario = new TestScenario<int>("truncated", 1, _ => Task.CompletedTask);
        var sample = new Measurement(scenario.Id, run.Start, 1);
        run.Collector.AddMeasurement(ref sample);
        run.Collector.Complete();
        File.WriteAllBytes(Assert.Single(run.Collector.GetCompletedSegmentFiles()), new byte[length]);
        await Assert.ThrowsAsync<InvalidDataException>(() => run.ReadWindowAsync(1, scenario));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task Malformed_sample_fields_are_rejected(int kind)
    {
        using var run = new TestRun();
        var scenario = new TestScenario<int>("corrupt", 1, _ => Task.CompletedTask);
        var sample = kind switch
        {
            0 => new Measurement(scenario.Id, run.Start, -1),
            1 => new Measurement(scenario.Id, long.MaxValue, 1),
            _ => new Measurement(scenario.Id, run.Start, 1)
        };
        if (kind == 2) sample.ResultType = 100;
        run.Collector.AddMeasurement(ref sample);
        await Assert.ThrowsAsync<InvalidDataException>(() => run.ReadWindowAsync(1, scenario));
    }

    [Fact]
    public async Task Collector_background_spill_failure_is_observable_and_disposable()
    {
        var directory = IndependentSupport.Temp("spill-error");
        string blocked = Path.Combine(directory.FullName, "file");
        File.WriteAllText(blocked, "not a directory");
        try
        {
            using var collector = new MetricsCollector(0, blocked);
            for (int i = 0; i <= MetricsCollector.Capacity; ++i)
            {
                var sample = new Measurement(1, Stopwatch.GetTimestamp(), 1);
                collector.AddMeasurement(ref sample);
            }
            Assert.ThrowsAny<IOException>(() => collector.Complete());
        }
        finally { directory.Delete(true); }
        await Task.CompletedTask;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Html_public_api_rejects_null_result_and_blank_save_path(bool save)
    {
        if (save)
        {
            Assert.Throws<ArgumentNullException>(() => HtmlReportGenerator.Save((LoadTestResult)null, "unused.html"));
            Assert.Throws<ArgumentException>(() => HtmlReportGenerator.Save(new LoadTestResult(), " "));
        }
        else Assert.Throws<ArgumentNullException>(() => HtmlReportGenerator.Generate((LoadTestResult)null));
    }

    [Fact]
    public async Task Final_progress_matches_normal_counts_and_mean_rps()
    {
        var directory = IndependentSupport.Temp("progress-oracle");
        var events = new ConcurrentQueue<LoadTestProgressEventArgs>();
        EventHandler<LoadTestProgressEventArgs> handler = (_, e) => events.Enqueue(e);
        LoadTestRunner.ProgressChanged += handler;
        try
        {
            var result = await LoadTestRunner.RunAsync(4, 0, 1, _ => Task.Delay(5), directory.FullName, false, false);
            var final = Assert.Single(events, e => e.Phase == LoadTestPhase.Completed);
            Assert.Equal(100, final.Percentage);
            Assert.Equal(result.OverallStatistics.TotalCount, final.Completed);
            Assert.Equal(result.OverallStatistics.FailedCount, final.Failed);
            Assert.Equal(result.OverallStatistics.Throughput.Mean, final.Rps);
            Assert.All(events, e => Assert.InRange(e.Failed, 0, e.Completed));
        }
        finally { LoadTestRunner.ProgressChanged -= handler; directory.Delete(true); }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(19)]
    [InlineData(999)]
    public void Random_weight_cycles_match_integer_ratios_for_every_iterator(int seed)
    {
        var random = new Random(seed);
        var scenarios = Enumerable.Range(0, 25).Select(i => new TestScenario<int>("s" + i, random.Next(1, 101), _ => Task.CompletedTask)).ToArray();
        var circle = new FullyFragmentedTestScenarioCircle<int>(scenarios);
        // A sum(weights)-long cycle is complete even when all weights share a divisor.
        for (int worker = 0; worker < 10; ++worker)
        {
            var iterator = circle.GetIterator();
            var counts = scenarios.ToDictionary(s => s.Id, _ => 0);
            for (int i = 0; i < scenarios.Sum(s => s.Weight); ++i) ++counts[iterator.Next().Id];
            Assert.All(scenarios, s => Assert.Equal(s.Weight, counts[s.Id]));
        }
    }

    [Theory]
    [InlineData(301)]
    [InlineData(1000)]
    [InlineData(86400)]
    public void Report_downsampling_preserves_counts_and_weighted_latency(int seconds)
    {
        var timeline = Enumerable.Range(1, seconds).Select(i => new SecondStatistics
        {
            Second = i, SuccessCount = i % 13, FailedCount = i % 5,
            TotalLatency = TimeSpan.FromTicks((i % 13 + i % 5) * i),
            MaxLatency = TimeSpan.FromTicks(i)
        }).ToArray();
        string html = HtmlReportGenerator.Generate(new LoadTestResult
        { OverallStatistics = new ExecutionStatistics { Timeline = timeline } });
        const string marker = "<script type=\"application/json\" id=\"loadtest-data\">";
        int start = html.IndexOf(marker, StringComparison.Ordinal) + marker.Length;
        using var json = JsonDocument.Parse(html[start..html.IndexOf("</script>", start, StringComparison.Ordinal)]);
        var points = json.RootElement.GetProperty("timeline").EnumerateArray().ToArray();
        Assert.InRange(points.Length, 1, 300);
        double count = 0;
        foreach (var point in points)
        {
            int from = point.GetProperty("from").GetInt32();
            int to = point.GetProperty("to").GetInt32();
            var original = timeline.Skip(from - 1).Take(to - from + 1).ToArray();
            long expected = original.Sum(s => s.TotalCount);
            count += point.GetProperty("rps").GetDouble() * original.Length;
            Assert.Equal(original.Sum(s => s.FailedCount), point.GetProperty("failures").GetInt64());
            if (expected > 0) Assert.Equal(original.Sum(s => s.TotalLatency.Ticks) * 100.0 / expected,
                point.GetProperty("meanNs").GetDouble(), 6);
        }
        Assert.Equal((double)timeline.Sum(s => s.TotalCount), count, 6);
    }
}
