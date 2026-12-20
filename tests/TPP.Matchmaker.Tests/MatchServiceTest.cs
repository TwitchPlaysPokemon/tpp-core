using System;
using System.Diagnostics;
using System.IO;
using System.Text.Json.Nodes;
using System.Threading;
using NUnit.Framework;
using TPP.Matchmaker.Matching;
using TPP.Matchmaker.Sim;

namespace TPP.Matchmaker.Tests;

/// <summary>The service behind the HTTP endpoints: requests in, matches or coded errors out.</summary>
public class MatchServiceTest
{
    private const string Quick = """ "search": {"sims": 80, "screen_sims": 30, "max_battles": 1500, "tolerance": 0.06""";
    private const string Teams =
        """{"pools": {"all": {}}, "blue": [{"pool": "all", "count": 3}], "red": [{"pool": "all", "count": 3}],""";

    private const string OneEach = """{"pools": {"all": {}}, "blue": [{"pool": "all"}], "red": [{"pool": "all"}],""";

    private static MatchService Service(string? setsPath = null, int maxBattles = 2_000_000) =>
        new(setsPath ?? Golden.Vendored("match_sets.json"), Golden.Tables, Golden.Sim, maxBattles);

    [Test]
    public void MakesTheSameMatchForTheSameSeed()
    {
        MatchService service = Service();
        string request = Teams + Quick + """, "seed": 5}}""";
        JsonObject first = service.Match(request), second = service.Match(request);
        Assert.That(first.ToJsonString(), Is.EqualTo(second.ToJsonString()));
        Assert.That(first["seed"]!.GetValue<ulong>(), Is.EqualTo(5ul));
        Assert.That(first["sets_hash"]!.GetValue<string>(), Is.EqualTo(service.Current.Hash).And.Length.EqualTo(64));
        Assert.That(first["blue"]!.AsArray(), Has.Count.EqualTo(3));
        Assert.That(first["turns"]!["avg"]!.GetValue<double>(), Is.GreaterThan(0));
    }

    [Test]
    public void PicksAndReportsASeedWhenNoneIsGiven()
    {
        MatchService service = Service();
        string request = Teams + Quick + "}}";
        ulong first = service.Match(request)["seed"]!.GetValue<ulong>();
        ulong second = service.Match(request)["seed"]!.GetValue<ulong>();
        Assert.That(first, Is.Not.EqualTo(second));
    }

    [TestCase("""{"pools": {"all": {}""", MatchServiceException.UnreadableRequest)]
    [TestCase("""{"pools": {"all": {}}, "blue": [{"pool": "all"}], "red": [{"pool": "all"}], "sarch": {}}""",
        MatchServiceException.UnreadableRequest)]
    [TestCase("""{"pools": {"\ud800": {}}, "blue": [{"pool": "\ud800"}], "red": [{"pool": "\ud800"}]}""",
        MatchServiceException.UnreadableRequest)]
    [TestCase("""{"pools": {"all": {}}, "blue": [{"set": "Mew:Nope"}], "red": [{"pool": "all"}]}""",
        MatchServiceException.InvalidRequest)]
    [TestCase(OneEach + """ "rules": {"format": "doubles"}}""", MatchServiceException.NoMatch)]
    public void RefusesARequestWithACode(string request, string code)
    {
        var e = Assert.Throws<MatchServiceException>(() => Service().Match(request))!;
        Assert.That(e.Code, Is.EqualTo(code), e.Message);
        Assert.That(e.Message, Is.Not.Empty);
    }

    [Test]
    public void CapsTheBattlesOfARequest()
    {
        JsonObject match = Service(maxBattles: 300).Match(
            Teams + """ "search": {"seed": 3, "sims": 80, "screen_sims": 30, "max_battles": 100000, """ +
            """ "tolerance": 0.001}}""");
        Assert.That(match["search"]!["battles"]!.GetValue<int>(), Is.InRange(1, 300));
        Assert.That(match["search"]!["converged"]!.GetValue<bool>(), Is.False);
    }

    /// <summary>However a request spreads its battles, it can't get past the service's limit.</summary>
    [TestCase(""" "sims": 200000 """)]
    [TestCase(""" "screen_sims": 2147483647 """)]
    [TestCase(""" "sims": 80, "screen_sims": 30, "candidates": 2147483647, "max_swaps": 2147483647 """)]
    [TestCase(""" "sims": 1, "screen_sims": 1, "max_rounds": 2147483647 """)]
    public void NoSettingGetsPastTheBattleLimit(string search)
    {
        JsonObject match = Service(maxBattles: 500).Match(
            Teams + """ "search": {"seed": 3, "tolerance": 0.0001,""" + search + "}}");
        Assert.That(match["search"]!["battles"]!.GetValue<int>(), Is.InRange(1, 500));
    }

    /// <summary>
    /// Blue's first slot takes one of two sets, and its second needs the first of them: half of the drafts
    /// come to a dead end, which must not end the search.
    /// </summary>
    [Test]
    public void DraftsAgainAfterADeadEnd()
    {
        MatchService service = Service();
        for (int seed = 0; seed < 20; seed++)
        {
            JsonObject match = service.Match("""
                {"pools": {"either": {"sets": ["Snorlax:A", "Tauros:A"]}, "one": {"sets": ["Snorlax:A"]},
                           "foe": {"sets": ["Gengar:A"]}},
                 "blue": [{"pool": "either"}, {"pool": "one"}], "red": [{"pool": "foe"}],
                 "search": {"sims": 20, "screen_sims": 20, "max_rounds": 8, "seed": 
                """ + seed + "}}");
            Assert.That(match["blue"]!.AsArray(), Has.Count.EqualTo(2));
        }
    }

    [Test]
    public void RefusesADraftThatCanNeverWork()
    {
        var e = Assert.Throws<MatchServiceException>(() => Service().Match("""
            {"pools": {"one": {"sets": ["Snorlax:A"]}}, "blue": [{"pool": "one"}], "red": [{"pool": "one"}],
             "search": {"max_rounds": 2147483647}}
            """))!;
        Assert.That(e.Code, Is.EqualTo(MatchServiceException.NoMatch));
        Assert.That(e.Message, Does.Contain("red slot 1").And.Contain("no set left"));
    }

    [Test]
    public void BattlesAddUpTheSameInSeveralBatches()
    {
        var battles = new Battle[30];
        for (int i = 0; i < battles.Length; i++)
            (battles[i].Turn, battles[i].Outcome) = ((byte)(i + 1), (byte)(i % 3 + 1));
        var tally = new BattleTally();
        tally.Add(battles.AsSpan(0, 12));
        tally.Add(battles.AsSpan(12));
        BattleStats stats = tally.Stats();
        Assert.That((stats.Battles, stats.BlueWins, stats.RedWins, stats.Draws), Is.EqualTo((30, 10, 10, 10)));
        Assert.That(stats.AvgTurns, Is.EqualTo(15.5));
        Assert.That(stats.P90Turns, Is.EqualTo(27));
        Assert.That(stats.PBlue, Is.EqualTo(0.5));
    }

    [Test]
    public void ReloadsTheSetFileAndKeepsTheOldSetsIfItIsBroken()
    {
        string path = Path.Combine(TestContext.CurrentContext.WorkDirectory,
            $"reload-{TestContext.CurrentContext.Test.ID}.json");
        try
        {
            File.Copy(Golden.Vendored("match_sets.json"), path, overwrite: true);
            MatchService service = Service(path);
            MatchService.Loaded before = service.Current;
            Assert.That(service.Status()["sets"]!.GetValue<int>(), Is.EqualTo(before.Pool.Sets.Count));

            JsonArray sets = JsonNode.Parse(File.ReadAllText(path))!.AsArray();
            sets.RemoveAt(0);
            File.WriteAllText(path, sets.ToJsonString());
            MatchService.Loaded after = service.Reload();
            Assert.That(after.Pool.Sets, Has.Count.EqualTo(before.Pool.Sets.Count - 1));
            Assert.That(after.Hash, Is.Not.EqualTo(before.Hash));
            Assert.That(service.Status()["sets_hash"]!.GetValue<string>(), Is.EqualTo(after.Hash));

            File.WriteAllText(path, "[{");
            var e = Assert.Throws<MatchServiceException>(() => service.Reload())!;
            Assert.That(e.Code, Is.EqualTo(MatchServiceException.ReloadFailed));
            Assert.That(service.Current, Is.SameAs(after), "the sets loaded before stay in use");

            File.Delete(path);
            Assert.That(Assert.Throws<MatchServiceException>(() => service.Reload())!.Code,
                Is.EqualTo(MatchServiceException.ReloadFailed));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test]
    public void ACancelledSearchStops()
    {
        using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        var watch = Stopwatch.StartNew();
        Assert.Catch<OperationCanceledException>(() => Service(maxBattles: int.MaxValue).Match("""
            {"pools": {"all": {}}, "blue": [{"pool": "all", "count": 3}], "red": [{"pool": "all", "count": 3}],
             "search": {"seed": 1, "tolerance": 1e-9, "max_rounds": 1000000, "max_battles": 2000000000}}
            """, cancel.Token));
        Assert.That(watch.Elapsed, Is.LessThan(TimeSpan.FromSeconds(5)));
    }
}
