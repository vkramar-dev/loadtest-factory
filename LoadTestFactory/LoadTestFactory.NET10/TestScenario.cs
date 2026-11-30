namespace LoadTestFactory;

public sealed class TestScenario<T>
{
    public TestScenario(string name, int weight, TestHandler<T> methodHandler)
    {
        ArgumentOutOfRangeException.ThrowIfNullOrEmpty(name, nameof(name));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(name.Length, 100, nameof(name.Length));

        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual<int>(weight, 0, nameof(weight));
        ArgumentOutOfRangeException.ThrowIfGreaterThan<int>(weight, 100, nameof(weight));

        ArgumentNullException.ThrowIfNull(methodHandler);

        Name = name;
        OriginalWeight = weight;
        MethodHandler = methodHandler;
        Id = GlobalState.NextId();
    }

    public int Id { get; }

    public string Name { get; }

    public readonly int OriginalWeight;

    public int Weight => OriginalWeight;

    public TestHandler<T> MethodHandler { get; }
}
