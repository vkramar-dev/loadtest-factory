using LoadTestFactory.Reports;
using LoadTestFactory.Results;
using System.Globalization;
using System.Text.Json;

namespace LoadTestFactory.Tests;

public class MeasuredCallReportTests
{
    [Fact]
    public void Report_preserves_call_statistics_and_distinguishes_errors_and_tail()
    {
        const string name = "Вызов </script><script>alert(1)</script> & \"";
        var error = new ErrorStatistics
        {
            ExceptionType = "Call<Error>&", Count = 2,
            FirstOccurrence = TimeSpan.FromSeconds(0.25),
            LastOccurrence = TimeSpan.FromSeconds(0.75)
        };
        var tailError = new ErrorStatistics
        {
            ExceptionType = "TailError", Count = 1,
            FirstOccurrence = TimeSpan.FromSeconds(2.1),
            LastOccurrence = TimeSpan.FromSeconds(2.1)
        };
        var stats = new ExecutionStatistics
        {
            TotalCount = 8, SuccessCount = 6, FailedCount = 2, FailureRate = 25,
            Throughput = new ThroughputStatistics { Mean = 4, Min = 3, Peak = 5 },
            Latency = new LatencyStatistics
            {
                MeanNanoseconds = 1234567.25, P50 = TimeSpan.FromTicks(10000),
                P90 = TimeSpan.FromTicks(20000), P95 = TimeSpan.FromTicks(30000),
                P99 = TimeSpan.FromTicks(40000), P999 = TimeSpan.FromTicks(50000)
            },
            Timeline = [new SecondStatistics { Second = 1, SuccessCount = 3, FailedCount = 2,
                TotalLatency = TimeSpan.FromMilliseconds(10), MaxLatency = TimeSpan.FromMilliseconds(3) },
                new SecondStatistics { Second = 2, SuccessCount = 3,
                TotalLatency = TimeSpan.FromMilliseconds(3), MaxLatency = TimeSpan.FromMilliseconds(1) }],
            Errors = [error]
        };
        var result = new LoadTestResult
        {
            MeasurementDuration = TimeSpan.FromSeconds(2),
            OverallStatistics = new ExecutionStatistics { TotalCount = 3, SuccessCount = 3 },
            Scenarios = [new ScenarioResult { Name = name, Weight = 4,
                Statistics = new ExecutionStatistics { Errors = [error] } }],
            MeasuredCalls = [new MeasuredCallResult { Name = name, Statistics = stats,
                CompletionTail = new CompletionTailStatistics { TotalCount = 2, SuccessCount = 1,
                    FailedCount = 1, Errors = [tailError] } },
                new MeasuredCallResult { Name = "empty" }]
        };
        var previousCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            string html = HtmlReportGenerator.Generate(result);
            Assert.DoesNotContain("<script>alert(1)</script>", html);
            using var json = ReadData(html);
            var root = json.RootElement;
            Assert.Equal(3L, root.GetProperty("overall").GetProperty("count").GetInt64());
            var calls = root.GetProperty("calls");
            Assert.Equal(2, calls.GetArrayLength());
            var call = calls[0];
            Assert.Equal(name, call.GetProperty("name").GetString());
            Assert.Equal(2L, call.GetProperty("tailCount").GetInt64());
            Assert.Equal(1L, call.GetProperty("tailFailed").GetInt64());
            var actual = call.GetProperty("stats");
            Assert.Equal(8L, actual.GetProperty("count").GetInt64());
            Assert.Equal(6L, actual.GetProperty("success").GetInt64());
            Assert.Equal(2L, actual.GetProperty("failed").GetInt64());
            Assert.Equal(25d, actual.GetProperty("failureRate").GetDouble());
            Assert.Equal(4d, actual.GetProperty("meanRps").GetDouble());
            var latency = actual.GetProperty("latency");
            Assert.Equal(1234567.25, latency.GetProperty("meanNs").GetDouble());
            Assert.Equal(1000000d, latency.GetProperty("p50Ns").GetDouble());
            Assert.Equal(2000000d, latency.GetProperty("p90Ns").GetDouble());
            Assert.Equal(3000000d, latency.GetProperty("p95Ns").GetDouble());
            Assert.Equal(4000000d, latency.GetProperty("p99Ns").GetDouble());
            Assert.Equal(5000000d, latency.GetProperty("p999Ns").GetDouble());
            Assert.Equal(5d, call.GetProperty("timeline")[0].GetProperty("rps").GetDouble());
            Assert.Equal(2000000d, call.GetProperty("timeline")[0].GetProperty("meanNs").GetDouble());
            Assert.Equal(JsonValueKind.Null, calls[1].GetProperty("stats").GetProperty("latency").GetProperty("p95Ns").ValueKind);
            var errors = root.GetProperty("errors");
            Assert.Equal(3, errors.GetArrayLength());
            Assert.Equal("Scenario", errors[0].GetProperty("kind").GetString());
            Assert.Equal("Measured call", errors[1].GetProperty("kind").GetString());
            Assert.Equal(name, errors[1].GetProperty("name").GetString());
            Assert.Equal(error.ExceptionType, errors[1].GetProperty("type").GetString());
            Assert.Equal(2L, errors[1].GetProperty("count").GetInt64());
            Assert.Equal(0.25, errors[1].GetProperty("firstSeconds").GetDouble());
            Assert.Equal(0.75, errors[1].GetProperty("lastSeconds").GetDouble());
            Assert.Equal("Measurement", errors[1].GetProperty("phase").GetString());
            Assert.Equal("Completion tail", errors[2].GetProperty("phase").GetString());
            Assert.Equal(1L, errors[2].GetProperty("count").GetInt64());
        }
        finally { CultureInfo.CurrentCulture = previousCulture; }
    }

    [Fact]
    public void Report_without_calls_has_empty_call_array()
    {
        using var json = ReadData(HtmlReportGenerator.Generate(new LoadTestResult()));
        Assert.Equal(0, json.RootElement.GetProperty("calls").GetArrayLength());
    }

    [Fact]
    public async Task Runner_writes_call_statistics_and_caught_call_failures()
    {
        DirectoryInfo directory = Directory.CreateTempSubdirectory("lte-call-report-");
        try
        {
            var scenario = new TestScenario<int>("same", 4, async _ =>
            {
                await MeasuredCall.AsyncRun("same", () => Task.Delay(5));
                try
                {
                    await MeasuredCall.AsyncRun("failed", () => Task.FromException(new InvalidOperationException()));
                }
                catch (InvalidOperationException) { }
            });
            var result = await LoadTestRunner.RunAsync([0], 0, 1, [scenario],
                workingDirectory: directory.FullName, consoleOutput: false);
            string html = File.ReadAllText(Assert.Single(directory.GetFiles("*.html")).FullName);
            using var json = ReadData(html);
            var root = json.RootElement;
            Assert.Equal(result.OverallStatistics.TotalCount, root.GetProperty("overall").GetProperty("count").GetInt64());
            Assert.Equal(0L, result.OverallStatistics.FailedCount);
            var calls = root.GetProperty("calls").EnumerateArray().ToArray();
            Assert.Equal(2, calls.Length);
            foreach (var actual in result.MeasuredCalls)
            {
                var item = Assert.Single(calls, c => c.GetProperty("name").GetString() == actual.Name);
                Assert.Equal(actual.Statistics.TotalCount, item.GetProperty("stats").GetProperty("count").GetInt64());
                Assert.Equal(actual.Statistics.FailedCount, item.GetProperty("stats").GetProperty("failed").GetInt64());
                Assert.Equal(actual.CompletionTail.TotalCount, item.GetProperty("tailCount").GetInt64());
            }
            Assert.True(Assert.Single(result.MeasuredCalls, c => c.Name == "failed").Statistics.FailedCount > 0);
            Assert.Contains(root.GetProperty("errors").EnumerateArray(), e =>
                e.GetProperty("kind").GetString() == "Measured call" &&
                e.GetProperty("name").GetString() == "failed" &&
                e.GetProperty("type").GetString() == typeof(InvalidOperationException).FullName);
        }
        finally { directory.Delete(recursive: true); }
    }

    private static JsonDocument ReadData(string html)
    {
        const string openingTag = "<script type=\"application/json\" id=\"loadtest-data\">";
        int start = html.IndexOf(openingTag, StringComparison.Ordinal);
        Assert.True(start >= 0);
        start += openingTag.Length;
        int end = html.IndexOf("</script>", start, StringComparison.Ordinal);
        Assert.True(end > start);
        return JsonDocument.Parse(html[start..end]);
    }
}
