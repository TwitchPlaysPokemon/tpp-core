using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using NUnit.Framework;
using TPP.Matchmaker.Sets;

namespace TPP.Matchmaker.Tests;

public class CompiledSetsTest
{
    /// <summary>A set as JSON, for comparing two loaders' results field by field.</summary>
    private static JsonObject Json(PopulatedSet s) => new()
    {
        ["species"] = JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(s.Species)),
        ["setname"] = s.SetName, ["displayname"] = s.DisplayName, ["ingamename"] = s.IngameName,
        ["nature"] = s.Nature.Id, ["ivs"] = Golden.Array(s.Ivs), ["evs"] = Golden.Array(s.Evs),
        ["stats"] = Golden.Array(s.Stats), ["level"] = s.Level, ["happiness"] = s.Happiness, ["form"] = s.Form,
        ["shiny"] = s.Shiny, ["biddable"] = s.Biddable, ["hidden"] = s.Hidden, ["rarity"] = s.Rarity,
        ["curr_hp"] = s.CurrHp, ["ability"] = Golden.Array(s.Ability), ["item"] = Golden.Array(s.Item),
        ["ball"] = Golden.Array(s.Ball), ["gender"] = Golden.Array(s.Gender),
        ["moves"] = new JsonArray(s.Moves.Select(slot => (JsonNode?)new JsonArray(
            slot.Select(m => (JsonNode?)new JsonArray(m.Move, m.Pp, m.PpUps)).ToArray())).ToArray()),
        ["combinations"] = Groups(s.Combinations),
        ["separations"] = Groups(s.Separations),
        ["tags"] = Golden.Array(s.Tags.Order(StringComparer.Ordinal)),
    };

    private static JsonArray Groups(IReadOnlyList<IReadOnlyList<string?>> groups) =>
        new(groups.Select(g => (JsonNode?)Golden.Array(g.Order(StringComparer.Ordinal))).ToArray());

    private static (SetPool Pool, LoadReport Report) Sample() =>
        CompiledSets.Load(Golden.Vendored("compiled_sample.json"), Golden.Tables);

    [Test]
    public void ReadsSetsAsCompiled()
    {
        (SetPool pool, LoadReport report) = Sample();
        Assert.That(report.Errors, Is.Empty);
        Assert.That(pool.Sets.Select(s => s.Key), Is.EqualTo(new[]
        {
            "493:Halloween", "43:Halloween-FC", "81:Halloween-FC", "398:a-Mixed", "118:l-Mixed", "312:Shiny",
            "11:Rough Skin", "263:Nuke", "15:KAPOW", "32:l-Mixed", "386:Halloween2", "416:Halloween",
        }));

        PopulatedSet arceus = pool.Sets[pool.Find("Arceus:Halloween")];
        Assert.That(arceus.Species.Types, Is.EqualTo(new[] { "Ghost" }));
        Assert.That(arceus.Species.Color, Is.EqualTo("Ghost"), "pokecat writes the colour as a one-element list");
        Assert.That(arceus.Species.GenderRatios, Is.Null);
        Assert.That(arceus.Gender, Is.EqualTo(new string?[] { null }));
        Assert.That(arceus.Item.Select(i => Golden.Tables.ItemName(i)), Is.EqualTo(new[] { "Spooky Plate" }));
        Assert.That(arceus.Stats[0], Is.EqualTo(350));
        Assert.That(arceus.Tags, Does.Contain("color+['Ghost']"), "tags are taken as written");

        PopulatedSet oddish = pool.Sets[pool.Find("43:Halloween-FC")];
        Assert.That(oddish.IngameName, Is.EqualTo("?$ 4MN ?"), "the name as cleaned for PBR");
        Assert.That(oddish.Ability, Is.EqualTo(new[] { 0 }));
        Assert.That(oddish.Item, Is.EqualTo(new[] { 0 }));

        PopulatedSet goldeen = pool.Sets[pool.Find("118:l-Mixed")];
        Assert.That(goldeen.Level, Is.EqualTo(5));
        Assert.That(goldeen.Ability.Select(a => Golden.Tables.AbilityName(a)), Is.EqualTo(new[] { "Water Veil", "Swift Swim" }));
        Assert.That(goldeen.Combinations, Is.EqualTo(new[] { new[] { "Swift Swim", "Rain Dance" } }));
        Assert.That(goldeen.Separations, Is.EqualTo(new[] { new[] { "Water Veil", "Rain Dance" } }));

        PopulatedSet deoxys = pool.Sets[pool.Find("386:Halloween2")];
        Assert.That(deoxys.Form, Is.EqualTo(1));
        Assert.That(deoxys.Species.BaseStats.Atk, Is.EqualTo(180), "the form's base stats");

        PopulatedSet metapod = pool.Sets[pool.Find("11:Rough Skin")];
        Assert.That(metapod.Moves, Has.Count.EqualTo(1));
        Assert.That(pool.Sets[pool.Find("15:KAPOW")].Rarity, Is.EqualTo(0.0));
    }

    [Test]
    public void SetsFromTheFileCanBeDraftedAndPlayed()
    {
        SetPool pool = Sample().Pool;
        var rng = new Rng(3);
        foreach (PopulatedSet set in pool.Sets)
        {
            InstantiatedSet? inst = Instantiation.Instantiate(set, Golden.Tables, ref rng);
            Assert.That(inst, Is.Not.Null, set.Key);
            Assert.That(Instantiation.CheckRestrictions(set, [
                .. inst!.Moves.Select(m => (string?)Golden.Tables.Moves[m.Move].Name),
                Golden.Tables.ItemName(inst.Item), Golden.Tables.AbilityName(inst.Ability),
            ]), set.Key);
            Assert.That(Sim.Mon.Build(set, inst, 0, Golden.Tables, Golden.Sim).MaxHp, Is.EqualTo(set.Stats[0]));
        }
        var request = Matching.MatchRequest.Parse(
            """
            {"pools": {"all": {}}, "blue": [{"pool": "all", "count": 2}], "red": [{"pool": "all", "count": 2}],
             "search": {"seed": 1, "sims": 40, "screen_sims": 20, "max_battles": 400}}
            """);
        (Matching.Draft draft, Matching.MatchConfig config) = request.Resolve(pool, Golden.Tables);
        Matching.MatchResult match = new Matching.MatchSearch(pool, Golden.Tables, Golden.Sim).Search(config, draft);
        Assert.That(match.Blue.Concat(match.Red).Select(t => pool.Sets[t.Set].Key), Does.Not.Contain("15:KAPOW"),
            "a rarity of 0 is never drafted");
    }

    [Test]
    public void LeavesOutEntriesItCannotUse()
    {
        JsonArray entries = JsonNode.Parse(File.ReadAllText(Golden.Vendored("compiled_sample.json")))!.AsArray();
        JsonNode Copy(int i, Action<JsonNode> change)
        {
            JsonNode copy = entries[i]!.DeepClone();
            copy["setname"] = $"copy {entries.Count}";
            change(copy);
            entries.Add(copy);
            return copy;
        }

        int good = entries.Count;
        Copy(0, e => e["moves"]![0]![0]!["id"] = 9999);
        Copy(0, e => e["ability"]![0]!["id"] = 5000);
        Copy(0, e => e.AsObject().Remove("stats"));
        Copy(0, e => e["nature"]!["id"] = 99);
        Copy(0, e => e["gender"] = new JsonArray("x"));
        Copy(0, e => e["setname"] = "Halloween");
        entries.Add("not a set");
        using var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(entries.ToJsonString()));
        (SetPool pool, LoadReport report) = CompiledSets.Read(stream, "sample.json", Golden.Tables);
        Assert.That(pool.Sets, Has.Count.EqualTo(good));
        Assert.That(report.Errors.Select(e => (e.Doc, e.Message)), Is.EqualTo(new[]
        {
            (good, "moves.id: unknown move 9999"),
            (good + 1, $"ability.id: expected a whole number from 0 to {Golden.Tables.Abilities.Count - 1}, found 5000"),
            (good + 2, "missing field `stats`"),
            (good + 3, "nature.id: unknown nature 99"),
            (good + 4, "gender: expected a non-empty list of \"m\", \"f\" or null"),
            (good + 5, "duplicate set \"Halloween\" for species 493 (Arceus): already defined by entry 0"),
            (good + 6, "not a set"),
        }));
        Assert.Throws<InvalidDataException>(() =>
            CompiledSets.Read(new MemoryStream("{}"u8.ToArray()), "sample.json", Golden.Tables));
        Assert.Throws<InvalidDataException>(() =>
            CompiledSets.Read(new MemoryStream("[{"u8.ToArray()), "sample.json", Golden.Tables));
    }
}
