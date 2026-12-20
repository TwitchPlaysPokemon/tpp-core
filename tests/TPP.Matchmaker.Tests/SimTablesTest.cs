using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using NUnit.Framework;
using TPP.Matchmaker.Data;
using TPP.Matchmaker.Sim;

namespace TPP.Matchmaker.Tests;

public class SimTablesTest
{
    private static readonly JsonElement Recorded = Golden.ReadJson(Golden.Vendored("tables.json"));
    private static readonly SortedDictionary<string, JsonNode> ToRecord = new(StringComparer.Ordinal);

    /// <summary>Checks one part of the compiled tables against <c>tables.json</c>, or notes it to record.</summary>
    private static void AssertSame(string property, JsonNode actual)
    {
        if (Golden.Recording)
            lock (ToRecord) ToRecord[property] = actual;
        else
            Assert.That(Golden.Difference(Recorded.GetProperty(property), actual, property), Is.Null);
    }

    /// <summary>Writes the noted parts: one line for each move, ability and item, so a change reads as a diff.</summary>
    [OneTimeTearDown]
    public void Record()
    {
        if (!Golden.Recording) return;
        var text = new System.Text.StringBuilder("{\n");
        int written = 0;
        foreach ((string property, JsonNode value) in ToRecord)
        {
            text.Append($"\"{property}\": ");
            if (value is JsonArray { Count: > 0 } array && array[0] is JsonObject or JsonArray)
                text.Append("[\n").AppendJoin(",\n", array.Select(e => "  " + e!.ToJsonString(Golden.Compact)))
                    .Append("\n]");
            else
                text.Append(value.ToJsonString(Golden.Compact));
            text.Append(++written < ToRecord.Count ? ",\n" : "\n");
        }
        Golden.Write("tables.json", text.Append("}\n").ToString());
    }

    private static JsonArray Stages(Stages7 stages)
    {
        var array = new JsonArray();
        for (int i = 0; i < Stage.Count; i++) array.Add(stages[i]);
        return array;
    }

    [Test]
    public void EffectKindsKeepTheirNumbers()
    {
        AssertSame("move_effects", Golden.Array(Enum.GetNames<MoveEffect>()));
        AssertSame("ability_effects", Golden.Array(Enum.GetNames<AbilityEffect>()));
        AssertSame("item_effects", Golden.Array(Enum.GetNames<ItemEffect>()));
    }

    [Test]
    public void MovesAreAsRecorded()
    {
        AssertSame("move_names", Golden.Array(Golden.Sim.MoveNames));
        AssertSame("moves", new JsonArray(Golden.Sim.Moves.Select(m => (JsonNode)new JsonObject
        {
            ["power"] = m.Power,
            ["id"] = m.Id,
            ["type_"] = m.Type,
            ["category"] = m.Category,
            ["accuracy"] = m.Accuracy,
            ["priority"] = m.Priority,
            ["effect"] = (int)m.Effect,
            ["target"] = m.Target,
            ["status"] = m.Status,
            ["crit"] = m.Crit,
            ["stages"] = Stages(m.Stages),
            ["sec_chance"] = m.SecChance,
            ["sec_stages"] = Stages(m.SecStages),
            ["sec_target"] = m.SecTarget,
            ["sec_status"] = m.SecStatus,
            ["sec_flinch"] = m.SecFlinch,
            ["sec_confuse"] = m.SecConfuse,
            ["recoil"] = m.Recoil,
            ["drain"] = m.Drain,
            ["percent"] = m.Percent,
            ["hits_min"] = m.HitsMin,
            ["hits_max"] = m.HitsMax,
            ["arg"] = m.Arg,
            ["pp"] = m.Pp,
            ["scope"] = m.Scope,
            ["flags"] = m.Flags,
        }).ToArray()));
    }

    [Test]
    public void AbilitiesAreAsRecorded()
    {
        AssertSame("ability_names", Golden.Array(Golden.Tables.Abilities));
        AssertSame("abilities", new JsonArray(Golden.Sim.Abilities.Select(a => (JsonNode)new JsonObject
        {
            ["effect"] = (int)a.Effect,
            ["arg"] = a.Arg,
            ["arg2"] = a.Arg2,
        }).ToArray()));
    }

    [Test]
    public void ItemsAreAsRecorded()
    {
        AssertSame("item_names", Golden.Array(Golden.Tables.Items));
        AssertSame("items", new JsonArray(Golden.Sim.Items.Select(i => (JsonNode)new JsonObject
        {
            ["effect"] = (int)i.Effect,
            ["arg"] = i.Arg,
            ["percent"] = i.Percent,
            ["fling"] = i.Fling,
            ["fling_effect"] = i.FlingEffect,
            ["berry"] = i.Berry,
            ["species"] = new JsonArray(i.Species0, i.Species1),
        }).ToArray()));
    }

    [Test]
    public void ChartsAndIdsAreAsRecorded()
    {
        JsonArray Rows<T>(T[] flat) => new(Enumerable.Range(0, GameTables.NumTypes).Select(a =>
            (JsonNode)Golden.Array(flat.Skip(a * GameTables.NumTypes).Take(GameTables.NumTypes))).ToArray());

        AssertSame("charts", new JsonArray(Golden.Sim.Charts.Select(c => (JsonNode)new JsonObject
        {
            ["mult"] = Rows(c.Mult),
            ["ignorable"] = Rows(c.Ignorable),
        }).ToArray()));
        AssertSame("struggle", JsonValue.Create(Golden.Sim.Struggle));
        AssertSame("metronome", Golden.Array(Golden.Sim.Metronome));
        AssertSame("weights", Golden.Array(Golden.Sim.Weights));
        KnownIds ids = Golden.Sim.Ids;
        AssertSame("ids", new JsonObject
        {
            ["tri_attack"] = ids.TriAttack,
            ["conversion"] = ids.Conversion,
            ["curse"] = ids.Curse,
            ["sketch"] = ids.Sketch,
            ["transform"] = ids.Transform,
            ["insomnia"] = ids.Insomnia,
            ["wonder_guard"] = ids.WonderGuard,
            ["multitype"] = ids.Multitype,
            ["truant"] = ids.Truant,
        });
    }

    [Test]
    public void LooksUpEffectsByName()
    {
        Effects e = Effects.Default;
        Assert.That(e.ForMove("shadow ball")!.Secondary!.Chance, Is.EqualTo(20));
        Assert.That(e.ForMove("Shadow Ball")!.Secondary!.Stages[Stage.SpD], Is.EqualTo(-1));
        Assert.That(e.ForMove("Sucker Punch")!.Priority, Is.EqualTo(1));
        Assert.That(e.ForMove("Sucker Punch")!.Effect, Is.EqualTo(MoveEffect.SuckerPunch));
        Assert.That(e.ForAbility("Levitate")!.Effect, Is.EqualTo(AbilityEffect.GroundImmune));
        Assert.That(e.ForAbility("Blaze")!.Type, Is.EqualTo("Fire"));
        Assert.That(e.ForItem("choice band")!.Stat, Is.EqualTo(Stage.Atk));
        Assert.That(e.ForFling("iron ball"), Is.EqualTo(new FlingSpec(130)));
        Assert.That(e.ForFling("Flame Orb"), Is.EqualTo(new FlingSpec(30, StatusCode.Brn)));
        Assert.That(e.ForMove("Tackel"), Is.Null);
    }

    [Test]
    public void RejectsMistakesInAnEffectTable()
    {
        Assert.That(
            () => new Effects(moves: [new("Tackle", new MoveSpec()), new("TACKLE", new MoveSpec())]),
            Throws.InstanceOf<System.IO.InvalidDataException>().With.Message.Contains("twice"));
        Assert.That(
            () => new SimTables(Golden.Tables, new Effects(moves: [new("Tackel", new MoveSpec())])),
            Throws.InstanceOf<System.IO.InvalidDataException>().With.Message.Contains("tackel"));
        Assert.That(
            () => new SimTables(Golden.Tables, new Effects(groups: [(MoveFlag.Heal, ["Recovr"])])),
            Throws.InstanceOf<System.IO.InvalidDataException>().With.Message.Contains("Recovr"));
        Assert.That(
            () => new SimTables(Golden.Tables, new Effects(
                abilities: [new("Blaze", new AbilitySpec(AbilityEffect.PinchBoost) { Type = "Fir" })])),
            Throws.InstanceOf<System.IO.InvalidDataException>().With.Message.Contains("Fir"));
    }
}
