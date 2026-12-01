namespace LoadTestFactory.Fragmentation;

internal sealed class WeightedScenarioSchedule<T>
{
    private readonly TestScenario<T>[] _scenarios;

    public WeightedScenarioSchedule(TestScenario<T>[] scenarios)
    {
        TestScenario<T>[] processedScenarios = (TestScenario<T>[])scenarios.Clone();
        processedScenarios.Sort(
            new Comparison<TestScenario<T>>((left, right) => right.Weight - left.Weight));

        int gcd = MathEx.GetGcd(processedScenarios.Select(s => s.Weight).ToArray());
        WeightedScheduleBuilder<T> builder = new(processedScenarios, gcd);
        _scenarios = builder.Build();
    }

    internal TestScenarioIterator<T> GetIterator()
    {
        return new TestScenarioIterator<T>(_scenarios);
    }
}
