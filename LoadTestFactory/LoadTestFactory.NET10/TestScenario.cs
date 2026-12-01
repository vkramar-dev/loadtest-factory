namespace LoadTestFactory;

public sealed class TestScenario<T>
{
    public TestScenario(string name, int weight, TestHandler<T> handler)
    {
        ArgumentOutOfRangeException.ThrowIfNullOrEmpty(name, nameof(name));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(name.Length, 100, nameof(name));

        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual<int>(weight, 0, nameof(weight));
        ArgumentOutOfRangeException.ThrowIfGreaterThan<int>(weight, 100, nameof(weight));

        ArgumentNullException.ThrowIfNull(handler);

        Name = name;
        Weight = weight;
        Handler = handler;
        Id = GlobalState.AllocateId();
    }

    internal int Id { get; }

    public string Name { get; }

    public int Weight { get; }

    public TestHandler<T> Handler { get; }
}
