using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace LoadTestFactory;

public static class MeasuredCall
{
    internal static KeyValuePair<string, int>[] GetRegisteredCalls() =>
        GlobalState.MeasuredCallIds
            .OrderBy(x => x.Key, StringComparer.Ordinal)
            .ToArray();

    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder))]
    public static async ValueTask RunAsync([ConstantExpected] string name, Func<Task> handler)
    {
        MetricsCollector collector = MetricsCollector.Current.Value;
        if (collector == null)
        {
            await handler();
            return;
        }

        int callId = GlobalState.MeasuredCallIds.GetOrAdd(
            name, static _ => GlobalState.AllocateId());

        long start = Stopwatch.GetTimestamp();

        try
        {
            await handler();
        }
        catch (Exception ex)
        {
            long elapsed = Stopwatch.GetTimestamp() - start;
            Measurement error = new(callId, start, elapsed);
            collector.AddMeasurementWithError(ref error, ex.GetType().FullName ?? ex.GetType().Name);

            throw;
        }

        long completionTimestamp = Stopwatch.GetTimestamp();
        long elapsedTicks = completionTimestamp - start;
        Measurement newMeasurement = new(callId, start, elapsedTicks);
        collector.AddMeasurement(ref newMeasurement);
    }

    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    public static async ValueTask<T> RunAsync<T>([ConstantExpected] string name, Func<Task<T>> handler)
    {
        MetricsCollector collector = MetricsCollector.Current.Value;
        if (collector == null)
        {
            return await handler();
        }

        int callId = GlobalState.MeasuredCallIds.GetOrAdd(
            name, static _ => GlobalState.AllocateId());

        T result;
        long start = Stopwatch.GetTimestamp();

        try
        {
            result = await handler();
        }
        catch (Exception ex)
        {
            long elapsed = Stopwatch.GetTimestamp() - start;
            Measurement error = new(callId, start, elapsed);
            collector.AddMeasurementWithError(ref error, ex.GetType().FullName ?? ex.GetType().Name);

            throw;
        }

        long completionTimestamp = Stopwatch.GetTimestamp();
        long elapsedTicks = completionTimestamp - start;
        Measurement newMeasurement = new(callId, start, elapsedTicks);

        collector.AddMeasurement(ref newMeasurement);

        return result;
    }
}
