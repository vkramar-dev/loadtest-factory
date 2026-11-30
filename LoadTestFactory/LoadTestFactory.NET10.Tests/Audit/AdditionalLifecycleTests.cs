using LoadTestFactory.Utilities;

namespace LoadTestFactory.Tests;

[Trait("Category", "Audit")]
public class AdditionalLifecycleTests
{
    [Fact]
    public async Task Stepped_cancellation_while_workers_wait_for_activation_releases_guard()
    {
        var directory = IndependentSupport.Temp("step-cancel");
        using var cts = new CancellationTokenSource();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            var running = LoadTestRunner.RunSteppedLoadAsync([0, 1, 2, 3], 0, 10, 2,
                [new TestScenario<int>("step-cancel", 1, async _ => { entered.TrySetResult(); await Task.Delay(20); })],
                directory.FullName, false, false, cts.Token);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            cts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
            IndependentSupport.AssertNoMeasurementFiles(directory.FullName);
            GlobalState.CaptureState();
            GlobalState.ReleaseState();
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public async Task Disabled_console_and_report_are_silent_and_leave_no_artifacts()
    {
        var directory = IndependentSupport.Temp("silent");
        TextWriter previous = Console.Out;
        using var captured = new StringWriter();
        Console.SetOut(captured);
        try
        {
            var result = await LoadTestRunner.RunAsync(1, 0, 1, _ => Task.Delay(5), directory.FullName, false, false);
            Assert.True(result.OverallStatistics.TotalCount > 0);
            Assert.Empty(captured.ToString());
            Assert.Empty(directory.GetFiles());
        }
        finally { Console.SetOut(previous); directory.Delete(true); }
    }

    [Theory]
    [InlineData(500, 1000, "MEMORY_INSUFFICIENT")]
    [InlineData(1000, 1000, "MEMORY_INSUFFICIENT")]
    [InlineData(1001, 1000, "MEMORY_LOW")]
    public void Memory_diagnostics_warn_at_allocation_boundary(long available, long required, string code)
    {
        var warnings = TestEnvironmentCollector.GetStartupWarnings(new TestEnvironment
        { IsServerGC = true, AvailablePhysicalMemoryBytes = available }, required);
        Assert.Equal(code, Assert.Single(warnings).Code);
    }

    [Fact]
    public void Unknown_environment_capacity_is_not_reported_as_exhausted()
    {
        Assert.Empty(TestEnvironmentCollector.GetStartupWarnings(new TestEnvironment { IsServerGC = true }, 1000));
    }
}
