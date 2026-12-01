using LoadTestFactory;
using LoadTestFactory.Results;

//TestScenario<int>[] tests = new TestScenario<int>[]
//{
//    CreateScenario("A", 20),
//    CreateScenario("B", 7),
//    CreateScenario("C", 3),
//    CreateScenario("D", 20),
//    CreateScenario("E", 2)
//};

TestScenario<int>[] tests = new TestScenario<int>[]
{
    CreateScenario2("A", 73),
    CreateScenario3("B", 31),
    CreateScenario2("C", 17),
    CreateScenario("D", 73),
    CreateScenario("E", 2),
    CreateScenario2("F", 2),
    CreateScenario("G", 45),
    CreateScenario3("H", 13),
    CreateScenario("I", 44),
    CreateScenario("J", 7),
    CreateScenario("K", 3),
    CreateScenario("L", 19),
    CreateScenario("M", 31),
    CreateScenario2("test-001", 5),
    CreateScenario3("test-0011", 2)
};

TimeSpan gcPauseStart = GC.GetTotalPauseDuration();

int gen0Start = GC.CollectionCount(0);
int gen1Start = GC.CollectionCount(1);
int gen2Start = GC.CollectionCount(2);

//LoadTestResult result = await LoadTestRunner.RunAsync(
//    Enumerable.Range(0, 1_000_000).ToArray(), 60, 200, tests);

SteppedLoadTestResult result = await LoadTestRunner.RunSteppedLoadAsync(
    Enumerable.Range(0, 1_000_000).ToArray(), 60, 200, 10, tests);

TimeSpan gcPauseDuration =
    GC.GetTotalPauseDuration() - gcPauseStart;

Console.WriteLine($"CLR GC pause time: {gcPauseDuration.TotalSeconds:F3} s");

Console.WriteLine($"Gen 0 collections: {GC.CollectionCount(0) - gen0Start}");
Console.WriteLine($"Gen 1 collections: {GC.CollectionCount(1) - gen1Start}");
Console.WriteLine($"Gen 2 collections: {GC.CollectionCount(2) - gen2Start}");

//TestScenario<int>[] tests2 =
//[
//    new TestScenario<int>("A", 1, async context =>
//    {
//        await Task.Delay(1000);
//    })
//];

//LoadTestResult result = await LoadTestRunner.RunAsync(
//    Enumerable.Range(0, 1_000_000).ToArray(),
//    60, 200, tests2);


static TestScenario<int> CreateScenario(string name, int weight)
{
    return new TestScenario<int>(name, weight, async (context) =>
        {
            await Task.Delay(0);

            //throw new InvalidCastException();

            await MeasuredCall.AsyncRun("test-001", () => Task.Delay(1));

            await Task.Delay(0);
            //await Task.CompletedTask;
        }
    );
}

static TestScenario<int> CreateScenario2(string name, int weight)
{
    return new TestScenario<int>(name, weight, async (context) =>
    {
        await Task.Delay(0);

        await MeasuredCall.AsyncRun("test-001", () => Task.Delay(0));

        await MeasuredCall.AsyncRun("test-002", () => Task.Delay(0));

        await MeasuredCall.AsyncRun("test-001", () => Task.Delay(1));

        await Task.Delay(0);

        await MeasuredCall.AsyncRun("test-003", () => Task.Delay(0));
        //await Task.CompletedTask;
    }
    );
}

static TestScenario<int> CreateScenario3(string name, int weight)
{
    return new TestScenario<int>(name, weight, async (context) =>
    {
        await Task.WhenAll(
    Task.Run(async () =>
    {
        for (int i = 0; i < 100; i++)
            await MeasuredCall.AsyncRun("test-001", () => Task.Delay(1));
    }),
    Task.Run(async () =>
    {
        for (int i = 0; i < 100; i++)
            await MeasuredCall.AsyncRun("test-002", () => Task.CompletedTask);
    })
);
    }
    );
}