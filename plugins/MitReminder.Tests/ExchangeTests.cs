using System.Text.Json.Nodes;

namespace MitReminder.Tests;

public class ExchangeTests
{
    internal static string Example(string name = "m12s") =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "examples", name + ".json"));

    [Theory]
    [InlineData("m12s", 6, 3, 0)]
    [InlineData("top-party", 10, 12, 5)]
    [InlineData("fake-melee", 1, 0, 1)]
    [InlineData("needs-review", 0, 0, 3)]
    public void Examples_round_trip_with_positions_times_and_questions_intact(string file, int events, int uses, int review)
    {
        var original = Example(file);
        var plan = Exchange.Read(original);
        Assert.Equal(events, plan.Events.Count);
        Assert.Equal(uses, plan.Uses.Count);
        Assert.Equal(review, plan.Review.Count);
        var json = Exchange.Write(plan);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(original), JsonNode.Parse(json)));
        Assert.Equal(json, Exchange.Write(Exchange.Read(json)));
    }

    [Theory]
    [InlineData("\"version\": 1", "\"version\": 2")]
    [InlineData("\"version\": 1", "\"version\": 1, \"version\": 1")]
    [InlineData("\"version\": 1", "\"version\": 1, \"selectedSlot\":\"MT\"")]
    [InlineData("\"M1\": \"DRG\"", "\"M1\": \"DRG\", \"M1\": \"RDM\"")]
    [InlineData("\"M1\": \"DRG\"", "\"MT\": \"NONE\"")]
    [InlineData("\"M1\": \"DRG\"", "\"M1\": null")]
    [InlineData("M12S", "M12N")]
    [InlineData("Example only - two phases", " ")]
    [InlineData("\"P2\":", "\"P3\":")]
    [InlineData("\"P2\":", "\"P0\":")]
    [InlineData("\"p1-fixer-1-cast\"", "\"p1-fixer-1\"")]
    [InlineData("\"atMs\": 10200", "\"atMs\": -1")]
    [InlineData("\"atMs\": 10200", "\"atMs\": 3600001")]
    [InlineData("\"atMs\": 10200", "\"atMs\": 1.5")]
    [InlineData("\"kind\": \"cast\"", "\"kind\": \"preparation\"")]
    [InlineData("\"damageType\": \"none\"", "\"damageType\": \"magical\"")]
    [InlineData("\"area\": \"aoe\"", "\"area\": \"single\"")]
    [InlineData("\"slot\": \"M1\"", "\"slot\": \"D1\"")]
    [InlineData("\"slot\": \"M1\"", "\"slot\": \"M1\", \"enabled\": null")]
    [InlineData("\"action\": \"Feint\"", "\"action\": \"/ac Feint\"")]
    [InlineData("\"offsetMs\": -3000", "\"offsetMs\": 1")]
    [InlineData("\"offsetMs\": -3000", "\"offsetMs\": -60001")]
    [InlineData(", \"offsetMs\": -3000", "")]
    [InlineData("\"event\": \"p1-stack-1\"", "\"event\": \"missing\"")]
    [InlineData("[\"p1-fixer-2\"]", "[\"p1-fixer-2\", \"p1-fixer-2\"]")]
    [InlineData("[\"p1-fixer-2\"]", "[\"p2-aflame-1\"]")]
    [InlineData("[\"p1-fixer-2\"]", "[\"p1-fixer-1\"]")]
    [InlineData("[\"p1-fixer-2\"]", "[\"p1-stack-1\"]")]
    [InlineData("[\"p1-fixer-2\"]", "[null]")]
    [InlineData("\"id\": \"p1-fixer-2\"", "\"id\": \"p1-fixer-2\", \"branch\": \"east\"")]
    [InlineData("\"review\": []", "\"review\": [null]")]
    [InlineData("\"review\": []", "\"review\": [{\"ref\":\"A1\",\"reason\":\"?\",\"covers\":[\"p1-fixer-1\"]}]")]
    public void Rejects_unsafe_or_inconsistent_profiles(string from, string to)
    {
        var input = Example();
        Assert.Contains(from, input);
        Assert.Throws<InvalidDataException>(() => Exchange.Read(input.Replace(from, to)));
    }

    [Fact]
    public void Reads_and_writes_at_most_512_KiB_of_UTF8()
    {
        Assert.Throws<InvalidDataException>(() => Exchange.Read(Example() + new string(' ', 524288)));
        var plan = Exchange.Read(Example());
        plan.Review.AddRange(Enumerable.Repeat(new Question("B1", new string('漢', 260)), 800));
        Assert.Throws<InvalidDataException>(() => Exchange.Write(plan));
    }

    [Fact]
    public void Rejects_a_hostile_assignment_aimed_at_a_party_member_and_duplicate_presses()
    {
        var plan = Exchange.Read(Example());
        var wrong = Example().Replace("\"action\": \"Feint\"", "\"target\":\"OT\", \"action\": \"Feint\"");
        Assert.Throws<InvalidDataException>(() => Exchange.Read(wrong));
        plan.Uses.Add(plan.Uses[1] with { Event = "p1-buster-1", Covers = null });
        Assert.Throws<InvalidDataException>(() => Exchange.Write(plan));
    }
}
