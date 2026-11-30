using System.Data;

namespace LoadTestFactory.Tests;

public class ApiValidationTests
{
    [Fact]
    public async Task Null_context_array_is_rejected_and_releases_the_run_lock()
    {
        await IndependentSupport.RejectAndRelease<ArgumentNullException>(() =>
            LoadTestRunner.RunAsync<int>(null, 0, 1, [Scenario()], consoleOutput: false, generateHtmlReport: false));
    }

    [Fact]
    public async Task Empty_context_array_is_rejected_and_releases_the_run_lock()
    {
        await IndependentSupport.RejectAndRelease<ArgumentOutOfRangeException>(() =>
            LoadTestRunner.RunAsync(Array.Empty<int>(), 0, 1, [Scenario()], consoleOutput: false, generateHtmlReport: false));
    }

    [Fact]
    public async Task Worker_count_above_three_million_is_rejected()
    {
        var dir = IndependentSupport.Temp("workers");
        try
        {
            await IndependentSupport.RejectAndRelease<ArgumentOutOfRangeException>(() =>
                LoadTestRunner.RunAsync(new int[3_000_001], 0, 1, [Scenario()],
                    dir.FullName, consoleOutput: false, generateHtmlReport: false));
        }
        finally { dir.Delete(true); }
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(3_601)]
    public async Task Warmup_outside_zero_to_one_hour_is_rejected(int warmup)
    {
        await IndependentSupport.RejectAndRelease<ArgumentOutOfRangeException>(() =>
            LoadTestRunner.RunAsync([0], warmup, 1, [Scenario()], consoleOutput: false, generateHtmlReport: false));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(86_401)]
    public async Task Duration_outside_one_second_to_one_day_is_rejected(int duration)
    {
        await IndependentSupport.RejectAndRelease<ArgumentOutOfRangeException>(() =>
            LoadTestRunner.RunAsync([0], 0, duration, [Scenario()], consoleOutput: false, generateHtmlReport: false));
    }

    [Fact]
    public async Task Null_scenario_array_is_rejected()
    {
        await IndependentSupport.RejectAndRelease<ArgumentNullException>(() =>
            LoadTestRunner.RunAsync<int>([0], 0, 1, null, consoleOutput: false, generateHtmlReport: false));
    }

    [Fact]
    public async Task Empty_scenario_array_is_rejected()
    {
        await IndependentSupport.RejectAndRelease<ArgumentException>(() =>
            LoadTestRunner.RunAsync([0], 0, 1, Array.Empty<TestScenario<int>>(),
                consoleOutput: false, generateHtmlReport: false));
    }

    [Fact]
    public async Task Null_scenario_element_is_rejected()
    {
        await IndependentSupport.RejectAndRelease<ArgumentNullException>(() =>
            LoadTestRunner.RunAsync([0], 0, 1, new TestScenario<int>[] { null },
                consoleOutput: false, generateHtmlReport: false));
    }

    [Fact]
    public async Task More_than_100_scenarios_is_rejected()
    {
        TestScenario<int>[] scenarios = Enumerable.Range(0, 101)
            .Select(i => new TestScenario<int>("s" + i, 1, _ => Task.CompletedTask))
            .ToArray();
        await IndependentSupport.RejectAndRelease<ArgumentOutOfRangeException>(() =>
            LoadTestRunner.RunAsync([0], 0, 1, scenarios, consoleOutput: false, generateHtmlReport: false));
    }

    [Fact]
    public async Task Duplicate_scenario_names_are_rejected()
    {
        TestScenario<int>[] scenarios =
        [
            new("Same", 1, _ => Task.CompletedTask),
            new("Same", 2, _ => Task.CompletedTask)
        ];
        await IndependentSupport.RejectAndRelease<DuplicateNameException>(() =>
            LoadTestRunner.RunAsync([0], 0, 1, scenarios, consoleOutput: false, generateHtmlReport: false));
    }

    [Fact]
    public async Task Scenario_names_are_case_sensitive()
    {
        var dir = IndependentSupport.Temp("case");
        try
        {
            TestScenario<int>[] scenarios =
            [
                new("Alpha", 1, _ => Task.CompletedTask),
                new("alpha", 1, _ => Task.CompletedTask)
            ];
            var result = await LoadTestRunner.RunAsync([0], 0, 1, scenarios,
                dir.FullName, consoleOutput: false, generateHtmlReport: false);
            Assert.Equal(2, result.Scenarios.Count);
            Assert.True(IndependentSupport.Accounted(result.OverallStatistics, result.CompletionTail) > 0);
        }
        finally { dir.Delete(true); }
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Blank_working_directory_is_rejected(string directory)
    {
        await IndependentSupport.RejectAndRelease<ArgumentException>(() =>
            LoadTestRunner.RunAsync([0], 0, 1, [Scenario()], directory, consoleOutput: false, generateHtmlReport: false));
    }

    [Fact]
    public async Task Simple_overload_rejects_a_non_positive_worker_count()
    {
        await IndependentSupport.RejectAndRelease<ArgumentOutOfRangeException>(() =>
            LoadTestRunner.RunAsync(0, 0, 1, _ => Task.CompletedTask, consoleOutput: false, generateHtmlReport: false));
        await IndependentSupport.RejectAndRelease<ArgumentOutOfRangeException>(() =>
            LoadTestRunner.RunAsync(-3, 0, 1, _ => Task.CompletedTask, consoleOutput: false, generateHtmlReport: false));
    }

    [Fact]
    public async Task Simple_overload_rejects_a_null_handler_without_sticking_the_lock()
    {
        await IndependentSupport.RejectAndRelease<ArgumentNullException>(() =>
            LoadTestRunner.RunAsync(1, 0, 1, null, consoleOutput: false, generateHtmlReport: false));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-4)]
    [InlineData(101)]
    public void Scenario_weight_outside_1_to_100_is_rejected(int weight)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new TestScenario<int>("w", weight, _ => Task.CompletedTask));
    }

    [Fact]
    public void Scenario_name_limits_are_enforced_at_construction()
    {
        Assert.Throws<ArgumentNullException>(() => new TestScenario<int>(null, 1, _ => Task.CompletedTask));
        Assert.Throws<ArgumentException>(() => new TestScenario<int>("", 1, _ => Task.CompletedTask));
        Assert.Throws<ArgumentNullException>(() => new TestScenario<int>("ok", 1, null));

        var tooLong = Assert.Throws<ArgumentOutOfRangeException>(() =>
            new TestScenario<int>(new string('n', 101), 1, _ => Task.CompletedTask));
        Assert.Equal("name", tooLong.ParamName);

        var accepted = new TestScenario<int>(new string('n', 100), 1, _ => Task.CompletedTask);
        Assert.Equal(100, accepted.Name.Length);
    }

    [Theory]
    [InlineData(1, 10, 4)]
    [InlineData(21, 10, 4)]
    [InlineData(3, 10, 2)]
    public async Task Stepped_configuration_rejects_invalid_step_counts(int steps, int duration, int workers)
    {
        int[] contexts = Enumerable.Range(0, workers).ToArray();
        await IndependentSupport.RejectAndRelease<ArgumentOutOfRangeException>(() =>
            LoadTestRunner.RunSteppedLoadAsync(contexts, 0, duration, steps, [Scenario()],
                consoleOutput: false, generateHtmlReport: false));
    }

    [Fact]
    public async Task Stepped_configuration_rejects_a_step_shorter_than_five_seconds()
    {
        await IndependentSupport.RejectAndRelease<ArgumentException>(() =>
            LoadTestRunner.RunSteppedLoadAsync([0, 1], 0, 9, 2, [Scenario()],
                consoleOutput: false, generateHtmlReport: false));
    }

    [Fact]
    public async Task Already_cancelled_token_does_not_stick_the_run_lock()
    {
        var dir = IndependentSupport.Temp("precancel");
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        try
        {
            Exception error = await Record.ExceptionAsync(() =>
                LoadTestRunner.RunAsync([0], 0, 1, [Scenario()],
                    dir.FullName, consoleOutput: false, generateHtmlReport: false, cancellationToken: cts.Token));
            Assert.IsAssignableFrom<OperationCanceledException>(error);
            GlobalState.CaptureState();
            GlobalState.ReleaseState();
            IndependentSupport.AssertNoMeasurementFiles(dir.FullName);
        }
        catch
        {
            IndependentSupport.ReleaseIfStuck();
            throw;
        }
        finally { dir.Delete(true); }
    }

    private static TestScenario<int> Scenario() => new("valid", 1, _ => Task.CompletedTask);
}
