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

    [Fact]
    public async Task Configured_weights_are_preserved_in_standard_stepped_and_html_results()
    {
        TestScenario<int>[] scenarios =
        [
            new("A", 10, _ => Task.Delay(5)),
            new("B", 20, _ => Task.Delay(5)),
            new("C", 30, _ => Task.Delay(5))
        ];
        DirectoryInfo directory = Directory.CreateTempSubdirectory("lte-weights-");
        try
        {
            var standard = await LoadTestRunner.RunAsync(new[] { 0 }, 0, 1, scenarios,
                workingDirectory: directory.FullName, consoleOutput: false, generateHtmlReport: true);
            foreach (var scenario in scenarios)
                Assert.Equal(scenario.OriginalWeight,
                    Assert.Single(standard.Scenarios, s => s.Name == scenario.Name).Weight);

            string html = File.ReadAllText(Assert.Single(directory.GetFiles("*.html")).FullName);
            const string openingTag = "<script type=\"application/json\" id=\"loadtest-data\">";
            int start = html.IndexOf(openingTag, StringComparison.Ordinal);
            Assert.True(start >= 0);
            start += openingTag.Length;
            int end = html.IndexOf("</script>", start, StringComparison.Ordinal);
            Assert.True(end > start);
            using var json = JsonDocument.Parse(html[start..end]);
            var weights = json.RootElement.GetProperty("scenarios").EnumerateArray()
                .ToDictionary(s => s.GetProperty("name").GetString()!, s => s.GetProperty("weight").GetInt32());
            foreach (var scenario in scenarios)
                Assert.Equal(scenario.OriginalWeight, weights[scenario.Name]);

            var stepped = await LoadTestRunner.RunSteppedLoadAsync(new[] { 0 }, 0, 5, 1, scenarios,
                workingDirectory: directory.FullName, consoleOutput: false, generateHtmlReport: false);
            foreach (var step in stepped.Steps)
                foreach (var scenario in scenarios)
                    Assert.Equal(scenario.OriginalWeight,
                        Assert.Single(step.Scenarios, s => s.Name == scenario.Name).Weight);
            Assert.Single(stepped.Steps);
            Assert.Equal(new[] { "A", "B", "C" }, scenarios.Select(s => s.Name).ToArray());
            Assert.Equal(new[] { 10, 20, 30 }, scenarios.Select(s => s.Weight).ToArray());
        }
        finally
        {
            directory.Delete(recursive: true);
        }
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
