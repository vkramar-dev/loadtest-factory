using System.Runtime.InteropServices;
using LoadTestFactory.Measurements;

namespace LoadTestFactory.Tests;

public class MetricsCollectorTests
{
    [Theory]
    [InlineData(5_000, 10_000, 50_000, 10_000)]
    [InlineData(10_000, 5_000, 10_000, 50_000)]
    public void Dynamic_capacity_preserves_all_measurements(
        int initialWorkers,
        int newWorkers,
        int initialCapacity,
        int newCapacity)
    {
        GlobalState.CaptureState();

        try
        {
            GlobalState.CurrentWorkerAmount = initialWorkers;

            var directory = Directory.CreateTempSubdirectory(
                "lte-capacity-tests-");

            try
            {
                using var collector = new MetricsCollector(
                    0, directory.FullName);

                Assert.Equal(initialCapacity, collector.Capacity);
                Assert.Equal(initialCapacity, collector.Capacity_Reserved);

                GlobalState.CurrentWorkerAmount = newWorkers;

                const int tailCount = 7;

                int totalCount =
                    initialCapacity * 2 + newCapacity + tailCount;

                // Generate uniquely identifiable measurements.
                for (int i = 0; i < totalCount; i++)
                {
                    Measurement measurement = new(
                        i % 3,
                        1_000_000L + i,
                        i + 1L);

                    if (i % 5 == 0)
                    {
                        collector.AddMeasurementWithError(
                            ref measurement, "TestError");
                    }
                    else
                    {
                        collector.AddMeasurement(ref measurement);
                    }
                }

                collector.Complete();

                string[] files =
                    collector.GetCompletedSegmentFiles();

                int[] expectedSegmentSizes =
                [
                    initialCapacity,
                    initialCapacity,
                    newCapacity,
                    tailCount
                ];

                Assert.Equal(expectedSegmentSizes.Length, files.Length);

                int measurementSize = Marshal.SizeOf<Measurement>();
                int measurementIndex = 0;

                for (int segment = 0; segment < files.Length; segment++)
                {
                    byte[] bytes = File.ReadAllBytes(files[segment]);

                    Assert.Equal(
                        expectedSegmentSizes[segment] * measurementSize,
                        bytes.Length);

                    var measurements =
                        MemoryMarshal.Cast<byte, Measurement>(
                            bytes.AsSpan());

                    foreach (var measurement in measurements)
                    {
                        Assert.Equal(
                            measurementIndex % 3,
                            measurement.ScenarioId);

                        Assert.Equal(
                            1_000_000L + measurementIndex,
                            measurement.StartAt);

                        Assert.Equal(
                            measurementIndex + 1L,
                            measurement.ElapsedTicks);

                        Assert.Equal(
                            measurementIndex % 5 == 0 ? 1 : 0,
                            measurement.ResultType);

                        measurementIndex++;
                    }
                }

                Assert.Equal(totalCount, measurementIndex);
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }
        finally
        {
            GlobalState.ReleaseState();
        }
    }
}