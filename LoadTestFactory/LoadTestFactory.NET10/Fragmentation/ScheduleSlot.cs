namespace LoadTestFactory.Fragmentation;

internal sealed class ScheduleSlot<T>
{
    public ScheduleSlot(TestScenario<T> scenario, int normalizedWeight)
    {
        Scenario = scenario;
        OriginalCount = normalizedWeight;
        LeftCount = normalizedWeight;
        Priority = 1M;
    }

    public TestScenario<T> Scenario;

    public int OriginalCount;

    public int LeftCount;

    public decimal Priority;

    public TestScenario<T> TakeOne()
    {
        Priority = --LeftCount / (decimal)OriginalCount;
        return Scenario;
    }
}
