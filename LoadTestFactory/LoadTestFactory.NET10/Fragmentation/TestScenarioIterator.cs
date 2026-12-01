namespace LoadTestFactory.Fragmentation;

internal sealed class TestScenarioIterator<T>(TestScenario<T>[] scenarios)
{
    private readonly TestScenario<T>[] _scenarios = scenarios;

    private readonly int _length = scenarios.Length;

    private int _index = Random.Shared.Next(scenarios.Length);

    public TestScenario<T> Next()
    {
        if (_index == _length)
            _index = 0;

        return _scenarios[_index++];
    }
}