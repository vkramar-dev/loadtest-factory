using System.Collections.Concurrent;
using System.Diagnostics.Tracing;
using LoadTestFactory.Measurements;

namespace LoadTestFactory.Tests;

[Trait("Category", "Audit")]
public class GcDiagnosticsTests
{
    [Fact]
    [Trait("Issue", "LTF-002")]
    public async Task Forced_gc_pauses_match_independent_runtime_events()
    {
        using var observer = new RuntimeObserver();
        using var collector = new GCPauseCollector();
        collector.Start();
        // Allow runtime event subscription to activate before setting the origin.
        GC.Collect(2, GCCollectionMode.Forced, blocking: true);
        await Task.Delay(200);
        DateTime originUtc = DateTime.UtcNow;
        long origin = Stopwatch.GetTimestamp();
        await Task.Delay(30); // Keep the first event away from UTC clock granularity at the boundary.
        for (int i = 0; i < 8; ++i)
        {
            GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
            await Task.Delay(30);
        }
        await Task.Delay(300); // Runtime events arrive asynchronously.
        long end = Stopwatch.GetTimestamp();
        var raw = observer.Events.Where(e => e.At >= originUtc).ToArray();
        int suspends = raw.Count(e => e.Id == 9 && e.Reason is 1 or 6);
        int restarts = raw.Count(e => e.Id == 3);
        Assert.True(suspends >= 8 && restarts >= 8,
            $"Missing independent events: {string.Join("; ", raw.Select(e => e.Description))}");
        var pauses = collector.GetPauses(originUtc, origin, origin, end);
        Assert.True(suspends == pauses.Length,
            $"Independent GC suspends={suspends}, reported pauses={pauses.Length}. " +
            string.Join("; ", raw.Select(e => e.Description)));
        Assert.All(pauses, pause => Assert.True(pause.EndMs > pause.StartMs));
    }

    private sealed class RuntimeObserver : EventListener
    {
        internal ConcurrentQueue<(int Id, DateTime At, int Reason, string Description)> Events = new();

        protected override void OnEventSourceCreated(EventSource source)
        {
            if (source.Name == "Microsoft-Windows-DotNETRuntime")
                EnableEvents(source, EventLevel.Informational, (EventKeywords)1);
        }

        protected override void OnEventWritten(EventWrittenEventArgs e)
        {
            if (e.EventId is not (9 or 3) || Events == null) return;
            int index = e.PayloadNames?.IndexOf("Reason") ?? -1;
            int reason = index >= 0 ? Convert.ToInt32(e.Payload[index]) : -1;
            string description = $"{e.EventName}: " + string.Join(", ",
                (e.PayloadNames ?? []).Select((name, i) => $"{name}={e.Payload[i]}"));
            Events.Enqueue((e.EventId, e.TimeStamp, reason, description));
        }
    }
}
