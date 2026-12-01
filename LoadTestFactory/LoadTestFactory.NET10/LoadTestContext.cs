using LoadTestFactory.Metrics;
using LoadTestFactory.Notifications;
using LoadTestFactory.Reports;
using System.Collections.Concurrent;
using System.Data;

namespace LoadTestFactory;

internal static class GlobalState
{
    internal const int MaxWorkers = 3_000_000;

    internal const int MaxCollectors = 1000;

    internal readonly static ConcurrentDictionary<string, int> MeasuredCallIds = new();

    internal static string PathToFolder { get; private set; }

    private const string MutexName = "LoadTestEngine";

    private static Mutex InstanceMutex;

    private static int IdCounter;

    private static int State;

    internal static void CaptureState()
    {
        if (Interlocked.CompareExchange(ref State, 1, 0) != 0)
            throw new InvalidOperationException(
                "Another load test is already running.");

        try
        {
            Mutex mutex = new(
                false,
                MutexName,
                new NamedWaitHandleOptions
                {
                    CurrentUserOnly = false,
                    CurrentSessionOnly = false
                },
                out bool createdNew);

            if (!createdNew)
            {
                mutex.Dispose();

                throw new InvalidOperationException(
                    "Another load test is already running.");
            }

            InstanceMutex = mutex;
        }
        catch
        {
            Interlocked.Exchange(ref State, 0);
            throw;
        }
    }

    internal static void SetPathToFolder(string pathToFolder)
    {
        PathToFolder = pathToFolder;
    }

    internal static int AllocateId() => Interlocked.Increment(ref IdCounter);

    internal static void ReleaseState()
    {
        try
        {
            PathToFolder = null;
            MeasuredCallIds.Clear();
        }
        finally
        {
            InstanceMutex?.Dispose();
            InstanceMutex = null;

            Interlocked.Exchange(ref State, 0);
        }
    }
}

internal sealed class LoadTestContext<T>
{
    int WorkerCount;
    T[] WorkerContexts;
    int WarmupInSeconds;
    int DurationInSeconds;
    TestScenario<T>[] Scenarios;
    string WorkingDirectory;
    bool IsConsoleOutput;
    readonly bool GenerateHtmlReport;
    CancellationToken CancellationToken;

    internal LoadTestWarning[] StartupWarning;
    internal TestEnvironment TestEnvironment;
    internal MetricsCollector[] Collectors;
    internal WeightedScenarioSchedule<T> ScenarioSchedule;
    internal GCPauseCollector GCPauseCollector;
    internal DateTime ClockAnchorUtc;
    internal LoadTestProgressMonitor ProgressMonitor;
    internal long MeasurementStartTimestamp;
    internal long MeasurementEndTimestamp;
    internal long RunStartTimestamp;
    internal long OverallStartedAt;
    internal List<LoadTestWarning> Warnings;
    long BlockingCount;
    long BlockingTicks;
    long MaxBlockingTicks;
    LoadTestResult Result;

    internal LoadTestContext(
        T[] workerContexts,
        int warmupInSeconds,
        int durationInSeconds,
        TestScenario<T>[] scenarios,
        string workingDirectory,
        bool consoleOutput,
        bool generateHtmlReport,
        CancellationToken cancellationToken)
    {
        WorkerContexts = workerContexts;
        WarmupInSeconds = warmupInSeconds;
        DurationInSeconds = durationInSeconds;
        Scenarios = scenarios;
        WorkingDirectory = workingDirectory;
        IsConsoleOutput = consoleOutput;
        GenerateHtmlReport = generateHtmlReport;
        CancellationToken = cancellationToken;
    }

    internal void InitializeAndStartApp(int? stepCount = null)
    {
        ValidateParams(WorkerContexts, WarmupInSeconds, DurationInSeconds, Scenarios, WorkingDirectory, stepCount);

        WorkerCount = WorkerContexts.Length;
        GlobalState.SetPathToFolder(GetPathToFolder(WorkingDirectory));

        TestEnvironment = TestEnvironmentCollector.Capture(GlobalState.PathToFolder);
        StartupWarning = TestEnvironmentCollector.GetStartupWarnings(
            TestEnvironment, checked(2L * MetricsCollector.Capacity * 24 * Math.Min(WorkerCount, GlobalState.MaxCollectors)));

        if (IsConsoleOutput)
        {
            try
            {
                ConsoleOutput.WriteHeader(WorkerCount, WarmupInSeconds, DurationInSeconds,
                    Scenarios.Length, TestEnvironment, StartupWarning, GlobalState.PathToFolder, stepCount);
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Write(ex, GlobalState.PathToFolder);
            }
        }

        int amount = Math.Min(WorkerCount, GlobalState.MaxCollectors);
        Collectors = new MetricsCollector[amount];
        for (int i = 0; i < amount; ++i)
            Collectors[i] = new MetricsCollector(i, GlobalState.PathToFolder);

        ScenarioSchedule = new WeightedScenarioSchedule<T>(Scenarios);
    }

    private void ValidateParams(
        T[] workerContexts,
        int warmupInSeconds,
        int durationInSeconds,
        TestScenario<T>[] scenarios,
        string workingDirectory,
        int? stepCount)
    {
        const int MaxDurationInSeconds = 24 * 60 * 60;

        ArgumentNullException.ThrowIfNull(workerContexts);
        ArgumentOutOfRangeException.ThrowIfLessThan(workerContexts.Length, 1, nameof(workerContexts));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(workerContexts.Length, GlobalState.MaxWorkers, nameof(workerContexts));

        ArgumentOutOfRangeException.ThrowIfNegative(warmupInSeconds);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(warmupInSeconds, 60 * 60); // 1 hour

        ArgumentOutOfRangeException.ThrowIfLessThan(durationInSeconds, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(durationInSeconds, MaxDurationInSeconds);

        if (stepCount.HasValue)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(stepCount.Value, 2, nameof(stepCount));
            ArgumentOutOfRangeException.ThrowIfGreaterThan(stepCount.Value, workerContexts.Length, nameof(stepCount));

            if (durationInSeconds / stepCount.Value < 5)
                throw new ArgumentException("Each load step must last at least 5 seconds.", nameof(durationInSeconds));

            ArgumentOutOfRangeException.ThrowIfGreaterThan(stepCount.Value, 20, nameof(stepCount));
        }

        ArgumentNullException.ThrowIfNull(scenarios);
        if (scenarios.Length == 0)
            throw new ArgumentException(
                "At least one scenario is required.",
                nameof(scenarios));

        ArgumentOutOfRangeException.ThrowIfGreaterThan(scenarios.Length, 100, nameof(scenarios.Length));

        for (int i = 0; i < scenarios.Length; ++i)
            ArgumentNullException.ThrowIfNull(scenarios[i], nameof(scenarios));

        for (int i = 0; i < scenarios.Length; ++i)
            for (int j = scenarios.Length - 1; j > i; --j)
                if (scenarios[i].Name == scenarios[j].Name)
                    throw new DuplicateNameException($"Duplicated scenario: {scenarios[j].Name}");

        if (workingDirectory != null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(workingDirectory);
            Path.GetFullPath(workingDirectory);
        }
    }

    private string GetPathToFolder(string workingDirectory)
    {
        if (String.IsNullOrWhiteSpace(workingDirectory))
        {
            workingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            workingDirectory = Path.Combine(workingDirectory, "LoadTest_Factory");
        }

        DirectoryInfo appDir = Directory.CreateDirectory(workingDirectory);
        foreach (FileInfo file in appDir.GetFiles("load_test_*_*.bin"))
            file.Delete();

        string testFileName = Path.Combine(workingDirectory, $"LoadTestFactory{Guid.NewGuid():N}.tmp");
        File.Create(testFileName).Dispose();
        File.Delete(testFileName);

        return workingDirectory;
    }

    internal void StartMonitoringGC()
    {
        GCPauseCollector = new GCPauseCollector();
        GCPauseCollector.Start();
    }

    internal void CalibrateTimestamps()
    {
        // One calibrated Stopwatch time axis for workers, GC and report buckets.
        long beforeUtc = Stopwatch.GetTimestamp();
        ClockAnchorUtc = DateTime.UtcNow;
        long afterUtc = Stopwatch.GetTimestamp();
        RunStartTimestamp = beforeUtc + (afterUtc - beforeUtc) / 2;

        MeasurementStartTimestamp = RunStartTimestamp + (long)WarmupInSeconds * Stopwatch.Frequency;
        MeasurementEndTimestamp = MeasurementStartTimestamp + (long)DurationInSeconds * Stopwatch.Frequency;
    }

    internal void StartProgressMonitor()
    {
        OverallStartedAt = Stopwatch.GetTimestamp();

        ProgressMonitor = new LoadTestProgressMonitor(Collectors, RunStartTimestamp,
            MeasurementStartTimestamp, MeasurementEndTimestamp, DurationInSeconds, IsConsoleOutput);

        ProgressMonitor.Start();
    }

    internal GCPause[] GetGCPauses()
    {
        return GCPauseCollector.GetPauses(ClockAnchorUtc, RunStartTimestamp,
                MeasurementStartTimestamp, MeasurementEndTimestamp);
    }

    // Console progress is informational only: a console failure must never
    // interrupt the test or prevent returning calculated results.
    internal ConsoleStageProgress TryStartStage(bool consoleOutput, string stage,
        long? totalMeasurements = null)
    {
        if (!consoleOutput)
            return null;

        try
        {
            return new ConsoleStageProgress(stage, totalMeasurements);
        }
        catch (Exception ex)
        {
            DiagnosticLogger.Write(ex, GlobalState.PathToFolder);
            return null;
        }
    }

    private ConsoleStageProgress TryStartProcessingStage() => IsConsoleOutput
        ? TryStartStage(true, "Processing", Collectors.Sum(c => c.CompletedMeasurementCount))
        : null;

    internal async ValueTask TryFinishStageAsync(ConsoleStageProgress progress)
    {
        try
        {
            await progress.CompleteAsync();
        }
        catch (Exception ex)
        {
            DiagnosticLogger.Write(ex, GlobalState.PathToFolder);
        }
    }

    internal void AddWarningsIfExists()
    {
        BlockingCount = 0;
        BlockingTicks = 0;
        MaxBlockingTicks = 0;
        foreach (MetricsCollector collector in Collectors)
        {
            BlockingCount += collector.BufferBlockingCount;
            BlockingTicks += collector.BufferBlockingTicks;
            MaxBlockingTicks = Math.Max(MaxBlockingTicks, collector.MaxBufferBlockingTicks);
        }

        Warnings = new List<LoadTestWarning>(StartupWarning);
        if (BlockingCount > 0 && MaxBlockingTicks >= Stopwatch.Frequency / 100)
        {
            Warnings.Add(new LoadTestWarning("DISK_WRITE_BOTTLENECK",
                $"Load generator waited {BlockingCount:N0} time(s) for measurement buffers " +
                $"(longest wait {MaxBlockingTicks * 1000.0 / Stopwatch.Frequency:N0} ms). " +
                "Disk write speed or OS scheduling may be limiting the generated load."));
        }
    }

    internal async Task CompleteCollectors()
    {
        ConsoleStageProgress storageProgress = TryStartStage(IsConsoleOutput, "Storage");
        try
        {
            // Completion is an explicit operation: Dispose only releases resources.
            // Every worker's final partial buffer is persisted before processing.
            foreach (MetricsCollector collector in Collectors)
                collector.Complete();

            // Release all collection buffers before allocating processing histograms.
            // The collector metadata (segment files and error codes) remains readable.
            foreach (MetricsCollector collector in Collectors)
                collector.Dispose();
        }
        finally
        {
            if (storageProgress != null)
                await TryFinishStageAsync(storageProgress);
        }
    }

    internal async Task<LoadTestResult> CompileLoadTestResult()
    {
        long metricsStartedAt = Stopwatch.GetTimestamp();
        ConsoleStageProgress processingProgress = TryStartProcessingStage();
        MetricsProcessingResult processed;
        TimeSpan metricsProcessingDuration;
        try
        {
            processed = await MetricsProcessor.ProcessAsync(
                Collectors, Scenarios, MeasurementStartTimestamp, MeasurementEndTimestamp,
                DurationInSeconds, CancellationToken, processingProgress);
            metricsProcessingDuration = Stopwatch.GetElapsedTime(metricsStartedAt);
        }
        finally
        {
            if (processingProgress != null)
                await TryFinishStageAsync(processingProgress);
        }

        GCPause[] pauses = GetGCPauses();


        Result = new LoadTestResult()
        {
            WorkerCount = WorkerCount,
            WarmupDuration = TimeSpan.FromSeconds(WarmupInSeconds),
            MeasurementDuration = TimeSpan.FromSeconds(DurationInSeconds),
            ActualOverallDuration = TimeSpan.FromSeconds(
                    (Stopwatch.GetTimestamp() - OverallStartedAt) / (double)Stopwatch.Frequency),
            MetricsProcessingDuration = metricsProcessingDuration,
            MeasurementStartedAtUtc = new DateTimeOffset(ClockAnchorUtc.AddSeconds(WarmupInSeconds)),
            Environment = TestEnvironment,
            Warnings = Warnings,
            Engine = new EngineDiagnostics
            {
                BufferBlockingCount = BlockingCount,
                TotalBufferBlockingTime = TimeSpan.FromSeconds(BlockingTicks / (double)Stopwatch.Frequency),
                MaxBufferBlockingTime = TimeSpan.FromSeconds(MaxBlockingTicks / (double)Stopwatch.Frequency)
            },
            GcPauses = pauses,
            OverallStatistics = processed.Overall,
            CompletionTail = processed.CompletionTail,
            Scenarios = processed.Scenarios,
            MeasuredCalls = processed.MeasuredCalls
        };

        return Result;
    }

    internal async Task<SteppedLoadTestResult> CompileSteppedLoadTestResult(int stepCount)
    {
        long metricsStartedAt = Stopwatch.GetTimestamp();
        ConsoleStageProgress progress = TryStartProcessingStage();
        LoadTestStepResult[] steps;
        TimeSpan processingDuration;
        DateTimeOffset startedAt = new(ClockAnchorUtc.AddSeconds(WarmupInSeconds));
        try
        {
            steps = await MetricsProcessor.ProcessSteppedAsync(Collectors, Scenarios,
                MeasurementStartTimestamp, MeasurementEndTimestamp, DurationInSeconds,
                stepCount, WorkerCount, startedAt, CancellationToken, progress);
            processingDuration = Stopwatch.GetElapsedTime(metricsStartedAt);
        }
        finally
        {
            if (progress != null)
                await TryFinishStageAsync(progress);
        }

        // Like Constant Load, take the snapshot after processing so delayed
        // runtime events have more time to arrive. GetGCPauses clips to measurement.
        GCPause[] pauses = GetGCPauses();

        return new SteppedLoadTestResult
        {
            WorkerCount = WorkerCount,
            StepCount = stepCount,
            WarmupDuration = TimeSpan.FromSeconds(WarmupInSeconds),
            MeasurementDuration = TimeSpan.FromSeconds(DurationInSeconds),
            ActualOverallDuration = Stopwatch.GetElapsedTime(OverallStartedAt),
            MetricsProcessingDuration = processingDuration,
            MeasurementStartedAtUtc = startedAt,
            Environment = TestEnvironment,
            Warnings = Warnings,
            Engine = new EngineDiagnostics
            {
                BufferBlockingCount = BlockingCount,
                TotalBufferBlockingTime = TimeSpan.FromSeconds(BlockingTicks / (double)Stopwatch.Frequency),
                MaxBufferBlockingTime = TimeSpan.FromSeconds(MaxBlockingTicks / (double)Stopwatch.Frequency)
            },
            GcPauses = pauses,
            Steps = steps
        };
    }

    internal void WriteResultIntoConsole(SteppedLoadTestResult result)
    {
        if (!IsConsoleOutput) return;
        try { ConsoleOutput.WriteResult(result); }
        catch (Exception ex) { DiagnosticLogger.Write(ex, GlobalState.PathToFolder); }
    }

    internal void WriteResultIntoConsole()
    {
        if (IsConsoleOutput)
        {
            try
            {
                ConsoleOutput.WriteResult(Result);
            }
            catch (Exception ex)
            {
                // Console failures must never discard an otherwise valid result.
                DiagnosticLogger.Write(ex, GlobalState.PathToFolder);
            }
        }
    }

    internal void SaveReportResult(LoadTestResult result)
    {
        if (GenerateHtmlReport && result != null)
            SaveReportResult(path => HtmlReportGenerator.Save(result, path));
    }

    internal void SaveReportResult(SteppedLoadTestResult result)
    {
        if (GenerateHtmlReport && result != null)
            SaveReportResult(path => HtmlReportGenerator.Save(result, path));
    }

    private static void SaveReportResult(Action<string> save)
    {
        try
        {
            string reportFileName = Path.Combine(
                GlobalState.PathToFolder,
                $"loadtest_report_{DateTime.UtcNow:yyyy-MM-dd_HH-mm-ss}_UTC.html");

            save(reportFileName);
        }
        catch (Exception ex)
        {
            // Report failures must never discard an otherwise valid result.
            DiagnosticLogger.Write(ex, GlobalState.PathToFolder);
        }
    }

    internal async Task CleanUp()
    {
        if (ProgressMonitor != null)
            await ProgressMonitor.DisposeAsync();

        if (IsConsoleOutput)
        {
            try
            {
                ConsoleOutput.EndProgressLine();
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Write(ex, GlobalState.PathToFolder);
            }
        }

        if (Collectors != null)
        {
            foreach (MetricsCollector collector in Collectors)
                collector?.Dispose();
        }

        GCPauseCollector?.Dispose();

        DeleteTemporaryMeasurementFiles();
    }

    private static void DeleteTemporaryMeasurementFiles()
    {
        string pathToFolder = GlobalState.PathToFolder;
        if (pathToFolder == null)
            return;

        // Collectors have been disposed and all background writes have finished.
        // Cleanup failures must not discard an otherwise valid load test result.
        try
        {
            foreach (string file in Directory.EnumerateFiles(pathToFolder, "load_test_*_*.bin"))
            {
                try
                {
                    File.Delete(file);
                }
                catch (Exception ex)
                {
                    DiagnosticLogger.Write(ex, pathToFolder);
                }
            }
        }
        catch (Exception ex)
        {
            DiagnosticLogger.Write(ex, pathToFolder);
        }
    }

    internal static int[] BuildWorkerActivationOffsets(
        int workerCount, int stepCount, int testDurationInSeconds)
    {
        int[] delays = new int[workerCount];

        int oneStep = workerCount / stepCount;
        int oneStepSeconds = testDurationInSeconds / stepCount;

        for (int step = 0, delay = 0; step < stepCount; ++step, delay += oneStepSeconds)
        {
            int start = step * oneStep;
            int end = step == stepCount - 1
                ? workerCount
                : start + oneStep;

            for (int j = start; j < end; ++j)
            {
                delays[j] = delay;
            }
        }

        return delays;
    }
}
