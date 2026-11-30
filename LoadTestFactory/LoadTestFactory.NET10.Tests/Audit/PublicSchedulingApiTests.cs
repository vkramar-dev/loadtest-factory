using LoadTestFactory.Fragmentation;

namespace LoadTestFactory.Tests;

[Trait("Category", "Audit")]
public class PublicSchedulingApiTests
{
    [Fact]
    [Trait("Issue", "LTF-006")]
    public void Public_schedulers_reject_invalid_inputs_at_construction()
    {
        Assert.Multiple(
            () => Assert.Throws<ArgumentNullException>(() => new TestScenarioIterator<int>(null)),
            () => Assert.Throws<ArgumentNullException>(() => new FullyFragmentedTestScenarioCircle<int>(null)),
            () => Assert.ThrowsAny<ArgumentException>(() => new TestScenarioIterator<int>([])),
            () => Assert.ThrowsAny<ArgumentException>(() => new FullyFragmentedTestScenarioCircle<int>([])),
            () => Assert.Throws<ArgumentNullException>(() => new TestScenarioIterator<int>([null])),
            () => Assert.Throws<ArgumentNullException>(() => new FullyFragmentedTestScenarioCircle<int>([null])));
    }

    [Fact]
    public void Public_iterator_repeats_supplied_order()
    {
        TestScenario<int>[] scenarios = [new("A", 1, _ => Task.CompletedTask), new("B", 2, _ => Task.CompletedTask)];
        var iterator = new TestScenarioIterator<int>(scenarios);
        var first = iterator.Next();
        var second = iterator.Next();
        Assert.NotSame(first, second);
        Assert.Same(first, iterator.Next());
        Assert.Same(second, iterator.Next());
    }
}
