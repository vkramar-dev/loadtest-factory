using LoadTestFactory.Utilities;

namespace LoadTestFactory.Tests;

public class ScenarioErrorTests
{
    [Fact]
    public async Task Same_call_name_combines_success_and_failure_across_two_scenarios()
    {
        using var run = new TestRun();
        const string call = "shared-call";
        var successful = new TestScenario<int>("successful", 1,
            async _ => await MeasuredCall.AsyncRun(call, () => Task.CompletedTask));
        var failing = new TestScenario<int>("failing", 1,
            async _ => await MeasuredCall.AsyncRun(call, () => throw new ApplicationException()));

        await successful.ExecuteMeasuredAsync(0, run.Collector, long.MaxValue);
        await failing.ExecuteMeasuredAsync(0, run.Collector, long.MaxValue);
        var result = await run.ReadAsync(successful, failing);
        var stats = Assert.Single(result.MeasuredCalls, c => c.Name == call).Statistics;
        Assert.Equal(2L, stats.TotalCount);
        Assert.Equal(1L, stats.FailedCount);
        Assert.Equal(1L, stats.SuccessCount);
        Assert.Equal(2L, result.Overall.TotalCount);
        Assert.Equal(1L, result.Overall.SuccessCount);
        Assert.Equal(1L, result.Overall.FailedCount);
        Assert.Equal(50d, result.Overall.FailureRate);
        Assert.Equal(typeof(ApplicationException).FullName, Assert.Single(result.Overall.Errors).ExceptionType);
        Assert.Equal(1L, Assert.Single(result.Scenarios, s => s.Name == successful.Name).Statistics.SuccessCount);
        Assert.Equal(1L, Assert.Single(result.Scenarios, s => s.Name == failing.Name).Statistics.FailedCount);
    }

    [Fact]
    public async Task Scenario_can_handle_call_exception_and_finish_successfully()
    {
        using var run = new TestRun();
        var scenario = new TestScenario<int>("recovered", 1, async _ =>
        {
            try
            {
                await MeasuredCall.AsyncRun("recoverable", () => throw new ApplicationException());
            }
            catch (ApplicationException) { }
        });

        await scenario.ExecuteMeasuredAsync(0, run.Collector, long.MaxValue);
        var result = await run.ReadAsync(scenario);
        Assert.Equal(1L, result.Overall.SuccessCount);
        Assert.Empty(result.Overall.Errors);
        Assert.Equal(1L, Assert.Single(result.MeasuredCalls, c => c.Name == "recoverable").Statistics.FailedCount);
    }
}
