using System;
using System.Collections.Generic;
using System.Linq;
using TPP.Matchmaker.Data;

namespace TPP.Matchmaker.Sets;

/// <summary>A move of an instantiated set.</summary>
/// <param name="Move">Index into <see cref="GameTables.Moves"/>.</param>
/// <param name="Type">Effective type name (Hidden Power, Natural Gift and Judgment may differ from the table).</param>
/// <param name="Power">Effective base power.</param>
public sealed record MoveInstance(int Move, string Type, int Power, byte Pp, byte PpUps, string DisplayName);

/// <summary>One concrete Pokémon picked from a set's candidates.</summary>
/// <param name="Ball">Index into <see cref="GameTables.Balls"/>.</param>
public sealed record InstantiatedSet(
    int Ability,
    int Item,
    int Ball,
    string? Gender,
    IReadOnlyList<MoveInstance> Moves);

/// <summary>
/// Picks one candidate per slot of a populated set, honouring its combinations and separations, then
/// resolves dynamic moves: pokecat's <c>instantiate_pokeset</c> and <c>fix_moves</c>.
/// </summary>
public static class Instantiation
{
    private const int MaxAttempts = 0x2329;

    private static readonly string[] HiddenPowerTypes =
    [
        "Fighting", "Flying", "Poison", "Ground", "Rock", "Bug", "Ghost", "Steel", "Fire", "Water",
        "Grass", "Electric", "Psychic", "Ice", "Dragon", "Dark",
    ];

    /// <summary>Whether a pick of moves, item and ability satisfies the set's combinations and separations.</summary>
    public static bool CheckRestrictions(PopulatedSet set, IReadOnlyList<string?> things)
    {
        foreach (IReadOnlyList<string?> combination in set.Combinations)
        {
            var pool = new List<string?>(things);
            int missing = 0;
            foreach (string? com in combination)
                if (!pool.Remove(com))
                    missing++;
            if (0 < missing && missing < combination.Count) return false;
        }
        foreach (IReadOnlyList<string?> separation in set.Separations)
        {
            var pool = new List<string?>(things);
            int present = 0;
            foreach (string? sep in separation)
                if (pool.Remove(sep) && ++present > 1)
                    return false;
        }
        return true;
    }

    /// <summary>Hidden Power's type and power for a set of IVs.</summary>
    public static (string Type, int Power) HiddenPower(byte[] ivs)
    {
        // The games' order: hp, atk, def, spe, spA, spD.
        ReadOnlySpan<int> order = [0, 1, 2, 5, 3, 4];
        int t = 0, p = 0;
        for (int k = 0; k < order.Length; k++)
        {
            t += (ivs[order[k]] % 2) << k;
            p += ((ivs[order[k]] >> 1) % 2) << k;
        }
        return (HiddenPowerTypes[t * 15 / 63], p * 40 / 63 + 30);
    }

    /// <summary>
    /// Resolves a move for a set: Hidden Power's type and power from the IVs, Return and Frustration from
    /// happiness, Natural Gift and Judgment from the held item.
    /// </summary>
    public static MoveInstance FixMove(PopulatedSet set, GameTables tables, int move, byte pp, byte ppUps, int item)
    {
        MoveData data = tables.Moves[move];
        string type = data.Type;
        int power = data.Power;
        string displayName = data.Name;
        switch (data.Name)
        {
            case "Hidden Power":
                (type, power) = HiddenPower(set.Ivs);
                displayName = $"HP {type} [{power}]";
                break;
            case "Return":
                power = unchecked((ushort)Math.Max((long)(set.Happiness / 2.5), 1));
                displayName = $"{data.Name} [{power}]";
                break;
            case "Frustration":
                power = unchecked((ushort)Math.Max((long)((255 - set.Happiness) / 2.5), 1));
                displayName = $"{data.Name} [{power}]";
                break;
            case "Natural Gift":
                (type, power) = tables.ItemName(item) is { } berry
                                && tables.NaturalGift.TryGetValue(berry, out (string Type, int? Power) gift)
                    ? (gift.Type, gift.Power ?? 0)
                    : ("Normal", 0);
                displayName = $"NG {type} [{power}]";
                break;
            case "Judgment":
                type = Forms.MultitypeType(tables.ItemName(item));
                displayName = $"{data.Name} {type}";
                break;
        }
        return new MoveInstance(move, type, power, pp, ppUps, displayName);
    }

    /// <summary>
    /// Randomly instantiates a populated set. Returns null if no pick satisfied the set's restrictions
    /// within the attempt budget.
    /// </summary>
    public static InstantiatedSet? Instantiate(PopulatedSet set, GameTables tables, ref Rng rng)
    {
        var picks = new MoveSlot[set.Moves.Count];
        var things = new string?[set.Moves.Count + 2];
        for (int attempt = 0; attempt < MaxAttempts; attempt++)
        {
            int item = set.Item[rng.Below(set.Item.Count)];
            int ball = set.Ball[rng.Below(set.Ball.Count)];
            int ability = set.Ability[rng.Below(set.Ability.Count)];
            string? gender = set.Gender[rng.Below(set.Gender.Count)];
            for (int i = 0; i < picks.Length; i++)
            {
                picks[i] = set.Moves[i][rng.Below(set.Moves[i].Count)];
                things[i] = tables.Moves[picks[i].Move].Name;
            }
            things[^2] = tables.ItemName(item);
            things[^1] = tables.AbilityName(ability);
            if (!CheckRestrictions(set, things)) continue;
            return new InstantiatedSet(ability, item, ball, gender,
                picks.Select(m => FixMove(set, tables, m.Move, m.Pp, m.PpUps, item)).ToList());
        }
        return null;
    }
}
