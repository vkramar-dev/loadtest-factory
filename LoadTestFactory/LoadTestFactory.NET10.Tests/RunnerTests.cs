using LoadTestFactory.Measurements;

namespace LoadTestFactory.Tests;

public class RunnerTests
{
    [Fact]
    public async Task Public_runner_reports_scenario_errors_and_awaited_call_failures()
    {
        const string callName = "runner.call";
        int calls = 0;
        var scenario = new TestScenario<int>("runner.scenario", 1, async _ =>
            await MeasuredCall.AsyncRun(callName, async () =>
            {
                calls++;
                await Task.Delay(5);
                throw new ApplicationException();
            }));
        DirectoryInfo directory = Directory.CreateTempSubdirectory("lte-runner-");
        TextWriter previous = Console.Out;
        using var captured = new StringWriter();
        Console.SetOut(captured);
        try
        {
            var report = await LoadTestRunner.RunAsync(new[] { 0 }, 0, 1, [scenario],
                workingDirectory: directory.FullName, consoleOutput: true);
            var outer = Assert.Single(report.Scenarios);
            var inner = Assert.Single(report.MeasuredCalls, c => c.Name == callName);
            Assert.True(calls > 0);
            Assert.Equal((long)calls, outer.Statistics.TotalCount + outer.CompletionTail.TotalCount);
            Assert.Equal((long)calls, outer.Statistics.FailedCount + outer.CompletionTail.FailedCount);
            Assert.Equal(0L, outer.Statistics.SuccessCount + outer.CompletionTail.SuccessCount);
            Assert.Equal(outer.Statistics.TotalCount, report.OverallStatistics.TotalCount);
            Assert.Equal(outer.Statistics.FailedCount, report.OverallStatistics.FailedCount);
            Assert.Equal(outer.CompletionTail.TotalCount, report.CompletionTail.TotalCount);
            Assert.Equal(outer.CompletionTail.FailedCount, report.CompletionTail.FailedCount);
            if (outer.Statistics.TotalCount > 0)
                Assert.Equal(100d, report.OverallStatistics.FailureRate);

            // The nested call and its parent may finish on opposite sides of the deadline.
            var errors = outer.Statistics.Errors.Concat(outer.CompletionTail.Errors).ToArray();
            Assert.NotEmpty(errors);
            Assert.All(errors, e => Assert.Equal(typeof(ApplicationException).FullName, e.ExceptionType));
            Assert.Equal((long)calls, errors.Sum(e => e.Count));
            Assert.Equal((long)calls, inner.Statistics.TotalCount + inner.CompletionTail.TotalCount);
            Assert.Equal((long)calls, inner.Statistics.FailedCount + inner.CompletionTail.FailedCount);
            Assert.Equal(0L, inner.Statistics.SuccessCount + inner.CompletionTail.SuccessCount);
            Assert.Contains("ERRORS BY SCENARIO", report.ToString());
            long measurements = 2L * calls;
            Assert.Contains("[Processing ]", captured.ToString());
            Assert.Contains($"{measurements:N0} / {measurements:N0} ({100.0:F2}%)", captured.ToString());
            Assert.Single(directory.GetFiles("*.html"));
        }
        finally
        {
            Console.SetOut(previous);
            directory.Delete(recursive: true);
        }
    }
    private sealed class WorkerContext
    {
        public int WarmupA;
        public int WarmupB;
        public int MeasurementA;
        public int MeasurementB;
    }

    [Fact]
    public async Task Each_worker_keeps_its_context_across_scenarios_and_phases()
    {
        WorkerContext[] contexts = [new(), new()];
        TestScenario<WorkerContext>[] scenarios =
        [
            new("context-a", 1, async context =>
            {
                if (MetricsCollector.Current.Value == null)
                    context.WarmupA++;
                else
                    context.MeasurementA++;
                await Task.Delay(10);
            }),
            new("context-b", 1, async context =>
            {
                if (MetricsCollector.Current.Value == null)
                    context.WarmupB++;
                else
                    context.MeasurementB++;
                await Task.Delay(10);
            })
        ];

        DirectoryInfo directory = Directory.CreateTempSubdirectory("lte-contexts-");
        try
        {
            var report = await LoadTestRunner.RunAsync(contexts, 1, 1, scenarios,
                workingDirectory: directory.FullName, consoleOutput: false);
            Assert.Equal(contexts.Length, report.ParallelAmount);
            Assert.All(contexts, context =>
            {
                Assert.True(context.WarmupA > 0);
                Assert.True(context.WarmupB > 0);
                Assert.True(context.MeasurementA > 0);
                Assert.True(context.MeasurementB > 0);
            });
            Assert.Equal(0L, report.OverallStatistics.FailedCount);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Single_handler_receives_value_type_contexts()
    {
        int[] contexts = [10, 20];
        var received = new System.Collections.Concurrent.ConcurrentDictionary<int, int>();
        DirectoryInfo directory = Directory.CreateTempSubdirectory("lte-values-");

        TestScenario<int>[] scenarios =
        [
            new("Test Scenario", 1, async context =>
            {
                received.AddOrUpdate(context, 1, (_, count) => count + 1);
                await Task.Delay(10);
            })
        ];

        try
        {
            var report = await LoadTestRunner.RunAsync<int>(contexts, 0, 1, scenarios,
                workingDirectory: directory.FullName, consoleOutput: false);

            Assert.Equal(contexts, received.Keys.OrderBy(value => value).ToArray());
            Assert.Equal(contexts.Length, report.ParallelAmount);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Null_context_array_is_rejected()
    {
        TestScenario<int>[] scenarios = [new("Test Scenario", 1, _ => Task.CompletedTask)];

        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            LoadTestRunner.RunAsync<int>(null, 0, 1, scenarios, consoleOutput: false));
    }

    [Fact]
    public async Task Empty_context_array_is_rejected()
    {
        TestScenario<int>[] scenarios = [new("Test Scenario", 1, _ => Task.CompletedTask)];

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            LoadTestRunner.RunAsync(Array.Empty<int>(), 0, 1, scenarios, consoleOutput: false));
    }

    [Fact]
    public void Global_run_guard_and_scenario_ids_are_shared_between_context_types()
    {
        var first = new TestScenario<int>("int", 1, _ => Task.CompletedTask);
        var second = new TestScenario<string>("string", 1, _ => Task.CompletedTask);
        Assert.NotEqual(first.Id, second.Id);

        GlobalState.CaptureState();
        try
        {
            Assert.Throws<InvalidOperationException>(() => GlobalState.CaptureState());
        }
        finally
        {
            GlobalState.ReleaseState();
        }
    }
}
