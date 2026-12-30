using Mumblr.Core.Text;

namespace Mumblr.Core.Tests;

public class KeytermPlannerTests
{
    [Fact]
    public void Keeps_priority_order_and_truncates_to_the_limit()
    {
        var terms = Enumerable.Range(1, 120).Select(i => $"term{i}").ToList();

        var planned = KeytermPlanner.Plan(terms, KeytermLimits.Realtime);

        planned.Count.ShouldBe(100);
        planned[0].ShouldBe("term1");
        planned[^1].ShouldBe("term100");
    }

    [Fact]
    public void Drops_terms_longer_than_the_backend_allows()
    {
        var terms = new[] { new string('a', 51), "Aspire" };

        var planned = KeytermPlanner.Plan(terms, KeytermLimits.Realtime);

        planned.ShouldBe(["Aspire"]);
    }

    [Fact]
    public void Drops_terms_carrying_a_character_the_api_forbids()
    {
        // One bad term costs the whole request: ElevenLabs answers 400 for the batch endpoint and
        // refuses the realtime session, so the term is dropped rather than repaired.
        var terms = new[] { "Aspire", "a<b", "c{d}", @"e\f", "g[h]", "Shouldly" };

        var planned = KeytermPlanner.Plan(terms, KeytermLimits.Batch);

        planned.ShouldBe(["Aspire", "Shouldly"]);
    }

    [Fact]
    public void Drops_terms_longer_than_five_words()
    {
        var terms = new[] { "one two three four five", "one two three four five six" };

        var planned = KeytermPlanner.Plan(terms, KeytermLimits.Batch);

        planned.ShouldBe(["one two three four five"]);
    }

    [Fact]
    public void Realtime_takes_no_more_than_a_thousand_characters_in_all()
    {
        // Past that the session is refused, and with it the whole take.
        var terms = Enumerable.Range(1, 30).Select(i => $"{i:00}{new string('a', 39)}").Append("Aspire").ToList();

        var planned = KeytermPlanner.Plan(terms, KeytermLimits.Realtime);

        planned.Sum(term => term.Length).ShouldBeLessThanOrEqualTo(1000);
        planned.ShouldBe([.. terms.Take(24), "Aspire"], "the head of the list, and what still fits after it");
        KeytermPlanner.Plan(terms, KeytermLimits.Batch).ShouldBe(terms);
    }

    [Fact]
    public void Trims_blank_entries_and_deduplicates_case_insensitively()
    {
        var planned = KeytermPlanner.Plan(["  Aspire  ", "", "   ", "aspire"], KeytermLimits.Batch);

        planned.ShouldBe(["Aspire"]);
    }

    [Fact]
    public void Batch_caps_at_one_thousand_terms()
    {
        var terms = Enumerable.Range(1, 1200).Select(i => $"t{i}");

        KeytermPlanner.Plan(terms, KeytermLimits.Batch).Count.ShouldBe(1000);
    }
}
