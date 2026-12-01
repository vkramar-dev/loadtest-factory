using LoadTestFactory.Reports;
using LoadTestFactory.Results;
using System.Text.Json;

namespace LoadTestFactory.Tests;

public class SteppedReportTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Stepped_runner_respects_report_output_and_preserves_results(bool generateHtmlReport)
    {
        DirectoryInfo directory = Directory.CreateTempSubdirectory("lte-stepped-report-");
        TextWriter previous = Console.Out;
        using var captured = new StringWriter();
        Console.SetOut(captured);
        try
        {
            var scenario = new TestScenario<int>("<script>scenario</script>", 4,
                async _ => await MeasuredCall.AsyncRun("inner<&>", () => Task.Delay(5)));
            var result = await LoadTestRunner.RunSteppedLoadAsync([0, 1], 0, 10, 2, [scenario],
                workingDirectory: directory.FullName, consoleOutput: generateHtmlReport,
                generateHtmlReport: generateHtmlReport);
            Assert.Equal(2, result.Steps.Count);
            Assert.All(result.Steps, step => Assert.True(step.OverallStatistics.TotalCount > 0));
            if (!generateHtmlReport)
            {
                Assert.Empty(directory.GetFiles("*.html"));
                Assert.Empty(captured.ToString());
                return;
            }

            long measurements = result.Steps.Sum(step =>
                step.OverallStatistics.TotalCount + step.CompletionTail.TotalCount +
                step.StabilizationScenarioCount + step.StabilizationMeasuredCallCount +
                step.MeasuredCalls.Sum(call => call.Statistics.TotalCount + call.CompletionTail.TotalCount));
            Assert.Contains("[Processing ]", captured.ToString());
            Assert.Contains($"{measurements:N0} / {measurements:N0} ({100.0:F2}%)", captured.ToString());

            string html = File.ReadAllText(Assert.Single(directory.GetFiles("*.html")).FullName);
            Assert.DoesNotContain("<script>scenario</script>", html);
            using var json = ReadData(html);
            var steps = json.RootElement.GetProperty("steps");
            Assert.Equal(result.Steps.Count, steps.GetArrayLength());
            for (int i = 0; i < result.Steps.Count; ++i)
            {
                var actual = result.Steps[i];
                var item = steps[i];
                Assert.Equal(actual.ParallelAmount, item.GetProperty("workers").GetInt32());
                Assert.Equal(actual.MeasurementDuration.TotalSeconds, item.GetProperty("measurementSeconds").GetDouble());
                Assert.Equal(actual.StabilizationScenarioCount, item.GetProperty("stabilizationScenarios").GetInt64());
                Assert.Equal(actual.OverallStatistics.TotalCount, item.GetProperty("overall").GetProperty("count").GetInt64());
                Assert.Equal(actual.OverallStatistics.Throughput.Mean, item.GetProperty("overall").GetProperty("meanRps").GetDouble());
                Assert.Equal(actual.CompletionTail.TotalCount, item.GetProperty("tail").GetProperty("count").GetInt64());
                Assert.Equal(scenario.Name, item.GetProperty("scenarios")[0].GetProperty("name").GetString());
                Assert.Equal(4, item.GetProperty("scenarios")[0].GetProperty("weight").GetInt32());
                Assert.Equal("inner<&>", item.GetProperty("calls")[0].GetProperty("name").GetString());
                Assert.Equal(actual.MeasuredCalls[0].Statistics.TotalCount,
                    item.GetProperty("calls")[0].GetProperty("stats").GetProperty("count").GetInt64());
                Assert.Equal(actual.OverallStatistics.TotalCount,
                    item.GetProperty("timeline").EnumerateArray().Sum(p => p.GetProperty("count").GetInt64()));
            }
        }
        finally { Console.SetOut(previous); directory.Delete(recursive: true); }
    }

    [Fact]
    public void Empty_windows_and_partial_timeline_buckets_are_preserved()
    {
        var result = new SteppedLoadTestResult
        {
            Steps = [new LoadTestStepResult
            {
                StepNumber = 1,
                MeasurementDuration = TimeSpan.FromSeconds(4.8),
                OverallStatistics = new ExecutionStatistics
                {
                    TotalCount = 8,
                    Timeline = Enumerable.Range(1, 5).Select(i => new SecondStatistics
                    {
                        Second = i, SuccessCount = i == 5 ? 8 : 0
                    }).ToArray()
                }
            }, new LoadTestStepResult { StepNumber = 2 }]
        };
        using var json = ReadData(HtmlReportGenerator.Generate(result));
        var steps = json.RootElement.GetProperty("steps");
        var lastBucket = steps[0].GetProperty("timeline")[4];
        Assert.Equal(4.8, lastBucket.GetProperty("to").GetDouble());
        Assert.Equal(10, lastBucket.GetProperty("rps").GetDouble(), 8);
        Assert.Equal(JsonValueKind.Null, steps[1].GetProperty("overall").GetProperty("latency").GetProperty("p95Ns").ValueKind);
    }

    [Fact]
    public void Stepped_errors_keep_operation_kind_and_phase()
    {
        var error = new ErrorStatistics { ExceptionType = "TimeoutException", Count = 2 };
        var result = new SteppedLoadTestResult
        {
            Steps = [new LoadTestStepResult
            {
                Scenarios = [new ScenarioResult { Name = "same", Statistics = new ExecutionStatistics { Errors = [error] } }],
                MeasuredCalls = [new MeasuredCallResult { Name = "same", CompletionTail = new CompletionTailStatistics { Errors = [error] } }],
                StabilizationErrors = [new LoadStepError { Name = "same", IsMeasuredCall = true, Error = error }]
            }]
        };
        using var json = ReadData(HtmlReportGenerator.Generate(result));
        var errors = json.RootElement.GetProperty("steps")[0].GetProperty("errors");
        Assert.Equal(3, errors.GetArrayLength());
        Assert.Equal("Scenario", errors[0].GetProperty("kind").GetString());
        Assert.Equal("Measurement", errors[0].GetProperty("phase").GetString());
        Assert.Equal("Measured call", errors[1].GetProperty("kind").GetString());
        Assert.Equal("Completion tail", errors[1].GetProperty("phase").GetString());
        Assert.Equal("Stabilization", errors[2].GetProperty("phase").GetString());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Stepped_report_failure_is_logged_only_when_enabled(bool enabled)
    {
        DirectoryInfo directory = Directory.CreateTempSubdirectory("lte-stepped-report-error-");
        GlobalState.CaptureState();
        try
        {
            GlobalState.SetPathToFolder(directory.FullName);
            var context = new LoadTestContext<int>([0], 0, 5,
                [new TestScenario<int>("error", 1, _ => Task.CompletedTask)],
                directory.FullName, false, enabled, default);
            context.SaveReportResult(new SteppedLoadTestResult
            {
                Steps = [new LoadTestStepResult { OverallStatistics = new ExecutionStatistics { FailureRate = double.NaN } }]
            });
            Assert.Empty(directory.GetFiles("*.html"));
            if (enabled) Assert.Single(directory.GetFiles("log_*.txt"));
            else Assert.Empty(directory.GetFiles("log_*.txt"));
        }
        finally
        {
            GlobalState.ReleaseState();
            directory.Delete(recursive: true);
        }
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
