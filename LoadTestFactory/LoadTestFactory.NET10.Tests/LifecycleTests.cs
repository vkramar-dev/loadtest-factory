using LoadTestFactory.Notifications;

namespace LoadTestFactory.Tests;

public class LifecycleTests
{
    [Fact]
    public async Task Sequential_runs_do_not_carry_counts_or_measurement_files()
    {
        var directory = IndependentSupport.Temp("repeat");
        int executions = 0;
        var scenario = new TestScenario<int>("repeat", 1, async _ =>
        {
            Interlocked.Increment(ref executions);
            await Task.Delay(1);
        });
        try
        {
            for (int run = 0; run < 3; ++run)
            {
                executions = 0;
                var result = await LoadTestRunner.RunAsync([0], 0, 1, [scenario],
                    directory.FullName, consoleOutput: false, generateHtmlReport: true);
                long accounted = IndependentSupport.Accounted(result.OverallStatistics, result.CompletionTail);
                
                Assert.Equal(executions, accounted);
                IndependentSupport.AssertNoMeasurementFiles(directory.FullName);
            }
        }
        finally { directory.Delete(true); }
    }

    [Fact(Timeout = 20_000)]
    public async Task Cancellation_during_warmup_releases_the_engine()
    {
        var directory = IndependentSupport.Temp("cancel");
        using var cts = new CancellationTokenSource();
        var running = LoadTestRunner.RunAsync([0, 1], 10, 10,
            [new TestScenario<int>("cancel", 1, _ => Task.Delay(30))],
            directory.FullName, consoleOutput: false, generateHtmlReport: false, cancellationToken: cts.Token);
        try
        {
            await Task.Delay(200);
            cts.Cancel();
            Exception error = await Record.ExceptionAsync(() => running);
            
            Assert.IsAssignableFrom<OperationCanceledException>(error);
            GlobalState.CaptureState();
            GlobalState.ReleaseState();

            int executions = 0;
            var followUp = await LoadTestRunner.RunAsync([0], 0, 1,
                [new TestScenario<int>("after-cancel", 1, _ =>
                {
                    Interlocked.Increment(ref executions);
                    return Task.CompletedTask;
                })],
                directory.FullName, consoleOutput: false, generateHtmlReport: false);
            Assert.Equal(executions, IndependentSupport.Accounted(followUp.OverallStatistics, followUp.CompletionTail));
        }
        catch
        {
            IndependentSupport.ReleaseIfStuck();
            throw;
        }
        finally { directory.Delete(true); }
    }

    [Fact(Timeout = 20_000)]
    public async Task A_second_run_in_the_same_process_is_rejected_without_corrupting_the_first()
    {
        var directory = IndependentSupport.Temp("overlap");
        int executions = 0;
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var scenario = new TestScenario<int>("overlap", 1, async _ =>
        {
            Interlocked.Increment(ref executions);
            started.TrySetResult();
            await Task.Delay(10);
        });

        var running = LoadTestRunner.RunAsync([0, 1], 0, 2, [scenario],
            directory.FullName, consoleOutput: false, generateHtmlReport: false);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Exception error = await Record.ExceptionAsync(() =>
                LoadTestRunner.RunAsync(1, 0, 1, _ => Task.CompletedTask,
                    directory.FullName, consoleOutput: false, generateHtmlReport: false));
            Assert.IsType<InvalidOperationException>(error);

            var result = await running.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(executions, IndependentSupport.Accounted(result.OverallStatistics, result.CompletionTail));
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public async Task A_throwing_progress_subscriber_does_not_change_the_result()
    {
        var directory = IndependentSupport.Temp("subscriber");
        int executions = 0;
        EventHandler<LoadTestProgressEventArgs> handler = (_, _) => throw new InvalidOperationException("subscriber");
        LoadTestRunner.ProgressChanged += handler;
        try
        {
            var result = await LoadTestRunner.RunAsync([0], 0, 1,
                [new TestScenario<int>("subscriber", 1, _ =>
                {
                    Interlocked.Increment(ref executions);
                    return Task.CompletedTask;
                })],
                directory.FullName, consoleOutput: false, generateHtmlReport: false);
            Assert.Equal(executions, IndependentSupport.Accounted(result.OverallStatistics, result.CompletionTail));
        }
        finally
        {
            LoadTestRunner.ProgressChanged -= handler;
            directory.Delete(true);
        }
    }

    [Fact]
    public async Task Console_write_failures_do_not_discard_the_result()
    {
        var directory = IndependentSupport.Temp("console");
        int executions = 0;
        TextWriter original = Console.Out;
        Console.SetOut(new ThrowingTextWriter());
        try
        {
            var result = await LoadTestRunner.RunAsync([0], 0, 1,
                [new TestScenario<int>("console", 1, _ =>
                {
                    Interlocked.Increment(ref executions);
                    return Task.Delay(5);
                })],
                directory.FullName, consoleOutput: true, generateHtmlReport: false);
            Assert.Equal(executions, IndependentSupport.Accounted(result.OverallStatistics, result.CompletionTail));
        }
        finally
        {
            Console.SetOut(original);
            directory.Delete(true);
        }
    }

    [Fact]
    public async Task Null_working_directory_uses_local_app_data_and_deletes_measurement_files()
    {
        string root = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "LoadTest_Factory");
        var before = new HashSet<string>(
            Directory.Exists(root) ? Directory.GetFiles(root) : [],
            StringComparer.OrdinalIgnoreCase);
        int executions = 0;
        try
        {
            var result = await LoadTestRunner.RunAsync(1, 0, 1, _ =>
            {
                Interlocked.Increment(ref executions);
                return Task.CompletedTask;
            }, workingDirectory: null, consoleOutput: false, generateHtmlReport: true);

            Assert.Equal(executions, IndependentSupport.Accounted(result.OverallStatistics, result.CompletionTail));
            string[] created = Directory.GetFiles(root).Where(file => !before.Contains(file)).ToArray();
            
            Assert.Contains(created, file => file.EndsWith(".html", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(created, file => file.EndsWith(".bin", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                foreach (string file in Directory.GetFiles(root))
                {
                    if (!before.Contains(file))
                    {
                        try { File.Delete(file); } catch { }
                    }
                }
            }
        }
    }

    [Fact]
    public async Task A_relative_working_directory_is_usable()
    {
        string previous = Directory.GetCurrentDirectory();
        string root = IndependentSupport.Temp("cwd").FullName;
        Directory.SetCurrentDirectory(root);
        int executions = 0;
        try
        {
            var result = await LoadTestRunner.RunAsync([0], 0, 1,
                [new TestScenario<int>("relative", 1, _ =>
                {
                    Interlocked.Increment(ref executions);
                    return Task.CompletedTask;
                })],
                "relative-run", consoleOutput: false, generateHtmlReport: false);
            Assert.Equal(executions, IndependentSupport.Accounted(result.OverallStatistics, result.CompletionTail));
            IndependentSupport.AssertNoMeasurementFiles(Path.Combine(root, "relative-run"));
        }
        finally
        {
            Directory.SetCurrentDirectory(previous);
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task Synchronous_blocking_workers_still_return_exact_counts()
    {
        var directory = IndependentSupport.Temp("sync");
        int executions = 0;
        var scenario = new TestScenario<int>("sync", 1, _ =>
        {
            Thread.Sleep(20);
            Interlocked.Increment(ref executions);
            return Task.CompletedTask;
        });

        try
        {
            var result = await LoadTestRunner.RunAsync([0, 1, 2, 3], 0, 1, [scenario],
                directory.FullName, consoleOutput: false, generateHtmlReport: false);
            Assert.Equal(executions, IndependentSupport.Accounted(result.OverallStatistics, result.CompletionTail));
            Assert.True(executions >= 4);
        }
        finally { directory.Delete(true); }
    }
}
