using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using NUnit.Framework;
using TPP.Matchmaker.Matching;
using TPP.Matchmaker.Sets;

namespace TPP.Matchmaker.Tests;

/// <summary>
/// Match requests on the 41 sets of <c>match_sets.json</c>, against the recorded answer: the whole match,
/// or the reason the request was refused. To add a case, add its name and request to
/// <c>match_cases.json</c> and record (see <see cref="Golden"/>).
/// </summary>
public class MatchCasesTest
{
    private static readonly Lazy<SetPool> LazyPool = new(() =>
    {
        (SetPool pool, LoadReport report) =
            CompiledSets.Load(Golden.Vendored("match_sets.json"), Golden.Tables);
        Assert.That(report.Errors, Is.Empty);
        return pool;
    });
    public static SetPool Pool => LazyPool.Value;

    private static Dictionary<string, JsonElement> Load() =>
        Golden.ReadJson(Golden.Vendored("match_cases.json")).EnumerateArray()
            .ToDictionary(c => c.GetProperty("name").GetString()!);

    private static Dictionary<string, JsonElement> _cases = Load();

    public static IEnumerable<string> Names => _cases.Keys;

    /// <summary>A case's request: an object, or text where the case is about text that can't be read.</summary>
    private static string Request(JsonElement c)
    {
        JsonElement request = c.GetProperty("request");
        return request.ValueKind == JsonValueKind.String ? request.GetString()! : request.GetRawText();
    }

    private static JsonObject Search(JsonElement c)
    {
        (Draft draft, MatchConfig config) = MatchRequest.Parse(Request(c)).Resolve(Pool, Golden.Tables);
        var search = new MatchSearch(Pool, Golden.Tables, Golden.Sim);
        return MatchOutput.Match(search.Search(config, draft), Pool, Golden.Tables, config, draft);
    }

    /// <summary>What a request is answered with: the match, or the message it is refused with.</summary>
    private static (string Kind, JsonNode Answer) Answer(JsonElement c)
    {
        try
        {
            return ("match", Search(c));
        }
        catch (MatchException e)
        {
            return ("error", JsonValue.Create(e.Message));
        }
    }

    [OneTimeSetUp]
    public void Record()
    {
        if (!Golden.Recording) return;
        var cases = new JsonArray();
        foreach ((string name, JsonElement c) in _cases)
        {
            (string kind, JsonNode answer) = Answer(c);
            cases.Add(new JsonObject
            {
                ["name"] = name,
                ["request"] = JsonNode.Parse(c.GetProperty("request").GetRawText()),
                [kind] = answer,
            });
        }
        Golden.Write("match_cases.json", cases.ToJsonString(Golden.Indented) + "\n");
        _cases = Load();
    }

    [TestCaseSource(nameof(Names))]
    public void AnswersAsRecorded(string name)
    {
        JsonElement c = _cases[name];
        (string kind, JsonNode answer) = Answer(c);
        Assert.That(c.TryGetProperty(kind, out JsonElement expected), $"the recording has no {kind}: {answer}");
        Assert.That(Golden.Difference(expected, answer), Is.Null);
    }

    /// <summary>Requests the reader refuses: the message must name what is wrong.</summary>
    [TestCase("unreadable_unknown_field", "unique_specie")]
    [TestCase("unreadable_unknown_rule", "rules: unknown field `formt`")]
    [TestCase("unreadable_missing_blue", "blue")]
    [TestCase("unreadable_wrong_type", "search.sims")]
    [TestCase("unreadable_enum", "rules.weather")]
    [TestCase("unreadable_text", "JSON error")]
    public void RefusesWhatCannotBeRead(string name, string names)
    {
        var e = Assert.Throws<MatchException>(() => MatchRequest.Parse(Request(_cases[name])));
        Assert.That(e!.Message, Does.Contain(names));
    }

    [Test]
    public void TheSameRequestGivesTheSameMatch()
    {
        JsonElement c = _cases["doubles"];
        string first = Search(c).ToJsonString();
        string second = Search(c).ToJsonString();
        Assert.That(second, Is.EqualTo(first));
    }

    [Test]
    public void ReorderSwapsInSingles()
    {
        // Lead choice only, when the side picks its own replacements.
        Assert.That(MatchSearch.ReorderSwaps(3, 1, false), Is.EqualTo(new[] { (0, 1), (0, 2) }));
        // With replacements in starting order, the bench order matters too.
        Assert.That(MatchSearch.ReorderSwaps(3, 1, true), Is.EqualTo(new[] { (0, 1), (0, 2), (1, 2) }));
        Assert.That(MatchSearch.ReorderSwaps(1, 1, true), Is.Empty);
    }

    [Test]
    public void ReorderSwapsInDoubles()
    {
        // Swapping the two leads is skipped: it only swaps field slots.
        Assert.That(MatchSearch.ReorderSwaps(4, 2, false), Is.EqualTo(new[] { (0, 2), (0, 3), (1, 2), (1, 3) }));
        Assert.That(MatchSearch.ReorderSwaps(4, 2, true),
            Is.EqualTo(new[] { (0, 2), (0, 3), (1, 2), (1, 3), (2, 3) }));
        Assert.That(MatchSearch.ReorderSwaps(2, 2, true), Is.Empty);
    }

    [Test]
    public void DraftWithoutARequestUsesEveryVisibleSet()
    {
        Draft draft = Draft.WholePool(Pool, 3, biddableOnly: false);
        var config = new MatchConfig { Seed = 5, Sims = 300, ScreenSims = 100, MaxBattles = 40_000 };
        MatchResult result = new MatchSearch(Pool, Golden.Tables, Golden.Sim).Search(config, draft);
        TeamSlot[] all = result.Blue.Concat(result.Red).ToArray();
        Assert.That(all, Has.Length.EqualTo(6));
        Assert.That(all.Select(t => Pool.Sets[t.Set].Species.Id), Is.Unique, "no species twice in the match");
        Assert.That(all.Any(t => Pool.Sets[t.Set].Hidden || Pool.Sets[t.Set].Rarity <= 0), Is.False);
    }
}
