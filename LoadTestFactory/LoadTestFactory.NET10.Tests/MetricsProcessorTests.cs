using System.Diagnostics;
using System.Text.Json;
using LoadTestFactory.Measurements;
using LoadTestFactory.Reports;
using LoadTestFactory.Results;

namespace LoadTestFactory.Tests;

public class MetricsProcessorTests
{
    [Fact]
    public async Task Scenario_failures_are_counted_in_statistics_and_grouped_by_time_window()
    {
        using var run = new TestRun();
        var successful = new TestScenario<int>("successful", 1, _ => Task.CompletedTask);
        var failing = new TestScenario<int>("failing", 1, _ => Task.CompletedTask);
        long second = Stopwatch.Frequency;
        var ok = new Measurement(successful.Id, run.Start, second / 2);
        run.Collector.AddMeasurement(ref ok);
        void FailAt(long completionOffset, long elapsed)
        {
            var error = new Measurement(failing.Id, run.Start + completionOffset - elapsed, elapsed);
            run.Collector.AddMeasurementWithError(ref error, nameof(InvalidCastException));
        }

        FailAt(second / 4, second / 8);
        FailAt(3 * second / 4, second / 8);
        FailAt(second, second / 4); // Completion at the deadline belongs to the tail.
        FailAt(2 * second, 5 * second / 4); // Started inside the window, finished after it.

        var metrics = await run.ReadWindowAsync(1, successful, failing);
        var overall = metrics.Overall;
        Assert.Equal(3L, overall.TotalCount);
        Assert.Equal(1L, overall.SuccessCount);
        Assert.Equal(2L, overall.FailedCount);
        Assert.Equal(200d / 3, overall.FailureRate, 10);
        Assert.Equal(3d, overall.Throughput.Mean);
        var bucket = Assert.Single(overall.Timeline);
        Assert.Equal(3L, bucket.TotalCount);
        Assert.Equal(2L, bucket.FailedCount);
        Assert.Equal(TimeSpan.FromMilliseconds(250), overall.Latency.Mean);
        Assert.Equal(failing.Name, overall.Latency.Top5Min[0].ScenarioName);
        Assert.Equal(successful.Name, overall.Latency.Top5Max[0].ScenarioName);
        Assert.Equal(2L, Assert.Single(overall.Errors).Count);
        Assert.Equal(2L, metrics.CompletionTail.TotalCount);
        Assert.Equal(2L, metrics.CompletionTail.FailedCount);
        Assert.Equal(2L, Assert.Single(metrics.CompletionTail.Errors).Count);

        var scenario = Assert.Single(metrics.Scenarios, s => s.Name == failing.Name);
        Assert.Equal(2L, scenario.Statistics.TotalCount);
        Assert.Equal(0L, scenario.Statistics.SuccessCount);
        Assert.Equal(2L, scenario.Statistics.FailedCount);
        Assert.Equal(100d, scenario.Statistics.FailureRate);
        Assert.Equal(2L, Assert.Single(scenario.Statistics.Timeline).FailedCount);
        Assert.Equal(TimeSpan.FromMilliseconds(125), scenario.Statistics.Latency.Mean);
        var error = Assert.Single(scenario.Statistics.Errors);
        Assert.Equal(nameof(InvalidCastException), error.ExceptionType);
        Assert.Equal(2L, error.Count);
        Assert.Equal(TimeSpan.FromMilliseconds(250), error.FirstOccurrence);
        Assert.Equal(TimeSpan.FromMilliseconds(750), error.LastOccurrence);
        Assert.Equal(2L, scenario.CompletionTail.TotalCount);
        Assert.Equal(2L, scenario.CompletionTail.FailedCount);
        var tail = Assert.Single(scenario.CompletionTail.Errors);
        Assert.Equal(nameof(InvalidCastException), tail.ExceptionType);
        Assert.Equal(2L, tail.Count);
        Assert.Equal(TimeSpan.FromSeconds(1), tail.FirstOccurrence);
        Assert.Equal(TimeSpan.FromSeconds(2), tail.LastOccurrence);

        var report = new LoadTestResult
        {
            OverallStatistics = overall,
            CompletionTail = metrics.CompletionTail,
            Scenarios = metrics.Scenarios,
            MeasurementDuration = TimeSpan.FromSeconds(1)
        };
        string console = report.ToString();
        int errorsHeading = console.IndexOf("ERRORS BY SCENARIO", StringComparison.Ordinal);
        Assert.True(errorsHeading >= 0);
        Assert.Contains(failing.Name, console[..errorsHeading]);
        Assert.Contains("failing: InvalidCastException (2)", console[errorsHeading..]);
        Assert.Contains("failing (completion tail): InvalidCastException (2)", console[errorsHeading..]);

        string html = HtmlReportGenerator.Generate(report);
        const string marker = "<script type=\"application/json\" id=\"loadtest-data\">";
        int markerIndex = html.IndexOf(marker, StringComparison.Ordinal);
        Assert.True(markerIndex >= 0);
        int from = markerIndex + marker.Length;
        using var data = JsonDocument.Parse(html[from..html.IndexOf("</script>", from, StringComparison.Ordinal)]);
        var json = data.RootElement;
        var overallJson = json.GetProperty("overall");
        Assert.Equal(3L, overallJson.GetProperty("count").GetInt64());
        Assert.Equal(2L, overallJson.GetProperty("failed").GetInt64());
        Assert.Equal(200d / 3, overallJson.GetProperty("failureRate").GetDouble(), 10);
        Assert.Equal(2L, json.GetProperty("excludedCompletions").GetInt64());
        var scenarios = json.GetProperty("scenarios").EnumerateArray().ToArray();
        Assert.Equal(2, scenarios.Length);
        Assert.Contains(scenarios, row => row.GetProperty("name").GetString() == successful.Name);
        var failingJson = Assert.Single(scenarios, row => row.GetProperty("name").GetString() == failing.Name);
        Assert.Equal(2L, failingJson.GetProperty("stats").GetProperty("failed").GetInt64());
        var rows = json.GetProperty("errors").EnumerateArray().ToArray();
        Assert.Equal(2, rows.Length);
        Assert.All(rows, row =>
        {
            Assert.Equal(nameof(InvalidCastException), row.GetProperty("type").GetString());
            Assert.Equal(2L, row.GetProperty("count").GetInt64());
        });
        Assert.Contains(rows, r =>
            r.GetProperty("name").GetString() == failing.Name &&
            r.GetProperty("kind").GetString() == "Scenario" &&
            r.GetProperty("phase").GetString() == "Measurement");

        Assert.Contains(rows, r =>
            r.GetProperty("name").GetString() == failing.Name &&
            r.GetProperty("kind").GetString() == "Scenario" &&
            r.GetProperty("phase").GetString() == "Completion tail");
    }

    [Fact]
    public async Task Zero_tick_latency_is_valid_for_a_measured_execution()
    {
        using var run = new TestRun();
        var scenario = new TestScenario<int>("fast", 1, _ => Task.CompletedTask);
        var sample = new Measurement(scenario.Id, run.Start, 0);
        run.Collector.AddMeasurement(ref sample);
        var metrics = await run.ReadWindowAsync(1, scenario);
        Assert.Equal(1L, metrics.Overall.SuccessCount);
        Assert.Equal(TimeSpan.Zero, Assert.Single(metrics.Overall.Latency.Top5Min).Duration);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Corrupt_timestamp_and_unknown_id_still_fail_validation(bool invalidTime)
    {
        using var run = new TestRun();
        var scenario = new TestScenario<int>("valid", 1, _ => Task.CompletedTask);
        var sample = new Measurement(invalidTime ? scenario.Id : int.MaxValue, invalidTime ? 0 : run.Start, 0);
        run.Collector.AddMeasurement(ref sample);
        var ex = await Assert.ThrowsAsync<InvalidDataException>(() => run.ReadWindowAsync(1, scenario));
        Assert.Contains(invalidTime ? "before measurement phase" : "Unknown scenario ID", ex.Message);
    }
}
