using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using LoadTestFactory.Measurements;
using LoadTestFactory.Notifications;

namespace LoadTestFactory.Tests;

public class MeasurementAccuracyTests
{
    [Fact]
    public async Task Every_execution_is_counted_once_including_the_completion_tail()
    {
        var directory = IndependentSupport.Temp("counts");
        int executions = 0;
        var scenario = new TestScenario<int>("fast", 1, _ =>
        {
            Interlocked.Increment(ref executions);
            if (Volatile.Read(ref executions) > 200_000)
                return Task.Delay(1_000);
            return Task.CompletedTask;
        });

        try
        {
            var result = await LoadTestRunner.RunAsync([0, 1], 0, 1, [scenario],
                directory.FullName, consoleOutput: false, generateHtmlReport: false);
            long accounted = IndependentSupport.Accounted(result.OverallStatistics, result.CompletionTail);
            
            Assert.Equal(executions, accounted);
            Assert.Equal(0L, result.OverallStatistics.FailedCount + result.CompletionTail.FailedCount);
            Assert.Equal(result.OverallStatistics.TotalCount,
                result.OverallStatistics.Timeline.Sum(second => second.TotalCount));
            IndependentSupport.AssertNoMeasurementFiles(directory.FullName);
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public async Task Reported_latency_matches_an_independent_stopwatch()
    {
        var directory = IndependentSupport.Temp("latency");
        var samples = new ConcurrentBag<long>();
        var scenario = new TestScenario<int>("spin", 1, _ =>
        {
            long started = Stopwatch.GetTimestamp();
            IndependentSupport.Spin(TimeSpan.FromMilliseconds(15));
            samples.Add(Stopwatch.GetTimestamp() - started);
            return Task.CompletedTask;
        });

        try
        {
            var result = await LoadTestRunner.RunAsync([0, 1], 0, 2, [scenario],
                directory.FullName, consoleOutput: false, generateHtmlReport: true);
            long accounted = IndependentSupport.Accounted(result.OverallStatistics, result.CompletionTail);
            Assert.Equal(samples.Count, accounted);
            Assert.True(samples.Count > 50, $"only {samples.Count} samples");

            double independentNs = samples.Average() * 1_000_000_000.0 / Stopwatch.Frequency;
            double reportedNs = result.OverallStatistics.Latency.MeanNanoseconds
                ?? throw new InvalidOperationException("Missing mean latency.");
            
            Assert.InRange(Math.Abs(reportedNs - independentNs), 0, 5_000_000);

            var latency = result.OverallStatistics.Latency;
            Assert.True(latency.P50 <= latency.P90);
            Assert.True(latency.P90 <= latency.P95);
            Assert.True(latency.P95 <= latency.P99);
            Assert.True(latency.P99 <= latency.P999);
            Assert.Equal(result.OverallStatistics.TotalCount,
                result.OverallStatistics.Timeline.Sum(second => second.TotalCount));

            string html = File.ReadAllText(Assert.Single(directory.GetFiles("*.html")).FullName);
            Assert.Contains($"\"count\":{result.OverallStatistics.TotalCount}", html);
            IndependentSupport.AssertNoMeasurementFiles(directory.FullName);
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public async Task Each_worker_follows_the_configured_weight_cycle()
    {
        var directory = IndependentSupport.Temp("weights");
        var counts = new ConcurrentDictionary<int, (int A, int B)>();
        var heavy = new TestScenario<WorkerSlot>("heavy", 3, worker =>
        {
            counts.AddOrUpdate(worker.Id, (0, 1), (_, pair) => (pair.A, pair.B + 1));
            return Task.Delay(1);
        });
        var light = new TestScenario<WorkerSlot>("light", 1, worker =>
        {
            counts.AddOrUpdate(worker.Id, (1, 0), (_, pair) => (pair.A + 1, pair.B));
            return Task.Delay(1);
        });
        WorkerSlot[] workers = [new(0), new(1)];

        try
        {
            var result = await LoadTestRunner.RunAsync(workers, 0, 2, [light, heavy],
                directory.FullName, consoleOutput: false, generateHtmlReport: false);
            Assert.Equal(2, counts.Count);
            foreach (var (worker, pair) in counts)
            {
                int total = pair.A + pair.B;
                
                Assert.True(total > 100, $"worker {worker} only completed {total}");
                Assert.True(Math.Abs(3L * pair.A - pair.B) <= 3,
                    $"worker {worker} light={pair.A} heavy={pair.B}");
            }

            long lightAccounted = IndependentSupport.Accounted(
                Assert.Single(result.Scenarios, scenario => scenario.Name == "light"));
            long heavyAccounted = IndependentSupport.Accounted(
                Assert.Single(result.Scenarios, scenario => scenario.Name == "heavy"));
            Assert.Equal(counts.Values.Sum(pair => pair.A), lightAccounted);
            Assert.Equal(counts.Values.Sum(pair => pair.B), heavyAccounted);
            Assert.Equal(lightAccounted + heavyAccounted,
                IndependentSupport.Accounted(result.OverallStatistics, result.CompletionTail));
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public async Task Success_and_failure_counts_match_when_scenario_exception_names_coincide()
    {
        var directory = IndependentSupport.Temp("errors");
        int ticket = 0, success = 0, failA = 0, failB = 0;
        var scenario = new TestScenario<int>("mixed", 1, _ =>
        {
            int n = Interlocked.Increment(ref ticket);
            if (n % 5 == 0)
            {
                Interlocked.Increment(ref failA);
                throw new LtfProbeA.SharedNameException();
            }
            if (n % 5 == 1)
            {
                Interlocked.Increment(ref failB);
                throw new LtfProbeB.SharedNameException();
            }
            Interlocked.Increment(ref success);
            return Task.CompletedTask;
        });

        try
        {
            var result = await LoadTestRunner.RunAsync([0, 1, 2, 3], 0, 1, [scenario],
                directory.FullName, consoleOutput: false, generateHtmlReport: false);
            long accounted = IndependentSupport.Accounted(result.OverallStatistics, result.CompletionTail);
            long failed = result.OverallStatistics.FailedCount + result.CompletionTail.FailedCount;
            long succeeded = result.OverallStatistics.SuccessCount + result.CompletionTail.SuccessCount;
            string[] types = result.OverallStatistics.Errors.Select(error => error.ExceptionType)
                .Concat(result.CompletionTail.Errors.Select(error => error.ExceptionType))
                .Distinct()
                .OrderBy(type => type)
                .ToArray();
            
            Assert.Equal(success + failA + failB, accounted);
            Assert.Equal(success, succeeded);
            Assert.Equal(failA + failB, failed);
            // Different CLR types must remain distinguishable even when names coincide.
            Assert.Equal(failA, Count(result, typeof(LtfProbeA.SharedNameException).FullName));
            Assert.Equal(failB, Count(result, typeof(LtfProbeB.SharedNameException).FullName));
            Assert.Equal(new[] { typeof(LtfProbeA.SharedNameException).FullName,
                typeof(LtfProbeB.SharedNameException).FullName }, types);
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public async Task Warmup_executions_are_excluded_from_the_result()
    {
        var directory = IndependentSupport.Temp("warmup");
        int warmup = 0, measured = 0;
        var scenario = new TestScenario<int>("warmup", 1, async _ =>
        {
            if (MetricsCollector.Current.Value == null)
                Interlocked.Increment(ref warmup);
            else
                Interlocked.Increment(ref measured);
            await Task.Delay(15);
        });

        try
        {
            var result = await LoadTestRunner.RunAsync([0, 1], 1, 1, [scenario],
                directory.FullName, consoleOutput: false, generateHtmlReport: false);
            long accounted = IndependentSupport.Accounted(result.OverallStatistics, result.CompletionTail);
            
            Assert.True(warmup > 0);
            Assert.Equal(measured, accounted);
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public async Task An_operation_longer_than_the_window_is_tail_only()
    {
        var directory = IndependentSupport.Temp("tail");
        int executions = 0;
        var scenario = new TestScenario<int>("long", 1, async _ =>
        {
            Interlocked.Increment(ref executions);
            await Task.Delay(1500);
        });

        try
        {
            var result = await LoadTestRunner.RunAsync([0, 1, 2], 0, 1, [scenario],
                directory.FullName, consoleOutput: false, generateHtmlReport: false);
            
            Assert.Equal(3, executions);
            Assert.Equal(0L, result.OverallStatistics.TotalCount);
            Assert.Equal(3L, result.CompletionTail.TotalCount);
            Assert.Equal(0d, result.OverallStatistics.Throughput.Mean);
            Assert.NotNull(result.CompletionTail.Latency.Mean);
            Assert.InRange(result.CompletionTail.Latency.Mean.Value.TotalMilliseconds, 1400, 2500);
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public async Task Measured_calls_survive_await_configure_await_and_task_run()
    {
        var directory = IndependentSupport.Temp("calls");
        int scenarios = 0;
        var scenario = new TestScenario<int>("calls", 1, async _ =>
        {
            await Task.Yield();
            await MeasuredCall.AsyncRun("after-await", () => Task.CompletedTask);
            await Task.Delay(1).ConfigureAwait(false);
            await MeasuredCall.AsyncRun("after-configure-await", () => Task.CompletedTask);
            await Task.Run(async () =>
                await MeasuredCall.AsyncRun("inside-task-run", () => Task.CompletedTask));
            Interlocked.Increment(ref scenarios);
        });

        try
        {
            var result = await LoadTestRunner.RunAsync([0, 1], 0, 1, [scenario],
                directory.FullName, consoleOutput: false, generateHtmlReport: false);
            long scenarioAccounted = IndependentSupport.Accounted(result.OverallStatistics, result.CompletionTail);
            Assert.Equal(scenarios, scenarioAccounted);
            foreach (string name in new[] { "after-await", "after-configure-await", "inside-task-run" })
            {
                long calls = IndependentSupport.Accounted(
                    Assert.Single(result.MeasuredCalls, call => call.Name == name));
                
                Assert.Equal(scenarioAccounted, calls);
            }
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public async Task Measured_call_on_a_new_thread_is_still_recorded()
    {
        var directory = IndependentSupport.Temp("thread");
        int scenarios = 0;
        var scenario = new TestScenario<int>("thread", 1, _ =>
        {
            var gate = new ManualResetEventSlim(false);
            Exception error = null;
            var thread = new Thread(() =>
            {
                try
                {
                    MeasuredCall.AsyncRun("off-thread", () => Task.CompletedTask).GetAwaiter().GetResult();
                }
                catch (Exception ex)
                {
                    error = ex;
                }
                finally
                {
                    gate.Set();
                }
            });
            thread.Start();
            Assert.True(gate.Wait(TimeSpan.FromSeconds(2)));
            if (error != null)
                throw error;
            Interlocked.Increment(ref scenarios);
            return Task.CompletedTask;
        });

        try
        {
            var result = await LoadTestRunner.RunAsync([0], 0, 1, [scenario],
                directory.FullName, consoleOutput: false, generateHtmlReport: false);
            long scenarioAccounted = IndependentSupport.Accounted(result.OverallStatistics, result.CompletionTail);
            long calls = result.MeasuredCalls.Where(call => call.Name == "off-thread")
                .Sum(IndependentSupport.Accounted);
            
            Assert.Equal(scenarios, scenarioAccounted);
            Assert.Equal(scenarioAccounted, calls);
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public async Task Final_progress_matches_the_returned_scenario_counts()
    {
        var directory = IndependentSupport.Temp("progress");
        LoadTestProgressEventArgs final = null;
        EventHandler<LoadTestProgressEventArgs> handler = (_, args) =>
        {
            if (args.Phase == LoadTestPhase.Completed)
                final = args;
        };
        LoadTestRunner.ProgressChanged += handler;
        try
        {
            var result = await LoadTestRunner.RunAsync([0, 1], 0, 1,
                [new TestScenario<int>("progress", 1, _ => Task.Delay(5))],
                directory.FullName, consoleOutput: false, generateHtmlReport: false);
            Assert.NotNull(final);
            
            Assert.Equal(result.OverallStatistics.TotalCount, final.Completed);
            Assert.Equal(result.OverallStatistics.FailedCount, final.Failed);
            Assert.True(Math.Abs(final.Rps - result.OverallStatistics.Throughput.Mean) < 1e-6);
        }
        finally
        {
            LoadTestRunner.ProgressChanged -= handler;
            directory.Delete(true);
        }
    }

    [Fact]
    public async Task Local_http_responses_match_recorded_calls()
    {
        int port = FreeTcpPort();
        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();
        int hits = 0;
        var server = Task.Run(async () =>
        {
            while (listener.IsListening)
            {
                HttpListenerContext context;
                try
                {
                    context = await listener.GetContextAsync();
                }
                catch (Exception) when (!listener.IsListening)
                {
                    break;
                }
                Interlocked.Increment(ref hits);
                context.Response.StatusCode = (int)HttpStatusCode.NoContent;
                context.Response.Close();
            }
        });

        var directory = IndependentSupport.Temp("http");
        int warmup = 0, measured = 0;
        string url = $"http://127.0.0.1:{port}/";
        var clients = new HttpWorker[] { new(), new() };
        var scenario = new TestScenario<HttpWorker>("GET", 1, async worker =>
        {
            bool measuring = MetricsCollector.Current.Value != null;
            await MeasuredCall.AsyncRun("GET /", async () =>
            {
                using var response = await worker.Client.GetAsync(url);
                response.EnsureSuccessStatusCode();
            });
            if (measuring) Interlocked.Increment(ref measured);
            else Interlocked.Increment(ref warmup);
        });

        try
        {
            var result = await LoadTestRunner.RunAsync(clients, 1, 2, [scenario],
                directory.FullName, consoleOutput: false, generateHtmlReport: false);
            long calls = IndependentSupport.Accounted(
                Assert.Single(result.MeasuredCalls, call => call.Name == "GET /"));
            long scenarios = IndependentSupport.Accounted(result.OverallStatistics, result.CompletionTail);
            
            Assert.Equal(warmup + measured, hits);
            Assert.Equal(measured, calls);
            Assert.Equal(measured, scenarios);
            Assert.Equal(0L, result.OverallStatistics.FailedCount + result.CompletionTail.FailedCount);
        }
        finally
        {
            listener.Stop();
            await server;
            foreach (var worker in clients)
                worker.Client.Dispose();
            directory.Delete(true);
        }
    }

    [Fact]
    public async Task Thirty_two_workers_keep_an_exact_execution_count()
    {
        var directory = IndependentSupport.Temp("w32");
        int executions = 0;
        int[] workers = Enumerable.Range(0, 32).ToArray();
        var scenario = new TestScenario<int>("w32", 1, async _ =>
        {
            Interlocked.Increment(ref executions);
            await Task.Delay(5);
        });

        try
        {
            var result = await LoadTestRunner.RunAsync(workers, 0, 1, [scenario],
                directory.FullName, consoleOutput: false, generateHtmlReport: false);
            long accounted = IndependentSupport.Accounted(result.OverallStatistics, result.CompletionTail);
            
            Assert.Equal(executions, accounted);
            Assert.True(executions > 32);
            IndependentSupport.AssertNoMeasurementFiles(directory.FullName);
        }
        finally { directory.Delete(true); }
    }

    [Fact(Timeout = 30_000)]
    public async Task Stepped_load_accounts_for_every_execution()
    {
        var directory = IndependentSupport.Temp("stepped-live");
        int executions = 0;
        var firstSeen = new long[4];
        var scenario = new TestScenario<int>("step", 1, async worker =>
        {
            long now = Stopwatch.GetTimestamp();
            Interlocked.CompareExchange(ref firstSeen[worker], now, 0);
            Interlocked.Increment(ref executions);
            await MeasuredCall.AsyncRun("step-call", () => Task.Delay(10));
        });

        try
        {
            var result = await LoadTestRunner.RunSteppedLoadAsync(
                [0, 1, 2, 3], 0, 10, 2, [scenario],
                directory.FullName, consoleOutput: false, generateHtmlReport: false);
            long scenarios = result.Steps.Sum(step =>
                step.OverallStatistics.TotalCount
                + step.CompletionTail.TotalCount
                + step.StabilizationScenarioCount);
            long calls = result.Steps.Sum(step =>
                step.MeasuredCalls.Sum(IndependentSupport.Accounted)
                + step.StabilizationMeasuredCallCount);
            double gapSeconds = (firstSeen.Skip(2).Min() - firstSeen.Take(2).Max()) / (double)Stopwatch.Frequency;
            
            Assert.Equal(executions, scenarios);
            Assert.Equal(executions, calls);
            Assert.Equal([2, 4], result.Steps.Select(step => step.ParallelAmount).ToArray());
            Assert.InRange(gapSeconds, 4.0, 6.5);
            IndependentSupport.AssertNoMeasurementFiles(directory.FullName);
        }
        finally { directory.Delete(true); }
    }

    private static long Count(LoadTestResult result, string exceptionType)
    {
        return result.OverallStatistics.Errors.Where(error => error.ExceptionType == exceptionType).Sum(error => error.Count)
            + result.CompletionTail.Errors.Where(error => error.ExceptionType == exceptionType).Sum(error => error.Count);
    }

    private static int FreeTcpPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private sealed class WorkerSlot(int id)
    {
        public int Id { get; } = id;
    }

    private sealed class HttpWorker
    {
        public HttpClient Client { get; } = new();
    }
}
