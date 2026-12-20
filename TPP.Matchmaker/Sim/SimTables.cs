using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using TPP.Matchmaker.Data;

namespace TPP.Matchmaker.Sim;

/// <summary>Seven stat stage changes (atk def spA spD spe acc eva).</summary>
[InlineArray(Stage.Count)]
public struct Stages7
{
    private sbyte _e0;
}

/// <summary>A move as the simulator sees it.</summary>
public struct MoveRec
{
    public ushort Power;
    public ushort Id;
    public byte Type;
    public byte Category;
    /// <summary>0 = never misses.</summary>
    public byte Accuracy;
    public sbyte Priority;
    public MoveEffect Effect;
    public byte Target;
    public byte Status;
    public byte Crit;
    public Stages7 Stages;
    public byte SecChance;
    public Stages7 SecStages;
    public byte SecTarget;
    public byte SecStatus;
    public byte SecFlinch;
    public byte SecConfuse;
    public byte Recoil;
    public byte Drain;
    public byte Percent;
    public byte HitsMin;
    public byte HitsMax;
    public short Arg;
    public byte Pp;
    /// <summary>Gen 4 target class (<see cref="Sim.Scope"/>).</summary>
    public byte Scope;
    /// <summary><see cref="MoveFlag"/> bits.</summary>
    public uint Flags;

    public readonly bool IsDamaging() => Category != Sim.Category.Status;
    public readonly bool Has(uint flag) => (Flags & flag) != 0;
}

public struct AbilityRec
{
    public AbilityEffect Effect;
    public byte Arg;
    public byte Arg2;
}

public struct ItemRec
{
    /// <summary><see cref="FlingEffect"/>: the target flinches.</summary>
    public const byte FlingFlinch = 0x80;

    public ItemEffect Effect;
    public byte Arg;
    public byte Percent;
    /// <summary>Fling's power with this item (0: can't be flung).</summary>
    public byte Fling;
    /// <summary>What the flung item does: a <see cref="StatusCode"/>, or <see cref="FlingFlinch"/>.</summary>
    public byte FlingEffect;
    /// <summary>1 for a berry (Pluck, Bug Bite and Fling make it eaten).</summary>
    public byte Berry;
    public ushort Species0;
    public ushort Species1;
    /// <summary>The type an Arceus plate gives Judgment (Normal for any other item).</summary>
    public byte PlateType;
    /// <summary>Type and power of Natural Gift with this berry (power 0: none).</summary>
    public byte GiftType;
    public byte GiftPower;

    /// <summary>Items that still work for a Pokémon with Klutz (gen 4: Macho Brace and the Power items).</summary>
    public readonly bool IgnoresKlutz() => Effect == ItemEffect.MachoBrace;

    public readonly bool SpeciesOk(ushort species) => Species0 == 0 || Species0 == species || Species1 == species;
}

/// <summary>Moves (<see cref="SimTables.Moves"/> indices) and abilities a few effects refer to by name.</summary>
public readonly record struct KnownIds(
    ushort TriAttack,
    ushort Conversion,
    ushort Curse,
    ushort Sketch,
    ushort Transform,
    ushort Insomnia,
    ushort WonderGuard,
    ushort Multitype,
    ushort Truant);

/// <summary>
/// Compiled lookup tables for the simulator, built from the game tables and the effect table.
/// </summary>
public sealed class SimTables
{
    /// <summary>The data's type charts (<c>normal</c> first), picked per battle.</summary>
    public TypeChart[] Charts { get; }
    public MoveRec[] Moves { get; }
    public string[] MoveNames { get; }
    public AbilityRec[] Abilities { get; }
    public ItemRec[] Items { get; }
    public ushort Struggle { get; }
    /// <summary>Moves Metronome can call (<see cref="Moves"/> indices).</summary>
    public ushort[] Metronome { get; }
    public KnownIds Ids { get; }
    /// <summary>Species weight in hectograms, by national dex id (Low Kick / Grass Knot).</summary>
    public ushort[] Weights { get; }

    /// <summary>
    /// Every move, ability and item named in the effect table must exist in the game data: a misspelt
    /// name would otherwise be silently ignored.
    /// </summary>
    private static void CheckNames(GameTables tables, Effects effects)
    {
        HashSet<string> Known(IEnumerable<string?> names) =>
            names.Where(n => n != null).Select(n => Names.NormalizeGeneric(n!)).ToHashSet();

        HashSet<string> moves = Known(tables.Moves.Select(m => m.Name));
        HashSet<string> abilities = Known(tables.Abilities);
        HashSet<string> items = Known(tables.Items);
        var bad = new List<string>();
        foreach ((string section, IEnumerable<string> names, HashSet<string> known) in new[]
                 {
                     ("moves", effects.Moves.Keys, moves),
                     ("abilities", effects.Abilities.Keys, abilities),
                     ("items", effects.Items.Keys, items),
                     ("fling", effects.Fling.Keys, items),
                 })
            bad.AddRange(names.Where(n => !known.Contains(n)).Select(n => $"{section}: \"{n}\""));
        if (bad.Count > 0)
        {
            bad.Sort(string.CompareOrdinal);
            throw new InvalidDataException(
                $"the effect table names things the game data doesn't have: {string.Join(", ", bad)}");
        }
    }

    private static readonly MoveSpec NoSpec = new();

    public SimTables(GameTables tables, Effects effects)
    {
        CheckNames(tables, effects);

        Moves = new MoveRec[tables.Moves.Count];
        MoveNames = new string[tables.Moves.Count];
        int? struggle = null;
        for (int i = 0; i < tables.Moves.Count; i++)
        {
            MoveData m = tables.Moves[i];
            byte category = m.Category switch
            {
                "Physical" => Category.Physical,
                "Special" => Category.Special,
                _ => Category.Status,
            };
            MoveSpec spec = effects.ForMove(m.Name) ?? NoSpec;
            MoveEffect effect = spec.Effect
                                ?? (category == Category.Status ? MoveEffect.Unimplemented : MoveEffect.Damage);
            // Stat changes without an explicit target act on the foe, except for effects that are
            // inherently self-targeted.
            bool selfDefault = effect is MoveEffect.Heal or MoveEffect.WeatherHeal or MoveEffect.Rest
                or MoveEffect.Protect or MoveEffect.Endure or MoveEffect.Substitute or MoveEffect.BellyDrum
                or MoveEffect.FocusEnergy or MoveEffect.Refresh or MoveEffect.Acupressure;
            var rec = new MoveRec
            {
                Power = (ushort)m.Power,
                Id = (ushort)m.Id,
                Type = (byte)(tables.TypeId(m.Type) ?? TypeId.Normal),
                Category = category,
                Accuracy = (byte)Math.Min(m.Accuracy ?? 0, 255),
                Priority = spec.Priority,
                Effect = effect,
                Target = spec.Target ?? (selfDefault ? EffectTarget.Self : EffectTarget.Foe),
                Status = spec.Status,
                Crit = spec.Crit,
                Stages = spec.Stages,
                SecTarget = EffectTarget.Foe,
                Recoil = spec.Recoil,
                Drain = spec.Drain,
                Percent = spec.Percent,
                Arg = spec.Arg,
                Pp = (byte)Math.Min(m.Pp, 255),
                Scope = Scope.FromName(m.Target),
                Flags = spec.Flags,
            };
            if (rec.Target == EffectTarget.Self) rec.Flags |= MoveFlag.SelfTarget;
            if (spec.Secondary is { } sec)
            {
                rec.SecChance = sec.Chance;
                rec.SecStages = sec.Stages;
                rec.SecTarget = sec.Target;
                rec.SecStatus = sec.Status;
                rec.SecFlinch = (byte)(sec.Flinch ? 1 : 0);
                rec.SecConfuse = (byte)(sec.Confuse ? 1 : 0);
            }
            if (spec.Hits is { } hits) (rec.HitsMin, rec.HitsMax) = hits;
            switch (effect)
            {
                case MoveEffect.TwoTurn:
                    rec.Arg = spec.Charge ?? Charge.Solar;
                    break;
                case MoveEffect.Weather:
                    rec.Arg = spec.Weather ?? WeatherCode.Rain;
                    break;
                case MoveEffect.Screen:
                    rec.Arg = spec.Screen ?? throw new InvalidDataException($"move {m.Name}: no screen given");
                    break;
                case MoveEffect.Hazard:
                    rec.Arg = spec.Hazard ?? throw new InvalidDataException($"move {m.Name}: no hazard given");
                    break;
                case MoveEffect.Unimplemented:
                    rec.Flags |= MoveFlag.Unimplemented;
                    break;
            }
            if (m.Name == "Struggle")
            {
                rec.Effect = MoveEffect.Struggle;
                rec.Flags &= ~MoveFlag.Unimplemented;
                struggle = i;
            }
            Moves[i] = rec;
            MoveNames[i] = m.Name;
        }
        Struggle = (ushort)(struggle ?? throw new InvalidDataException("moves table has no Struggle"));

        Abilities = new AbilityRec[tables.Abilities.Count];
        for (int i = 0; i < Abilities.Length; i++)
        {
            if (tables.Abilities[i] is not { } name) continue;
            if (effects.ForAbility(name) is not { } spec)
            {
                Abilities[i].Effect = AbilityEffect.Unimplemented;
                continue;
            }
            var rec = new AbilityRec { Effect = spec.Effect };
            if (spec.Type != null)
                rec.Arg = (byte)(tables.TypeId(spec.Type)
                                 ?? throw new InvalidDataException($"ability {name}: unknown type {spec.Type}"));
            if (spec.Weather is { } weather) rec.Arg = weather;
            if (spec.Stat is { } stat) rec.Arg2 = (byte)stat;
            if (spec.Status is { } status) rec.Arg = status;
            Abilities[i] = rec;
        }

        Items = new ItemRec[tables.Items.Count];
        for (int i = 0; i < Items.Length; i++)
        {
            if (tables.Items[i] is not { } name) continue;
            var rec = new ItemRec();
            if (effects.ForItem(name) is { } spec)
            {
                rec.Effect = spec.Effect;
                rec.Percent = spec.Percent;
                if (spec.Type != null)
                    rec.Arg = (byte)(tables.TypeId(spec.Type)
                                     ?? throw new InvalidDataException($"item {name}: unknown type {spec.Type}"));
                if (spec.Weather is { } weather) rec.Arg = weather;
                if (spec.Stat is { } stat) rec.Arg = (byte)stat;
                if (spec.Status is { } status) rec.Arg = status;
                if (spec.Species.Count > 0) rec.Species0 = spec.Species[0];
                if (spec.Species.Count > 1) rec.Species1 = spec.Species[1];
            }
            else
            {
                rec.Effect = ItemEffect.Unimplemented;
            }
            bool berry = name.EndsWith(" Berry", StringComparison.Ordinal);
            rec.Berry = (byte)(berry ? 1 : 0);
            if (effects.ForFling(name) is { } fling)
            {
                rec.Fling = fling.Power;
                rec.FlingEffect = fling.Effect;
            }
            // Gen 4: every Berry flings at 10, every Plate at 90.
            else if (berry) rec.Fling = 10;
            else if (name.EndsWith(" Plate", StringComparison.Ordinal)) rec.Fling = 90;
            rec.PlateType = (byte)(tables.TypeId(Forms.MultitypeType(name)) ?? TypeId.Normal);
            if (tables.NaturalGift.TryGetValue(name, out (string Type, int? Power) gift))
            {
                rec.GiftType = (byte)(tables.TypeId(gift.Type) ?? TypeId.Normal);
                rec.GiftPower = (byte)(gift.Power ?? 0);
            }
            Items[i] = rec;
        }

        // Move groups become move flags.
        foreach ((uint bit, IReadOnlyList<string> names) in effects.Groups)
        {
            foreach (string n in names)
            {
                int i = tables.MoveIndex(n)
                        ?? throw new InvalidDataException($"move group: unknown move \"{n}\"");
                Moves[i].Flags |= bit;
            }
        }
        Metronome = Enumerable.Range(0, Moves.Length)
            .Where(i => (Moves[i].Flags & MoveFlag.NoCall) == 0 && i != Struggle)
            .Select(i => (ushort)i).ToArray();

        ushort Move(string n) =>
            (ushort)(tables.MoveIndex(n) ?? throw new InvalidDataException($"moves table has no {n}"));
        ushort Ability(string n) =>
            (ushort)(tables.AbilityId(n) ?? throw new InvalidDataException($"abilities table has no {n}"));
        Ids = new KnownIds(
            TriAttack: Move("Tri Attack"),
            Conversion: Move("Conversion"),
            Curse: Move("Curse"),
            Sketch: Move("Sketch"),
            Transform: Move("Transform"),
            Insomnia: Ability("Insomnia"),
            WonderGuard: Ability("Wonder Guard"),
            Multitype: Ability("Multitype"),
            Truant: Ability("Truant"));

        Charts = tables.TypeCharts.Select(c => c.Chart).ToArray();
        Weights = tables.WeightsHg.ToArray();
    }

    /// <summary>Multiplier × 10 of <paramref name="atk"/> against <paramref name="def"/> in type chart <paramref name="chart"/>.</summary>
    public uint Effectiveness(byte chart, byte atk, byte def) =>
        def >= GameTables.NumTypes || atk >= GameTables.NumTypes ? 10u : Charts[chart][atk, def];

    /// <summary>Whether the entry is one Foresight, Odor Sleuth and Scrappy skip.</summary>
    public bool Ignorable(byte chart, byte atk, byte def) =>
        atk < GameTables.NumTypes && def < GameTables.NumTypes && Charts[chart].IsIgnorable(atk, def);

    /// <summary>The ability with this id (an ability without effect if there is none).</summary>
    public AbilityRec Ability(ushort id) => id < Abilities.Length ? Abilities[id] : default;

    /// <summary>The ability of <paramref name="m"/> as it works now: none while Gastro Acid suppresses it.</summary>
    public AbilityRec AbilityOf(in Mon m) => (m.Vol3 & Vol3.AbilityOff) != 0 ? default : Ability(m.Ability);

    /// <summary>The item with this id (an item without effect if there is none).</summary>
    public ItemRec Item(ushort id) => id < Items.Length ? Items[id] : default;

    /// <summary>Weight of <paramref name="species"/> in hectograms (0 if unknown).</summary>
    public ushort Weight(ushort species) => species < Weights.Length ? Weights[species] : (ushort)0;

    /// <summary>
    /// The item Fling and Natural Gift use: Klutz doesn't stop them, Embargo does.
    /// </summary>
    public ItemRec Usable(in Mon m) => m.HasItem() && m.EmbargoCtr == 0 ? Item(m.Item) : default;

    /// <summary>
    /// The item <paramref name="m"/> holds, as far as it has any effect: none once used up, set aside by
    /// Embargo, or suppressed by Klutz.
    /// </summary>
    public ItemRec Held(in Mon m)
    {
        if (!m.HasItem() || m.EmbargoCtr > 0) return default;
        ItemRec it = Item(m.Item);
        if (AbilityOf(in m).Effect == AbilityEffect.Klutz && !it.IgnoresKlutz()) return default;
        return it;
    }
}
