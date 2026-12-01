using System.Text;

namespace LoadTestFactory.Results;

internal static class GCPauseReporting
{
    private const int ConsoleLimit = 20;

    internal static void AppendSummary(StringBuilder sb, IReadOnlyList<GCPause> pauses, TimeSpan window)
    {
        if (pauses == null || pauses.Count == 0) return;

        double total = pauses.Sum(p => p.Duration.TotalMilliseconds);
        sb.AppendLine($"GC pauses: {pauses.Count:N0}");
        sb.AppendLine($"GC pause time: {total:N3} ms");
        sb.AppendLine($"GC mean pause: {total / pauses.Count:N3} ms");
        sb.AppendLine($"GC longest pause: {pauses.Max(p => p.Duration.TotalMilliseconds):N3} ms");
        if (window > TimeSpan.Zero)
            sb.AppendLine($"GC pause time / measurement: {total / window.TotalMilliseconds * 100:N3}%");

        sb.AppendLine();
        sb.AppendLine("GC PAUSES (relative to measurement start; load generator)");
        sb.AppendLine($"{"Start (s)",15} {"End (s)",15} {"Duration (ms)",16}");
        foreach (var pause in pauses.OrderBy(p => p.StartTime).Take(ConsoleLimit))
            sb.AppendLine($"{pause.StartTime.TotalSeconds,15:F6} {pause.EndTime.TotalSeconds,15:F6} {pause.Duration.TotalMilliseconds,16:F3}");
        if (pauses.Count > ConsoleLimit)
        {
            sb.AppendLine($"{"...",15} {"...",15} {"...",16}");
            sb.AppendLine($"Showing first {ConsoleLimit} of {pauses.Count:N0} pauses. Full list: HTML report or GcPauses.");
        }
    }

    internal static void AppendStepSummary(StringBuilder sb, SteppedLoadTestResult result)
    {
        if (result.GcPauses == null || result.GcPauses.Count == 0) return;
        sb.AppendLine();
        sb.AppendLine("GC PAUSES BY STEP (stable windows only; overlaps clipped)");
        sb.AppendLine($"{"Step",6} {"Workers",12} {"Pauses",10} {"Total (ms)",15} {"Max (ms)",15}");
        TimeSpan offset = TimeSpan.Zero;
        foreach (var step in result.Steps)
        {
            TimeSpan start = offset + step.StabilizationDuration;
            TimeSpan end = start + step.MeasurementDuration;
            int count = 0;
            double total = 0, max = 0;
            foreach (var pause in result.GcPauses)
            {
                TimeSpan a = pause.StartTime > start ? pause.StartTime : start;
                TimeSpan b = pause.EndTime < end ? pause.EndTime : end;
                if (b <= a) continue;
                double duration = (b - a).TotalMilliseconds;
                count++;
                total += duration;
                max = Math.Max(max, duration);
            }
            sb.AppendLine($"{step.StepNumber,6} {step.ParallelAmount,12:N0} {count,10:N0} {total,15:F3} {max,15:F3}");
            offset += step.Duration;
        }
    }
}
