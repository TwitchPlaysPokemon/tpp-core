using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using TPP.Matchmaker.Data;
using TPP.Matchmaker.Sets;
using TPP.Matchmaker.Sim;

namespace TPP.Matchmaker.Matching;

/// <summary>Weighted candidates with cumulative weights for drawing.</summary>
public sealed class Weighted
{
    /// <summary>Rejection draws tried before falling back to an exact filtered draw.</summary>
    private const int RejectionTries = 64;

    private readonly List<int> _sets = [];
    private readonly List<double> _weights = [];
    private readonly List<double> _cumulative = [];
    private double _total;

    /// <summary>Indexes into <see cref="SetPool.Sets"/>.</summary>
    public IReadOnlyList<int> Sets => _sets;
    public IReadOnlyList<double> Weights => _weights;
    public bool IsEmpty => _sets.Count == 0;

    internal void Add(int set, double weight)
    {
        _total += weight;
        _sets.Add(set);
        _weights.Add(weight);
        _cumulative.Add(_total);
    }

    /// <summary>Weighted draw among the sets <paramref name="ok"/> accepts; null if there is none.</summary>
    public int? Draw(ref Rng rng, Func<int, bool> ok)
    {
        if (_sets.Count == 0) return null;
        for (int attempt = 0; attempt < RejectionTries; attempt++)
        {
            double r = rng.NextDouble() * _total;
            // The first candidate whose cumulative weight is above r.
            int lo = 0, hi = _cumulative.Count;
            while (lo < hi)
            {
                int mid = lo + (hi - lo) / 2;
                if (_cumulative[mid] <= r) lo = mid + 1;
                else hi = mid;
            }
            int k = Math.Min(lo, _sets.Count - 1);
            if (ok(_sets[k])) return _sets[k];
        }
        // Most candidates are excluded: draw exactly among the rest.
        var allowed = new List<int>();
        double total = 0.0;
        for (int k = 0; k < _sets.Count; k++)
        {
            if (!ok(_sets[k])) continue;
            allowed.Add(k);
            total += _weights[k];
        }
        if (allowed.Count == 0 || total <= 0.0) return null;
        double left = rng.NextDouble() * total;
        foreach (int k in allowed)
        {
            left -= _weights[k];
            if (left < 0.0) return _sets[k];
        }
        return _sets[allowed[^1]];
    }
}

/// <summary>A resolved candidate pool.</summary>
/// <param name="Normal">Non-shiny sets, and shiny ones unless <paramref name="RarifyShinies"/>.</param>
/// <param name="Shiny">Shiny sets when <paramref name="RarifyShinies"/>, drawn with the shiny chance.</param>
public sealed record CandidatePool(string Name, Weighted Normal, Weighted Shiny, bool RarifyShinies);

/// <summary>Where a team member came from: drawn from a pool, or a fixed set.</summary>
public readonly record struct Slot
{
    private readonly int _pool;
    private readonly int _fixed;

    private Slot(int pool, bool locked, int fixedSet)
    {
        _pool = pool;
        Locked = locked;
        _fixed = fixedSet;
    }

    /// <summary>Drawn from pool <paramref name="pool"/>; replaceable unless <paramref name="locked"/>.</summary>
    public static Slot FromPool(int pool, bool locked) => new(pool, locked, -1);

    /// <summary>A fixed set.</summary>
    public static Slot Fixed(int set) => new(-1, false, set);

    public bool Locked { get; }
    /// <summary>The index of the pool it draws from; null for a fixed set.</summary>
    public int? Pool => _fixed < 0 ? _pool : null;
    /// <summary>The fixed set's index; null when drawn from a pool.</summary>
    public int? FixedSet => _fixed < 0 ? null : _fixed;
    public bool Replaceable => _fixed < 0 && !Locked;
}

/// <summary>The sets and species already on the teams, for the uniqueness rules.</summary>
public sealed class Taken
{
    /// <summary>Every set on either team.</summary>
    public List<int> Sets { get; } = [];
    /// <summary>Species on each side.</summary>
    public List<int>[] Species { get; } = [[], []];

    public void Add(SetPool pool, int side, int set)
    {
        Sets.Add(set);
        Species[side].Add(pool.Sets[set].Species.Id);
    }
}

/// <summary>
/// A resolved draft: candidate pools, the team slots that draw from them, sets fixed in advance, and
/// the uniqueness rules. It is built from a <see cref="MatchRequest"/> against the loaded sets, and the
/// match search draws teams and replacements from it.
/// </summary>
public sealed class Draft
{
    public required IReadOnlyList<CandidatePool> Pools { get; init; }
    /// <summary>Blue's and red's slots, in team order.</summary>
    public required Slot[][] Sides { get; init; }
    public required bool UniqueSets { get; init; }
    public required UniqueSpecies UniqueSpecies { get; init; }
    public required double ShinyChance { get; init; }
    /// <summary>Per side: keep the drafted order (never reorder).</summary>
    public required bool[] KeepOrder { get; init; }
    /// <summary>Changes applied to every Pokémon after it is drafted.</summary>
    public required Changes? Changes { get; init; }

    public static string SideName(int side) => side == 0 ? "blue" : "red";

    /// <summary>A copy whose slots can be swapped without changing this draft.</summary>
    public Draft Copy() => new()
    {
        Pools = Pools,
        Sides = [Sides[0].ToArray(), Sides[1].ToArray()],
        UniqueSets = UniqueSets,
        UniqueSpecies = UniqueSpecies,
        ShinyChance = ShinyChance,
        KeepOrder = KeepOrder,
        Changes = Changes,
    };

    /// <summary>
    /// The draft used without a request: <paramref name="size"/> Pokémon a side from every set that
    /// isn't hidden, weighted by rarity, no species twice in the match.
    /// </summary>
    public static Draft WholePool(SetPool pool, int size, bool biddableOnly)
    {
        var request = new PoolRequest { BiddableOnly = biddableOnly, IncludeHidden = false };
        Slot[] slots = Enumerable.Repeat(Slot.FromPool(0, false), size).ToArray();
        var d = new Draft
        {
            Pools = [ResolvePool("all", request, pool)],
            Sides = [slots, slots.ToArray()],
            UniqueSets = true,
            UniqueSpecies = UniqueSpecies.Match,
            ShinyChance = 0.0,
            KeepOrder = [false, false],
            Changes = null,
        };
        d.Validate(pool);
        return d;
    }

    /// <exception cref="MatchException">If the request can't be drafted from <paramref name="pool"/>.</exception>
    public static Draft Resolve(MatchRequest req, SetPool pool, GameTables tables)
    {
        var pools = new List<CandidatePool>();
        var index = new Dictionary<string, int>();
        foreach (string name in req.Pools.Keys.Order(CodePointComparer.Instance))
        {
            index[name] = pools.Count;
            pools.Add(ResolvePool(name, req.Pools[name], pool));
        }

        Slot[] Side(string name, IReadOnlyList<SlotRequest> slots)
        {
            var result = new List<Slot>();
            for (int i = 0; i < slots.Count; i++)
            {
                SlotRequest s = slots[i];
                Slot slot;
                if (s is { Pool: { } p, Set: null })
                {
                    if (!index.TryGetValue(p, out int poolIndex))
                        throw new MatchException($"{name} slot {i + 1}: no pool named \"{p}\"");
                    slot = Slot.FromPool(poolIndex, s.Locked);
                }
                else if (s is { Pool: null, Set: { } key })
                {
                    try
                    {
                        slot = Slot.Fixed(pool.Find(key));
                    }
                    catch (ArgumentException e)
                    {
                        throw new MatchException($"{name} slot {i + 1}: {e.Message}");
                    }
                }
                else
                {
                    throw new MatchException($"{name} slot {i + 1}: give exactly one of `pool` or `set`");
                }
                int n = s.Count ?? 1;
                if (n <= 0) throw new MatchException($"{name} slot {i + 1}: count must be at least 1");
                // More than a team can hold is rejected below; don't build a huge list first.
                n = Math.Min(n, 2 * BattleConst.MaxTeam);
                for (int k = 0; k < n; k++) result.Add(slot);
            }
            return result.ToArray();
        }

        var d = new Draft
        {
            Pools = pools,
            Sides = [Side("blue", req.Blue), Side("red", req.Red)],
            UniqueSets = req.UniqueSets,
            UniqueSpecies = req.UniqueSpecies,
            ShinyChance = Math.Clamp(req.ShinyChance, 0.0, 1.0),
            KeepOrder = [req.KeepOrderBlue, req.KeepOrderRed],
            Changes = Changes.Resolve(req.Changes, tables),
        };
        d.Validate(pool);
        return d;
    }

    /// <summary>Team sizes, fixed sets against the uniqueness rules, and empty pools.</summary>
    private void Validate(SetPool pool)
    {
        for (int side = 0; side < 2; side++)
        {
            string name = SideName(side);
            Slot[] slots = Sides[side];
            if (slots.Length is 0 or > BattleConst.MaxTeam)
                throw new MatchException(
                    $"{name} has {slots.Length} Pokémon; a team needs 1 to {BattleConst.MaxTeam}");
            for (int i = 0; i < slots.Length; i++)
            {
                if (slots[i].Pool is not { } p) continue;
                CandidatePool candidates = Pools[p];
                if (candidates.Normal.IsEmpty && candidates.Shiny.IsEmpty)
                    throw new MatchException($"{name} slot {i + 1}: pool \"{candidates.Name}\" has no candidates");
            }
        }
        if (CheckFixed(pool) is { } problem) throw new MatchException(problem);
    }

    /// <summary>Fixed sets must not break the uniqueness rules among themselves; the problem, or null.</summary>
    private string? CheckFixed(SetPool pool)
    {
        var taken = new Taken();
        for (int side = 0; side < 2; side++)
        {
            for (int i = 0; i < Sides[side].Length; i++)
            {
                if (Sides[side][i].FixedSet is not { } set) continue;
                if (!Allowed(pool, taken, side, set))
                    return $"{SideName(side)} slot {i + 1}: {pool.Sets[set].Key} breaks the uniqueness rules " +
                           "with another fixed set";
                taken.Add(pool, side, set);
            }
        }
        return null;
    }

    /// <summary>Swaps the two sides' slots at position <paramref name="i"/> (tpp's Traitor).</summary>
    public void SwapSlots(int i) => (Sides[0][i], Sides[1][i]) = (Sides[1][i], Sides[0][i]);

    /// <summary>
    /// Positions where the sides can swap slots for tpp's Traitor without the fixed sets breaking the
    /// uniqueness rules.
    /// </summary>
    public List<int> TraitorPositions(SetPool pool)
    {
        var positions = new List<int>();
        int n = Math.Min(Sides[0].Length, Sides[1].Length);
        for (int i = 0; i < n; i++)
        {
            SwapSlots(i);
            if (CheckFixed(pool) == null) positions.Add(i);
            SwapSlots(i);
        }
        return positions;
    }

    /// <summary>Whether <paramref name="set"/> may join <paramref name="side"/> given what is already taken.</summary>
    public bool Allowed(SetPool pool, Taken taken, int side, int set)
    {
        if (UniqueSets && taken.Sets.Contains(set)) return false;
        int species = pool.Sets[set].Species.Id;
        return UniqueSpecies switch
        {
            UniqueSpecies.None => true,
            UniqueSpecies.Team => !taken.Species[side].Contains(species),
            _ => !taken.Species[0].Contains(species) && !taken.Species[1].Contains(species),
        };
    }

    /// <summary>
    /// Draws a set from pool <paramref name="p"/> for <paramref name="side"/> that the uniqueness rules
    /// allow; null if there is none.
    /// </summary>
    public int? Draw(SetPool pool, int p, int side, Taken taken, ref Rng rng)
    {
        CandidatePool candidates = Pools[p];
        bool Ok(int set) => Allowed(pool, taken, side, set);
        if (candidates.RarifyShinies && rng.NextDouble() < ShinyChance && candidates.Shiny.Draw(ref rng, Ok) is { } shiny)
            return shiny;
        return candidates.Normal.Draw(ref rng, Ok);
    }

    private static CandidatePool ResolvePool(string name, PoolRequest req, SetPool pool)
    {
        int Find(string key, string what)
        {
            try
            {
                return pool.Find(key);
            }
            catch (ArgumentException e)
            {
                throw new MatchException($"pool \"{name}\": {what}{e.Message}");
            }
        }

        var listed = new List<(int Set, double Weight)>();
        if (req.Sets is { } sets)
        {
            foreach (CandidateRequest c in sets)
            {
                int idx = Find(c.Set, "");
                double w = c.Weight ?? pool.Sets[idx].Rarity;
                if (!(double.IsFinite(w) && w >= 0.0))
                    throw new MatchException($"pool \"{name}\": {c.Set}: weight must be a number of 0 or more");
                listed.Add((idx, w));
            }
        }
        else
        {
            for (int idx = 0; idx < pool.Sets.Count; idx++)
                if (pool.Sets[idx].Rarity > 0.0)
                    listed.Add((idx, pool.Sets[idx].Rarity));
        }
        var scale = new Dictionary<int, double>();
        foreach (string key in req.Weights.Keys.Order(CodePointComparer.Instance))
        {
            double w = req.Weights[key];
            int idx = Find(key, "weights: ");
            if (!(double.IsFinite(w) && w >= 0.0))
                throw new MatchException($"pool \"{name}\": weights: {key}: weight must be a number of 0 or more");
            if (!scale.TryAdd(idx, w))
                throw new MatchException($"pool \"{name}\": weights: {key} names a set that is already listed");
        }
        var excluded = new HashSet<int>();
        foreach (string species in req.ExcludeSpecies)
        {
            // A number is a dex number; a name must match a loaded species, so a typo is an error.
            string trimmed = species.Trim();
            if (ushort.TryParse(trimmed, NumberStyles.None, CultureInfo.InvariantCulture, out ushort id))
                excluded.Add(id);
            else if (pool.Sets.FirstOrDefault(s => s.Species.Name.Equals(trimmed, StringComparison.OrdinalIgnoreCase))
                     is { } match)
                excluded.Add(match.Species.Id);
            else
                throw new MatchException($"pool \"{name}\": exclude_species: no loaded set has species \"{species}\"");
        }
        var result = new CandidatePool(name, new Weighted(), new Weighted(), req.RarifyShinies);
        foreach ((int idx, double listedWeight) in listed)
        {
            PopulatedSet s = pool.Sets[idx];
            double w = listedWeight * scale.GetValueOrDefault(idx, 1.0);
            if (w <= 0.0
                || excluded.Contains(s.Species.Id)
                || (req.BiddableOnly && !s.Biddable)
                || (!req.IncludeHidden && s.Hidden)
                || !req.TagsAll.All(s.Tags.Contains)
                || (req.TagsAny.Count > 0 && !req.TagsAny.Any(s.Tags.Contains))
                || req.TagsNone.Any(s.Tags.Contains))
                continue;
            if (req.RarifyShinies && s.Shiny) result.Shiny.Add(idx, w);
            else result.Normal.Add(idx, w);
        }
        return result;
    }
}
