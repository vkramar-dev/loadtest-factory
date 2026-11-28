using LoadTestFactory.Results;

namespace LoadTestFactory.Tests;

public class ReportOutputTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Runner_can_disable_html_report(bool useSimpleOverload)
    {
        DirectoryInfo directory = Directory.CreateTempSubdirectory("lte-no-report-");
        try
        {
            TestHandler<int> handler = _ => Task.Delay(5);
            LoadTestResult result = useSimpleOverload
                ? await LoadTestRunner.RunAsync(1, 0, 1, handler,
                    workingDirectory: directory.FullName, consoleOutput: false,
                    generateHtmlReport: false)
                : await LoadTestRunner.RunAsync(new[] { 0 }, 0, 1,
                    [new TestScenario<int>("no-report", 1, handler)],
                    workingDirectory: directory.FullName, consoleOutput: false,
                    generateHtmlReport: false);

            Assert.True(result.OverallStatistics.TotalCount + result.CompletionTail.TotalCount > 0);
            Assert.Equal(0L, result.OverallStatistics.FailedCount + result.CompletionTail.FailedCount);
            Assert.Empty(directory.GetFiles("*.html"));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Report_generation_failure_is_isolated_and_logged_only_when_enabled(bool generateHtmlReport)
    {
        DirectoryInfo directory = Directory.CreateTempSubdirectory("lte-report-error-");
        GlobalState.CaptureState();
        try
        {
            GlobalState.SetPathToFolder(directory.FullName);
            var context = new LoadTestContext<int>([0], 0, 1,
                [new TestScenario<int>("report-error", 1, _ => Task.CompletedTask)],
                directory.FullName, false, generateHtmlReport, default);

            // JSON serialization rejects non-finite numbers. This injects a
            // deterministic report generation failure without running a workload.
            var result = new LoadTestResult
            {
                OverallStatistics = new ExecutionStatistics { FailureRate = double.NaN }
            };

            context.SaveReportResult(result);

            Assert.Empty(directory.GetFiles("*.html"));
            if (generateHtmlReport)
                Assert.Single(directory.GetFiles("log_*.txt"));
            else
                Assert.Empty(directory.GetFiles("log_*.txt"));
        }
        finally
        {
            GlobalState.ReleaseState();
            directory.Delete(recursive: true);
        }
    }
}
