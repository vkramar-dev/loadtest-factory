using System.Diagnostics;

namespace LoadTestFactory.Notifications;

// Shows one continuously updated console line for a post-measurement stage.
// The timer is used only when the output is an interactive terminal.
internal sealed class ConsoleStageProgress : IAsyncDisposable
{
    private readonly string _phase;
    private readonly long _startedAt;
    private readonly Timer _timer;
    private readonly long? _totalMeasurements;
    private long _processedMeasurements;
    private int _completed;
    private int _notifying;

    internal ConsoleStageProgress(string phase, long? totalMeasurements = null)
    {
        _phase = phase;
        _startedAt = Stopwatch.GetTimestamp();
        _totalMeasurements = totalMeasurements;
        WriteProgress(finished: false);

        if (!Console.IsOutputRedirected)
            _timer = new Timer(Tick, null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
    }

    // Called after a whole chunk has been processed, not for individual records.
    internal void AddProcessedMeasurements(int count) =>
        Interlocked.Add(ref _processedMeasurements, count);

    private void WriteProgress(bool finished) =>
        ConsoleOutput.WriteStageProgress(_phase, Stopwatch.GetElapsedTime(_startedAt), finished,
            Volatile.Read(ref _processedMeasurements), _totalMeasurements);

    private void Tick(object state)
    {
        if (Volatile.Read(ref _completed) != 0 ||
            Interlocked.CompareExchange(ref _notifying, 1, 0) != 0)
            return;

        try
        {
            WriteProgress(finished: false);
        }
        catch (Exception ex)
        {
            DiagnosticLogger.Write(ex, GlobalState.PathToFolder);
        }
        finally
        {
            Volatile.Write(ref _notifying, 0);
        }
    }

    internal async ValueTask CompleteAsync()
    {
        if (Interlocked.Exchange(ref _completed, 1) != 0)
            return;

        if (_timer != null)
            await _timer.DisposeAsync();

        WriteProgress(finished: true);
    }

    public ValueTask DisposeAsync() => CompleteAsync();
}
