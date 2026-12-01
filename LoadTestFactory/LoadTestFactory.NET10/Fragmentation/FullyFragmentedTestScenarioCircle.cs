namespace LoadTestFactory.Fragmentation;

internal sealed class FullyFragmentedTestScenarioCircle<T>
{
    private readonly TestScenario<T>[] _scenarios;

    public FullyFragmentedTestScenarioCircle(TestScenario<T>[] scenarios)
    {
        TestScenario<T>[] processedScenarios = (TestScenario<T>[])scenarios.Clone();
        processedScenarios.Sort(
            new Comparison<TestScenario<T>>((left, right) => right.Weight - left.Weight));

        int gcd = MathEx.GetGcd(processedScenarios.Select(s => s.Weight).ToArray());
        ItemFragmentator<T> fragmentator = new(processedScenarios, gcd);
        _scenarios = fragmentator.Fragment();
    }

    internal TestScenarioIterator<T> GetIterator()
    {
        return new TestScenarioIterator<T>(_scenarios);
    }
}
