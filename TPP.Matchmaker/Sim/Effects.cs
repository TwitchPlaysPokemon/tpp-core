using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TPP.Matchmaker.Data;

namespace TPP.Matchmaker.Sim;

/// <summary>An effect a damaging move has some of the time.</summary>
public sealed class SecondarySpec
{
    /// <summary>Percent.</summary>
    public byte Chance { get; init; }
    /// <summary>An <see cref="EffectTarget"/>.</summary>
    public byte Target { get; init; } = EffectTarget.Foe;
    public Stages7 Stages { get; init; }
    /// <summary>A <see cref="StatusCode"/>.</summary>
    public byte Status { get; init; }
    public bool Flinch { get; init; }
    public bool Confuse { get; init; }
}

public sealed class MoveSpec
{
    public MoveEffect? Effect { get; init; }
    public sbyte Priority { get; init; }
    /// <summary>An <see cref="EffectTarget"/> for stages, a status or confusion; the effect's usual one if null.</summary>
    public byte? Target { get; init; }
    public Stages7 Stages { get; init; }
    /// <summary>A <see cref="StatusCode"/>.</summary>
    public byte Status { get; init; }
    public SecondarySpec? Secondary { get; init; }
    /// <summary>Recoil is the damage dealt divided by this (0: none).</summary>
    public byte Recoil { get; init; }
    /// <summary>Drain as percent of damage dealt.</summary>
    public byte Drain { get; init; }
    /// <summary>Generic percent parameter (heal amount, …).</summary>
    public byte Percent { get; init; }
    public (byte Min, byte Max)? Hits { get; init; }
    /// <summary>Extra critical-hit stages.</summary>
    public byte Crit { get; init; }
    /// <summary><see cref="MoveFlag"/> bits.</summary>
    public uint Flags { get; init; }
    /// <summary>A <see cref="Sim.Charge"/>, for <see cref="MoveEffect.TwoTurn"/>.</summary>
    public byte? Charge { get; init; }
    /// <summary>A <see cref="WeatherCode"/>, for <see cref="MoveEffect.Weather"/>.</summary>
    public byte? Weather { get; init; }
    /// <summary>A <see cref="Sim.Screen"/>, for <see cref="MoveEffect.Screen"/>.</summary>
    public byte? Screen { get; init; }
    /// <summary>A <see cref="Sim.Hazard"/>, for <see cref="MoveEffect.Hazard"/>.</summary>
    public byte? Hazard { get; init; }
    public short Arg { get; init; }
}

public sealed class AbilitySpec(AbilityEffect effect)
{
    public AbilityEffect Effect { get; } = effect;
    /// <summary>A type's name.</summary>
    public string? Type { get; init; }
    /// <summary>A <see cref="WeatherCode"/>.</summary>
    public byte? Weather { get; init; }
    /// <summary>A <see cref="Stage"/> index.</summary>
    public int? Stat { get; init; }
    /// <summary>A <see cref="StatusCode"/>.</summary>
    public byte? Status { get; init; }
}

public sealed class ItemSpec(ItemEffect effect)
{
    public ItemEffect Effect { get; } = effect;
    /// <summary>A type's name.</summary>
    public string? Type { get; init; }
    /// <summary>A <see cref="WeatherCode"/>.</summary>
    public byte? Weather { get; init; }
    /// <summary>A <see cref="Stage"/> index.</summary>
    public int? Stat { get; init; }
    /// <summary>A <see cref="StatusCode"/>.</summary>
    public byte? Status { get; init; }
    public byte Percent { get; init; }
    /// <summary>Dex numbers of the species the item works for.</summary>
    public IReadOnlyList<ushort> Species { get; init; } = [];
}

/// <param name="Effect">
/// What the flung item does to its target: a <see cref="StatusCode"/>, or <see cref="ItemRec.FlingFlinch"/>.
/// </param>
public sealed record FlingSpec(byte Power, byte Effect = StatusCode.None);

/// <summary>
/// What each move, ability and item does beyond the raw numbers of the game data. Names are looked up
/// case-insensitively. <see cref="Default"/> is the table the simulator uses (<see cref="EffectTable"/>).
/// </summary>
public sealed class Effects
{
    private readonly Dictionary<string, MoveSpec> _moves;
    private readonly Dictionary<string, AbilitySpec> _abilities;
    private readonly Dictionary<string, ItemSpec> _items;
    private readonly Dictionary<string, FlingSpec> _fling;

    public static Effects Default { get; } = new(
        EffectTable.Moves, EffectTable.Abilities, EffectTable.Items, EffectTable.Fling,
        EffectTable.Groups.Select(g => (g.Flag, (IReadOnlyList<string>)g.Moves)));

    /// <exception cref="InvalidDataException">If a name is given twice, ignoring case.</exception>
    public Effects(
        IEnumerable<KeyValuePair<string, MoveSpec>>? moves = null,
        IEnumerable<KeyValuePair<string, AbilitySpec>>? abilities = null,
        IEnumerable<KeyValuePair<string, ItemSpec>>? items = null,
        IEnumerable<KeyValuePair<string, FlingSpec>>? fling = null,
        IEnumerable<(uint Flag, IReadOnlyList<string> Moves)>? groups = null)
    {
        _moves = ByName("moves", moves);
        _abilities = ByName("abilities", abilities);
        _items = ByName("items", items);
        _fling = ByName("fling", fling);
        Groups = groups?.ToList() ?? [];
    }

    private static Dictionary<string, T> ByName<T>(string section, IEnumerable<KeyValuePair<string, T>>? entries)
    {
        var byName = new Dictionary<string, T>();
        foreach ((string name, T spec) in entries ?? [])
            if (!byName.TryAdd(Names.NormalizeGeneric(name), spec))
                throw new InvalidDataException($"{section}: {name} is listed twice");
        return byName;
    }

    /// <summary>Keys in <see cref="Names.NormalizeGeneric"/> form.</summary>
    public IReadOnlyDictionary<string, MoveSpec> Moves => _moves;
    public IReadOnlyDictionary<string, AbilitySpec> Abilities => _abilities;
    public IReadOnlyDictionary<string, ItemSpec> Items => _items;
    public IReadOnlyDictionary<string, FlingSpec> Fling => _fling;

    /// <summary>Move groups: each sets its <see cref="MoveFlag"/> bit on every move listed.</summary>
    public IReadOnlyList<(uint Flag, IReadOnlyList<string> Moves)> Groups { get; }

    public MoveSpec? ForMove(string name) => _moves.GetValueOrDefault(Names.NormalizeGeneric(name));
    public AbilitySpec? ForAbility(string name) => _abilities.GetValueOrDefault(Names.NormalizeGeneric(name));
    public ItemSpec? ForItem(string name) => _items.GetValueOrDefault(Names.NormalizeGeneric(name));
    public FlingSpec? ForFling(string name) => _fling.GetValueOrDefault(Names.NormalizeGeneric(name));
}
