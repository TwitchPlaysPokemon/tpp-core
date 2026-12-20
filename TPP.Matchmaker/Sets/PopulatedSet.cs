using System;
using System.Collections.Generic;
using TPP.Matchmaker.Data;

namespace TPP.Matchmaker.Sets;

/// <summary>A move a slot may hold.</summary>
/// <param name="Move">Index into <see cref="GameTables.Moves"/>.</param>
public readonly record struct MoveSlot(int Move, byte Pp, byte PpUps);

/// <summary>
/// A set as tpp's compile step populated it, with every id resolved against the game tables. It still holds candidate lists
/// (abilities, items, balls, genders, moves per slot): <see cref="Instantiation"/> picks from them.
/// Treat the collections as read-only; derive variants with <c>with</c>.
/// </summary>
public sealed record PopulatedSet
{
    /// <summary>Name of the file the set came from.</summary>
    public required string File { get; init; }
    public required int DocIndex { get; init; }
    /// <summary>The species as this set has it: form adjustments already applied.</summary>
    public required Species Species { get; init; }
    public required string SetName { get; init; }
    public required string DisplayName { get; init; }
    public required string IngameName { get; init; }
    public required Nature Nature { get; init; }
    public required byte[] Ivs { get; init; }
    public required ushort[] Evs { get; init; }
    public required ushort[] Stats { get; init; }
    public required byte Level { get; init; }
    public required long Happiness { get; init; }
    public required long Form { get; init; }
    public required bool Shiny { get; init; }
    public required bool Biddable { get; init; }
    public required bool Hidden { get; init; }
    public required double Rarity { get; init; }
    public required ushort CurrHp { get; init; }
    /// <summary>Candidate ability ids (0 = none).</summary>
    public required IReadOnlyList<int> Ability { get; init; }
    /// <summary>Candidate item ids (0 = none).</summary>
    public required IReadOnlyList<int> Item { get; init; }
    /// <summary>Candidate indices into <see cref="GameTables.Balls"/>.</summary>
    public required IReadOnlyList<int> Ball { get; init; }
    /// <summary>Candidate genders: "m", "f" or null.</summary>
    public required IReadOnlyList<string?> Gender { get; init; }
    /// <summary>One candidate list per move slot (1–4 slots).</summary>
    public required IReadOnlyList<IReadOnlyList<MoveSlot>> Moves { get; init; }
    public required IReadOnlyList<IReadOnlyList<string?>> Combinations { get; init; }
    public required IReadOnlyList<IReadOnlyList<string?>> Separations { get; init; }
    public required IReadOnlyList<string> Tags { get; init; }
    public required IReadOnlyList<string> Warnings { get; init; }

    /// <summary>
    /// The set's identity, <c>&lt;species id&gt;:&lt;setname&gt;</c> (e.g. <c>248:Standard</c>): the same pair
    /// tpp uses as the <c>_id</c> of its <c>pokesets</c> documents, so history and bids agree on
    /// which set is which. Unique within a <see cref="SetPool"/>.
    /// </summary>
    public string Key => $"{Species.Id}:{SetName}";

    /// <summary>This set with stats (and full current HP) recalculated from base stats, nature, IVs, EVs and level.</summary>
    public PopulatedSet WithRecalculatedStats()
    {
        ushort[] stats = StatCalc.CalculateAll(Species.BaseStats, Evs, Ivs, Nature, Level);
        return this with { Stats = stats, CurrHp = stats[0] };
    }

    /// <summary>
    /// This set as another species: base stats, types and colour are the new species', the display name
    /// becomes its name, and stats are recalculated. <paramref name="form"/> picks one of the species'
    /// forms, which also goes into the display name; null is the first form under the plain species name.
    /// </summary>
    public PopulatedSet AsSpecies(Species species, int? form, GameTables tables)
    {
        int f = form ?? 0;
        string displayName = species.Name;
        if (Forms.FormName(species.Id, f) is { } formName)
        {
            if (form != null) displayName = $"{species.Name} {formName}";
            IReadOnlyDictionary<string, BaseStats>? formStats = species.Name switch
            {
                "Deoxys" => tables.DeoxysBaseStats,
                "Wormadam" => tables.WormadamBaseStats,
                _ => null,
            };
            if (formStats != null && formStats.TryGetValue(formName, out BaseStats stats))
                species = species with { BaseStats = stats };
        }
        if (species.Name == "Wormadam")
            species = species with { Types = ["Bug", new[] { "Grass", "Ground", "Steel" }[Math.Min(f, 2)]] };
        if (form != null)
        {
            if (species.Name is "Burmy" or "Wormadam")
                species = species with { Color = new[] { "Green", "Brown", "Pink" }[Math.Min(f, 2)] };
            if (species.Name is "Shellos" or "Gastrodon")
                species = species with { Color = new[] { "Pink", "Blue" }[Math.Min(f, 1)] };
        }
        return (this with { Species = species, Form = f, DisplayName = displayName }).WithRecalculatedStats();
    }
}
