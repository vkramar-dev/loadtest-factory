using LoadTestFactory.Notifications;

namespace LoadTestFactory;

public static class LoadTestRunner
{
    public static event EventHandler<LoadTestProgressEventArgs> ProgressChanged;

    public static Task<LoadTestResult> RunAsync(
        int workerCount,
        int warmupInSeconds,
        int durationInSeconds,
        TestHandler<int> scenario,
        string workingDirectory = null,
        bool consoleOutput = true,
        bool generateHtmlReport = true,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(workerCount, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(workerCount, GlobalState.MaxWorkers);

        return LoadTestRunner.RunAsync(
            Enumerable.Range(0, workerCount).ToArray(),
            warmupInSeconds,
            durationInSeconds,
            new TestScenario<int>[] { new TestScenario<int>("Test Scenario", 1, scenario) },
            workingDirectory,
            consoleOutput,
            generateHtmlReport,
            cancellationToken);
    }

    public static async Task<LoadTestResult> RunAsync<T>(
        T[] workerContexts,
        int warmupInSeconds,
        int durationInSeconds,
        TestScenario<T>[] scenarios,
        string workingDirectory = null,
        bool consoleOutput = true,
        bool generateHtmlReport = true,
        CancellationToken cancellationToken = default)
    {
        GlobalState.CaptureState();
        
        LoadTestContext<T> ctx = null;

        try
        {
            ctx = new LoadTestContext<T>(workerContexts, warmupInSeconds, durationInSeconds,
                scenarios, workingDirectory, consoleOutput, generateHtmlReport, cancellationToken);

            ctx.InitializeAndStartApp();

            ctx.StartMonitoringGC();

            ctx.CalibrateTimestamps();
            long measurementStartTimestamp = ctx.MeasurementStartTimestamp;
            long measurementEndTimestamp = ctx.MeasurementEndTimestamp;

            ctx.StartProgressMonitor();

            ParallelOptions options = new()
            {
                MaxDegreeOfParallelism = workerContexts.Length,
                CancellationToken = cancellationToken,
            };

            await Parallel.ForAsync<int>(0, workerContexts.Length, options, async (i, ct) =>
            {
                T context = workerContexts[i];
                var iterator = ctx.ScenarioSchedule.GetIterator();

                while (!ct.IsCancellationRequested)
                {
                    if (Stopwatch.GetTimestamp() >= measurementStartTimestamp)
                        break;

                    TestScenario<T> scenario = iterator.Next();
                    await scenario.ExecuteSafeAsync(context);
                }

                MetricsCollector currentCollector = ctx.Collectors[i % GlobalState.MaxCollectors];
                MetricsCollector.Current.Value = currentCollector;

                while (!ct.IsCancellationRequested)
                {
                    if (Stopwatch.GetTimestamp() >= measurementEndTimestamp)
                        break;

                    TestScenario<T> scenario = iterator.Next();
                    await scenario.ExecuteMeasuredAsync(context, currentCollector, measurementEndTimestamp);
                }
            });

            // Workers are finished. A completion after the configured measurement
            // end is stored in CompletionTail, not the normal statistics.
            await ctx.ProgressMonitor.CompleteAsync();

            ctx.ProgressMonitor = null; // CompleteAsync already disposed its timer.

            ctx.AddWarningsIfExists();

            await ctx.CompleteCollectors();

            LoadTestResult result = await ctx.CompileLoadTestResult();

            ctx.WriteResultIntoConsole();

            ctx.SaveReportResult(result);

            return result;
        }
        catch (Exception ex)
        {
            DiagnosticLogger.Write(ex, GlobalState.PathToFolder ?? workingDirectory);
            throw;
        }
        finally
        {
            try
            {
                if (ctx != null)
                    await ctx.CleanUp();
            }
            finally
            {
                GlobalState.ReleaseState();
            }
        }
    }

    public static async Task<SteppedLoadTestResult> RunSteppedLoadAsync<T>(
        T[] workerContexts,
        int warmupInSeconds,
        int durationInSeconds,
        int stepCount,
        TestScenario<T>[] scenarios,
        string workingDirectory = null,
        bool consoleOutput = true,
        bool generateHtmlReport = true,
        CancellationToken cancellationToken = default)
    {
        GlobalState.CaptureState();

        LoadTestContext<T> ctx = null;

        try
        {
            ctx = new LoadTestContext<T>(workerContexts, warmupInSeconds, durationInSeconds,
                scenarios, workingDirectory, consoleOutput, generateHtmlReport, cancellationToken);

            ctx.InitializeAndStartApp(stepCount);

            ctx.StartMonitoringGC();

            ctx.CalibrateTimestamps();
            long measurementStartTimestamp = ctx.MeasurementStartTimestamp;
            long measurementEndTimestamp = ctx.MeasurementEndTimestamp;

            ctx.StartProgressMonitor();

            int[] delays = LoadTestContext<T>.BuildWorkerActivationOffsets(
                workerContexts.Length, stepCount, durationInSeconds);

            ParallelOptions options = new()
            {
                MaxDegreeOfParallelism = workerContexts.Length,
                CancellationToken = cancellationToken,
            };

            await Parallel.ForAsync<int>(0, workerContexts.Length, options, async (i, ct) =>
            {
                T context = workerContexts[i];
                var iterator = ctx.ScenarioSchedule.GetIterator();

                while (!ct.IsCancellationRequested)
                {
                    if (Stopwatch.GetTimestamp() >= measurementStartTimestamp)
                        break;

                    TestScenario<T> scenario = iterator.Next();
                    await scenario.ExecuteSafeAsync(context);
                }

                MetricsCollector currentCollector = ctx.Collectors[i % GlobalState.MaxCollectors];
                MetricsCollector.Current.Value = currentCollector;

                long activationTimestamp = measurementStartTimestamp + delays[i] * Stopwatch.Frequency;
                long remainingTicks = activationTimestamp - Stopwatch.GetTimestamp();

                if (remainingTicks > 0)
                {
                    await Task.Delay(
                        TimeSpan.FromSeconds((double)remainingTicks / Stopwatch.Frequency),
                        ct);
                }

                while (!ct.IsCancellationRequested)
                {
                    if (Stopwatch.GetTimestamp() >= measurementEndTimestamp)
                        break;

                    TestScenario<T> scenario = iterator.Next();
                    await scenario.ExecuteMeasuredAsync(context, currentCollector, measurementEndTimestamp);
                }
            });

            // Workers are finished. A completion after the configured measurement
            // end is stored in CompletionTail, not the normal statistics.
            await ctx.ProgressMonitor.CompleteAsync();

            ctx.ProgressMonitor = null; // CompleteAsync already disposed its timer.

            ctx.AddWarningsIfExists();

            await ctx.CompleteCollectors();

            SteppedLoadTestResult result = await ctx.CompileSteppedLoadTestResult(stepCount);
            ctx.WriteResultIntoConsole(result);
            ctx.SaveReportResult(result);
            return result;
        }
        catch (Exception ex)
        {
            DiagnosticLogger.Write(ex, GlobalState.PathToFolder ?? workingDirectory);
            throw;
        }
        finally
        {
            try
            {
                if (ctx != null)
                    await ctx.CleanUp();
            }
            finally
            {
                GlobalState.ReleaseState();
            }
        }
    }

    // Event invocation and subscriber isolation belong to LoadTestProgressMonitor.
    internal static EventHandler<LoadTestProgressEventArgs> GetProgressChangedSubscribers() => ProgressChanged;
}
