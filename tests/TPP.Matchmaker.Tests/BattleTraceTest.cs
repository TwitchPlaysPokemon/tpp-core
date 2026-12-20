using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using NUnit.Framework;
using TPP.Matchmaker.Sim;

namespace TPP.Matchmaker.Tests;

/// <summary>
/// Plays the recorded battles again and compares every turn: the actions the policy chose, the
/// generator state, every Pokémon's HP and a hash of the whole battle state.
/// </summary>
public class BattleTraceTest
{
    private static readonly SimConfig Config = new();

    private static string List(JsonElement e) => e.ValueKind == JsonValueKind.Array
        ? $"[{string.Join(", ", e.EnumerateArray().Select(List))}]"
        : e.GetRawText();

    /// <summary>The first way a turn differs from its record, or null.</summary>
    private static string? CompareTurn(JsonElement expected, ref Battle before, in Turn turn, ref Battle after)
    {
        if (expected.TryGetProperty("before", out JsonElement expectedBefore)
            && Golden.Difference(expectedBefore, Golden.BattleJson(ref before)) is { } beforeDiff)
            return $"state when choosing: {beforeDiff}";

        var acts = new byte[BattleConst.MaxPos];
        var tgts = new byte[BattleConst.MaxPos];
        for (int i = 0; i < BattleConst.MaxPos; i++) (acts[i], tgts[i]) = (turn.Acts[i], turn.Tgts[i]);
        string chosen = $"acts [{string.Join(", ", acts)}] tgts [{string.Join(", ", tgts)}]";
        string recorded = $"acts {List(expected.GetProperty("acts"))} tgts {List(expected.GetProperty("tgts"))}";
        if (chosen != recorded) return $"chose {chosen}, expected {recorded}";

        if (expected.TryGetProperty("after", out JsonElement expectedAfter)
            && Golden.Difference(expectedAfter, Golden.BattleJson(ref after)) is { } afterDiff)
            return $"after {chosen}: {afterDiff}";

        string rng = $"[{after.Rng[0]}, {after.Rng[1]}, {after.Rng[2]}, {after.Rng[3]}]";
        if (rng != List(expected.GetProperty("rng")))
            return $"after {chosen}: rng is {rng}, expected {List(expected.GetProperty("rng"))}";
        var hp = new List<string>();
        var active = new List<string>();
        for (int s = 0; s < 2; s++)
        {
            var side = new List<ushort>();
            for (int i = 0; i < after.Sides[s].N; i++) side.Add(after.Sides[s].Mons[i].Hp);
            hp.Add($"[{string.Join(", ", side)}]");
            active.Add($"[{after.Sides[s].Active[0]}, {after.Sides[s].Active[1]}]");
        }
        string state = $"hp [{string.Join(", ", hp)}] active [{string.Join(", ", active)}] " +
                       $"weather {after.Weather} outcome {after.Outcome}";
        string expectedState =
            $"hp {List(expected.GetProperty("hp"))} active {List(expected.GetProperty("active"))} " +
            $"weather {expected.GetProperty("weather").GetInt32()} outcome {expected.GetProperty("outcome").GetInt32()}";
        if (state != expectedState) return $"after {chosen}: {state}, expected {expectedState}";
        string hash = Golden.StateHash(ref after);
        return hash == expected.GetProperty("hash").GetString()
            ? null
            : $"after {chosen}: the state differs somewhere other than rng, hp, active, weather and outcome";
    }

    /// <summary>Plays one recorded battle; the first difference from the record, or null.</summary>
    public static string? Replay(string line)
    {
        using JsonDocument doc = JsonDocument.Parse(line);
        JsonElement record = doc.RootElement;
        Battle b = Golden.ReadBattle(record.GetProperty("start"));
        if (Golden.StateHash(ref b) != record.GetProperty("start_hash").GetString())
            return "start: " + (Golden.Difference(record.GetProperty("start"), Golden.BattleJson(ref b))
                                ?? "the state read back has a different hash");
        JsonElement turns = record.GetProperty("turns");
        int played = 0;
        string? failure = null;
        try
        {
            BattleRunner.RunBattleTraced(ref b, Golden.Sim, Config, (ref Battle before, in Turn turn, ref Battle after) =>
            {
                if (failure != null) return;
                if (played >= turns.GetArrayLength())
                    failure = $"turn {played + 1}: the recorded battle was over after {played} turns";
                else if (CompareTurn(turns[played], ref before, in turn, ref after) is { } difference)
                    failure = $"turn {played + 1}: {difference}";
                played++;
            });
        }
        catch (Exception e) when (failure == null)
        {
            string where = e.StackTrace?.Split('\n').FirstOrDefault(l => l.Contains("TPP.Matchmaker"))?.Trim() ?? "";
            return $"turn {played + 1}: {e.GetType().Name}: {e.Message} {where}";
        }
        if (failure != null) return failure;
        if (played != turns.GetArrayLength())
            return $"ended after {played} turns, the record has {turns.GetArrayLength()}";
        if (Golden.StateHash(ref b) != record.GetProperty("end_hash").GetString())
            return "end: " + (Golden.Difference(record.GetProperty("end"), Golden.BattleJson(ref b))
                              ?? "the state has a different hash");
        return null;
    }

    private static void AssertReplays(IReadOnlyList<(string Name, string Line)> battles)
    {
        var failures = new ConcurrentBag<(int Index, string Message)>();
        Parallel.For(0, battles.Count, i =>
        {
            if (Replay(battles[i].Line) is { } failure) failures.Add((i, $"{battles[i].Name}: {failure}"));
        });
        Assert.That(failures.OrderBy(f => f.Index).Take(8).Select(f => f.Message), Is.Empty,
            $"{failures.Count} of {battles.Count} battles differ from the recording");
    }

    /// <summary>A battle record played again from its start, with the turns and the end as they are now.</summary>
    private static string Rerecord(string line)
    {
        JsonObject record = JsonNode.Parse(line)!.AsObject();
        using JsonDocument start = JsonDocument.Parse(record["start"]!.ToJsonString());
        Battle b = Golden.ReadBattle(start.RootElement);
        var turns = new JsonArray();
        BattleRunner.RunBattleTraced(ref b, Golden.Sim, Config, (ref Battle _, in Turn turn, ref Battle after) =>
        {
            var acts = new JsonArray();
            var tgts = new JsonArray();
            for (int i = 0; i < BattleConst.MaxPos; i++)
            {
                acts.Add(turn.Acts[i]);
                tgts.Add(turn.Tgts[i]);
            }
            var hp = new JsonArray();
            var active = new JsonArray();
            for (int s = 0; s < 2; s++)
            {
                var side = new JsonArray();
                for (int i = 0; i < after.Sides[s].N; i++) side.Add(after.Sides[s].Mons[i].Hp);
                hp.Add(side);
                active.Add(new JsonArray(after.Sides[s].Active[0], after.Sides[s].Active[1]));
            }
            turns.Add(new JsonObject
            {
                ["acts"] = acts,
                ["tgts"] = tgts,
                ["rng"] = new JsonArray(after.Rng[0], after.Rng[1], after.Rng[2], after.Rng[3]),
                ["hp"] = hp,
                ["active"] = active,
                ["weather"] = (int)after.Weather,
                ["outcome"] = (int)after.Outcome,
                ["hash"] = Golden.StateHash(ref after),
            });
        });
        Battle again = Golden.ReadBattle(start.RootElement);
        return new JsonObject
        {
            ["suite"] = record["suite"]!.DeepClone(),
            ["index"] = record["index"]!.DeepClone(),
            ["blue"] = record["blue"]!.DeepClone(),
            ["red"] = record["red"]!.DeepClone(),
            ["start"] = record["start"]!.DeepClone(),
            ["start_hash"] = Golden.StateHash(ref again),
            ["turns"] = turns,
            ["end"] = Golden.BattleJson(ref b),
            ["end_hash"] = Golden.StateHash(ref b),
        }.ToJsonString(Golden.Compact);
    }

    [OneTimeSetUp]
    public void Record()
    {
        if (!Golden.Recording) return;
        string[] lines = File.ReadLines(Golden.Vendored("battles_sample.jsonl")).Where(l => l.Length > 0).ToArray();
        var recorded = new string[lines.Length];
        Parallel.For(0, lines.Length, i => recorded[i] = Rerecord(lines[i]));
        Golden.Write("battles_sample.jsonl", string.Join("\n", recorded) + "\n");
        Golden.Write("sim_config.json", Golden.Record(Config).ToJsonString(Golden.Indented) + "\n");
    }

    /// <summary>Twenty recorded battles for each of 23 rule suites.</summary>
    [Test]
    public void PlaysTheSampleBattles()
    {
        var battles = new List<(string, string)>();
        foreach (JsonElement record in Golden.ReadJsonLines(Golden.Vendored("battles_sample.jsonl")))
            battles.Add(($"{record.GetProperty("suite").GetString()} #{record.GetProperty("index").GetInt32()}",
                record.GetRawText()));
        Assert.That(battles, Is.Not.Empty);
        AssertReplays(battles);
    }

    [Test]
    public void DefaultConfigIsTheRecordedConfig()
    {
        JsonElement expected = Golden.ReadJson(Golden.Vendored("sim_config.json"));
        Assert.That(Golden.Difference(expected, Golden.Record(Config)), Is.Null);
    }
}
