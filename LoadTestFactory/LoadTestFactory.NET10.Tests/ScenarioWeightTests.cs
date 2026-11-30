using LoadTestFactory.Fragmentation;
using System.Text.Json;

namespace LoadTestFactory.Tests;

public class ScenarioWeightTests
{
    [Theory]
    [InlineData(10, 1, 2, 3, 1)]
    [InlineData(7, 10, 20, 30, 7)]
    public void Reused_scenarios_keep_configured_weights_and_correct_ratios(
        int newWeight, int countA, int countB, int countC, int countD)
    {
        var a = new TestScenario<int>("A", 10, _ => Task.CompletedTask);
        var b = new TestScenario<int>("B", 20, _ => Task.CompletedTask);
        var c = new TestScenario<int>("C", 30, _ => Task.CompletedTask);
        TestScenario<int>[] first = [a, b, c];

        var firstCircle = new FullyFragmentedTestScenarioCircle<int>(first);
        AssertCycle(firstCircle, [(a, 1), (b, 2), (c, 3)]);
        Assert.Equal(new[] { a, b, c }, first);
        Assert.Equal(new[] { 10, 20, 30 }, first.Select(s => s.Weight).ToArray());

        var d = new TestScenario<int>("D", newWeight, _ => Task.CompletedTask);
        TestScenario<int>[] second = [a, b, c, d];
        var secondCircle = new FullyFragmentedTestScenarioCircle<int>(second);
        AssertCycle(secondCircle, [(a, countA), (b, countB), (c, countC), (d, countD)]);
        Assert.Equal(new[] { a, b, c, d }, second);
        Assert.Equal(new[] { 10, 20, 30, newWeight }, second.Select(s => s.Weight).ToArray());

        // The original circle and a subsequent run with the original set remain valid.
        AssertCycle(firstCircle, [(a, 1), (b, 2), (c, 3)]);
        AssertCycle(new FullyFragmentedTestScenarioCircle<int>(first), [(a, 1), (b, 2), (c, 3)]);
    }

    [Fact]
    public void Single_scenario_keeps_its_configured_weight()
    {
        var scenario = new TestScenario<int>("A", 4, _ => Task.CompletedTask);
        var circle = new FullyFragmentedTestScenarioCircle<int>([scenario]);
        Assert.Same(scenario, circle.GetIterator().Next());
        Assert.Equal(4, scenario.Weight);
        Assert.Equal(4, scenario.OriginalWeight);
    }

    private static void AssertCycle(FullyFragmentedTestScenarioCircle<int> circle,
        (TestScenario<int> Scenario, int Count)[] expected)
    {
        var iterator = circle.GetIterator();
        int length = expected.Sum(item => item.Count);
        // A whole circle has the same counts regardless of the random starting position.
        var sequence = Enumerable.Range(0, length).Select(_ => iterator.Next()).ToArray();
        foreach (var item in expected)
            Assert.Equal(item.Count, sequence.Count(s => ReferenceEquals(s, item.Scenario)));
        // Check repetition as well as ratios.
        foreach (var scenario in sequence)
            Assert.Same(scenario, iterator.Next());
    }
}
