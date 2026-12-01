using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace LoadTestFactory;

public static class MeasuredCall
{
    internal static KeyValuePair<string, int>[] GetRegisteredCalls() =>
        GlobalState.IdResolver
            .OrderBy(x => x.Key, StringComparer.Ordinal)
            .ToArray();

    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder))]
    public static async ValueTask AsyncRun([ConstantExpected] string name, Func<Task> testCallHandler)
    {
        MetricsCollector collector = MetricsCollector.Current.Value;
        if (collector == null)
        {
            await testCallHandler();
            return;
        }

        int callId = GlobalState.IdResolver.GetOrAdd(
            name, static _ => GlobalState.NextId());

        long start = Stopwatch.GetTimestamp();

        try
        {
            await testCallHandler();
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
    public static async ValueTask<T> AsyncRun<T>([ConstantExpected] string name, Func<Task<T>> testCallHandler)
    {
        MetricsCollector collector = MetricsCollector.Current.Value;
        if (collector == null)
        {
            return await testCallHandler();
        }

        int callId = GlobalState.IdResolver.GetOrAdd(
            name, static _ => GlobalState.NextId());

        T result;
        long start = Stopwatch.GetTimestamp();

        try
        {
            result = await testCallHandler();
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
