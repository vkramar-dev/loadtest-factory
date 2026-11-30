using System.Text;

namespace LoadTestFactory.Tests
{
    internal static class IndependentSupport
    {
        internal static DirectoryInfo Temp(string name) =>
            Directory.CreateTempSubdirectory("ltf-" + name + "-");

        internal static long Accounted(ExecutionStatistics statistics, CompletionTailStatistics tail) =>
            statistics.TotalCount + tail.TotalCount;

        internal static long Accounted(ScenarioResult scenario) =>
            Accounted(scenario.Statistics, scenario.CompletionTail);

        internal static long Accounted(MeasuredCallResult call) =>
            Accounted(call.Statistics, call.CompletionTail);

        internal static void AssertNoMeasurementFiles(string directory)
        {
            Assert.Empty(Directory.EnumerateFiles(directory, "load_test_*_*.bin"));
        }

        internal static void Spin(TimeSpan duration)
        {
            long end = Stopwatch.GetTimestamp() +
                (long)(duration.TotalSeconds * Stopwatch.Frequency);
            while (Stopwatch.GetTimestamp() < end)
            {
            }
        }

        internal static void ReleaseIfStuck()
        {
            try
            {
                GlobalState.ReleaseState();
            }
            catch
            {
                // Best-effort recovery so one leaked lock does not hide later defects.
            }
        }

        internal static async Task RejectAndRelease<TException>(Func<Task> call)
            where TException : Exception
        {
            try
            {
                await Assert.ThrowsAsync<TException>(call);
                GlobalState.CaptureState();
                GlobalState.ReleaseState();
            }
            catch
            {
                ReleaseIfStuck();
                throw;
            }
        }
    }

    internal sealed class ThrowingTextWriter : TextWriter
    {
        public override Encoding Encoding => Encoding.UTF8;

        public override void Write(char value) => throw new IOException("console unavailable");

        public override void Write(string value) => throw new IOException("console unavailable");

        public override void WriteLine(string value) => throw new IOException("console unavailable");
    }
}

namespace LtfProbeA
{
    public sealed class SharedNameException : Exception
    {
    }
}

namespace LtfProbeB
{
    public sealed class SharedNameException : Exception
    {
    }
}
