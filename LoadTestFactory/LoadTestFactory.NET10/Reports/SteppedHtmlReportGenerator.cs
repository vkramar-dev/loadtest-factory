using System.Text;
using System.Text.Json;

namespace LoadTestFactory.Reports;

public static partial class HtmlReportGenerator
{
    private const string SteppedResourceName = "LoadTestFactory.SteppedReportTemplate";
    private static readonly Lazy<string> SteppedTemplate = new(() =>
    {
        using Stream stream = typeof(HtmlReportGenerator).Assembly
            .GetManifestResourceStream(SteppedResourceName)
            ?? throw new InvalidOperationException($"Missing embedded report template: {SteppedResourceName}");
        using StreamReader reader = new(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    });

    internal static string Generate(SteppedLoadTestResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        // Keep the default JSON encoder: user-supplied names must not escape the script element.
        string json = JsonSerializer.Serialize(BuildSteppedReportData(result));
        return SteppedTemplate.Value.Replace(DataPlaceholder, json, StringComparison.Ordinal);
    }

    internal static string Save(SteppedLoadTestResult result, string outputPath)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        string path = Path.GetFullPath(outputPath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, Generate(result), new UTF8Encoding(false));
        return path;
    }

    private static object BuildSteppedReportData(SteppedLoadTestResult result)
    {
        TestEnvironment env = result.Environment;
        return new
        {
            generatedAtUtc = DateTimeOffset.UtcNow,
            startedAtUtc = result.MeasurementStartedAtUtc,
            workers = result.ParallelAmount,
            stepAmount = result.StepAmount,
            warmupSeconds = result.WarmupDuration.TotalSeconds,
            durationSeconds = result.MeasurementDuration.TotalSeconds,
            elapsedSeconds = result.ActualOverallDuration.TotalSeconds,
            processingSeconds = result.MetricsProcessingDuration.TotalSeconds,
            steps = result.Steps.Select(step => new
            {
                number = step.StepNumber,
                workers = step.ParallelAmount,
                stabilizationSeconds = step.StabilizationDuration.TotalSeconds,
                measurementSeconds = step.MeasurementDuration.TotalSeconds,
                startedAtUtc = step.MeasurementStartedAtUtc,
                stabilizationScenarios = step.StabilizationScenarioCount,
                stabilizationCalls = step.StabilizationMeasuredCallCount,
                overall = ToStatistics(step.OverallStatistics),
                tail = ToSteppedTail(step.CompletionTail),
                timeline = ToSteppedTimeline(step.OverallStatistics.Timeline, step.MeasurementDuration.TotalSeconds),
                scenarios = step.Scenarios.Select(s => new
                {
                    name = s.Name,
                    weight = s.Weight,
                    stats = ToStatistics(s.Statistics),
                    tail = ToSteppedTail(s.CompletionTail)
                }).ToArray(),
                calls = step.MeasuredCalls.Select(c => new
                {
                    name = c.Name,
                    stats = ToStatistics(c.Statistics),
                    tail = ToSteppedTail(c.CompletionTail)
                }).ToArray(),
                errors = GetSteppedErrors(step).ToArray(),
                topFast = ToSamples(step.OverallStatistics.Latency.Top5Min),
                topSlow = ToSamples(step.OverallStatistics.Latency.Top5Max)
            }).ToArray(),
            warnings = result.Warnings.Select(w => new { code = w.DisplayCode, message = w.Message }).ToArray(),
            gcPauses = ToGCPauseData(result.GcPauses ?? []),
            diagnostics = new
            {
                gcCount = (result.GcPauses?.Count ?? 0),
                gcDurationMs = (result.GcPauses ?? []).Sum(p => p.Duration.TotalMilliseconds),
                bufferWaits = result.Engine.BufferBlockingCount,
                totalWaitMs = result.Engine.TotalBufferBlockingTime.TotalMilliseconds,
                longestWaitMs = result.Engine.MaxBufferBlockingTime.TotalMilliseconds
            },
            environment = env == null ? null : new
            {
                os = env.OperatingSystem,
                osArchitecture = env.OSArchitecture,
                runtime = env.Runtime,
                processArchitecture = env.ProcessArchitecture,
                cpu = env.CpuModel,
                cpuFrequencyMHz = env.CpuFrequencyMHz,
                logicalProcessors = env.LogicalProcessorCount,
                gcMode = env.IsServerGC ? "Server" : "Workstation",
                totalRamBytes = env.TotalPhysicalMemoryBytes,
                availableRamBytes = env.AvailablePhysicalMemoryBytes,
                availableDiskBytes = env.AvailableStorageBytes,
                fileSystem = env.StorageFileSystem,
                volume = env.StorageVolumeType
            }
        };
    }

    private static object ToSteppedTail(CompletionTailStatistics tail) => new
    {
        count = tail.TotalCount,
        success = tail.SuccessCount,
        failed = tail.FailedCount,
        failureRate = tail.FailureRate,
        firstSeconds = tail.FirstCompletionAt?.TotalSeconds,
        lastSeconds = tail.LastCompletionAt?.TotalSeconds
    };

    private static IEnumerable<object> GetSteppedErrors(LoadTestStepResult step)
    {
        foreach (var scenario in step.Scenarios)
        {
            foreach (var error in scenario.Statistics.Errors)
                yield return ToSteppedError("Scenario", scenario.Name, "Measurement", error);
            foreach (var error in scenario.CompletionTail.Errors)
                yield return ToSteppedError("Scenario", scenario.Name, "Completion tail", error);
        }
        foreach (var call in step.MeasuredCalls)
        {
            foreach (var error in call.Statistics.Errors)
                yield return ToSteppedError("Measured call", call.Name, "Measurement", error);
            foreach (var error in call.CompletionTail.Errors)
                yield return ToSteppedError("Measured call", call.Name, "Completion tail", error);
        }
        foreach (var item in step.StabilizationErrors)
            yield return ToSteppedError(item.IsMeasuredCall ? "Measured call" : "Scenario",
                item.Name, "Stabilization", item.Error);
    }

    private static object ToSteppedError(string kind, string name, string phase, ErrorStatistics error) => new
    {
        kind, name, phase,
        type = error.ExceptionType,
        count = error.Count,
        firstSeconds = error.FirstOccurrence.TotalSeconds,
        lastSeconds = error.LastOccurrence.TotalSeconds
    };

    private static object[] ToSteppedTimeline(IReadOnlyList<SecondStatistics> timeline, double durationSeconds)
    {
        if (timeline.Count == 0) return [];
        int groupSize = Math.Max(1, (timeline.Count + MaximumChartPoints - 1) / MaximumChartPoints);
        List<object> points = new();
        for (int i = 0; i < timeline.Count; i += groupSize)
        {
            int end = Math.Min(i + groupSize, timeline.Count);
            double from = timeline[i].Second - 1;
            double to = Math.Min(durationSeconds, timeline[end - 1].Second);
            long count = 0, failed = 0;
            double ticks = 0;
            double? maxNs = null;
            for (int j = i; j < end; ++j)
            {
                var second = timeline[j];
                count += second.TotalCount;
                failed += second.FailedCount;
                ticks += second.TotalLatency.Ticks;
                if (second.MaxLatency is TimeSpan max)
                    maxNs = Math.Max(maxNs ?? 0, max.Ticks * 100.0);
            }
            points.Add(new { from, to, count, failed,
                rps = to > from ? count / (to - from) : 0,
                meanNs = count > 0 ? (double?)(ticks * 100.0 / count) : null, maxNs });
        }
        return points.ToArray();
    }
}
