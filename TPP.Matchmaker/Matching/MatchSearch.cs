using System;
using System.Buffers;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using TPP.Matchmaker.Data;
using TPP.Matchmaker.Sets;
using TPP.Matchmaker.Sim;

namespace TPP.Matchmaker.Matching;

/// <summary>How hard to search for a balanced match, and how its battles are played.</summary>
public sealed record MatchConfig
{
    /// <summary>Pokémon per side, when there is no request.</summary>
    public int Size { get; init; } = 3;
    /// <summary>Accept when |p − 0.5| &lt; tolerance.</summary>
    public double Tolerance { get; init; } = 0.03;
    /// <summary>Accept only when the battles average at most this many turns (null: no limit).</summary>
    public double? MaxAvgTurns { get; init; }
    /// <summary>Battles for the final estimate of a candidate pairing.</summary>
    public int Sims { get; init; } = 2000;
    /// <summary>Battles for the cheap screening / candidate comparison.</summary>
    public int ScreenSims { get; init; } = 400;
    public int MaxRounds { get; init; } = 64;
    public int MaxSwaps { get; init; } = 12;
    /// <summary>Replacement candidates drawn per swap step.</summary>
    public int Candidates { get; init; } = 6;
    /// <summary>The most battles the search may simulate, whatever the other settings ask for.</summary>
    public int MaxBattles { get; init; } = 2_000_000;
    /// <summary>Only draft sets flagged <c>biddable</c>, when there is no request.</summary>
    public bool BiddableOnly { get; init; }
    public ulong Seed { get; init; } = 1;
    public SimConfig Sim { get; init; } = new();
    /// <summary>
    /// Format and input rules of the simulated battles (doubles: the first two Pokémon of each team lead).
    /// </summary>
    public Rules Rules { get; init; }
    /// <summary>
    /// Also balance by reordering teams (who leads, and with switching off who comes in next), tried
    /// before replacing any Pokémon.
    /// </summary>
    public bool Reorder { get; init; } = true;
    /// <summary>
    /// tpp's Random Order gimmick: the order is random rather than chosen. The drafted order is already a
    /// uniformly random order, so the match is evaluated in exactly the order that will be played, and
    /// never reordered.
    /// </summary>
    public bool RandomOrder { get; init; }
    /// <summary>
    /// tpp's Traitor: the Pokémon at one random position swap teams. The two sides' slots at that position
    /// are swapped before drafting, so the teams are drafted, checked against the uniqueness rules and
    /// balanced as they will be played.
    /// </summary>
    public bool Traitor { get; init; }
}

/// <summary>A drafted team member.</summary>
/// <param name="Set">Index into <see cref="SetPool.Sets"/>.</param>
/// <param name="Slot">
/// The draft slot it fills; its pool and lock travel with it when the team is reordered.
/// </param>
/// <param name="Changed">The set after a species change, when the draft's changes made one.</param>
/// <param name="Start">Starting HP and status set by the changes.</param>
/// <param name="Picks">The changes' picks, to spread later ones.</param>
/// <param name="Applied">What the changes did, for the output.</param>
/// <param name="Traitor">Drafted from the other side's slot (tpp's Traitor).</param>
public sealed record TeamSlot(
    int Set,
    InstantiatedSet Inst,
    Slot Slot,
    PopulatedSet? Changed,
    Start Start,
    Picks Picks,
    Applied Applied,
    bool Traitor)
{
    /// <summary>The set as it will be played (after any species change).</summary>
    public PopulatedSet Played(SetPool pool) => Changed ?? pool.Sets[Set];
}

public struct SearchStats
{
    public int Rounds;
    /// <summary>Pokémon replaced.</summary>
    public int Swaps;
    /// <summary>Team-order changes applied.</summary>
    public int Reorders;
    public int Battles;
    public bool Converged;
}

/// <summary>
/// How long the final estimate's battles ran, in turns: the average, the count 9 in 10 battles stayed
/// within, and the share that ran to the simulator's turn cap without a winner.
/// </summary>
public readonly record struct Turns(double Avg, int P90, double Capped)
{
    public static Turns Of(BattleStats s) =>
        new(s.AvgTurns, s.P90Turns, s.Battles == 0 ? 0.0 : (double)s.Capped / s.Battles);
}

public sealed record MatchResult(
    IReadOnlyList<TeamSlot> Blue,
    IReadOnlyList<TeamSlot> Red,
    double PBlue,
    double Se,
    int Sims,
    Turns Turns,
    SearchStats Stats);

/// <summary>
/// Matchmaking: weighted drafting from a <see cref="Draft"/> plus a simulated-win-rate hill climb that
/// converges on |P(blue wins) − 0.5| &lt; tolerance.
/// </summary>
public sealed class MatchSearch(SetPool pool, GameTables tables, SimTables sim)
{
    public SetPool Pool { get; } = pool;
    public GameTables Tables { get; } = tables;
    public SimTables Sim { get; } = sim;

    /// <summary>
    /// Position swaps worth trying when reordering a team of <paramref name="n"/> with
    /// <paramref name="leads"/> Pokémon leading (1 in singles, 2 in doubles). Swapping two leads only swaps
    /// field slots, so it is skipped. Swapping two benched Pokémon only matters when replacements follow
    /// starting order (<paramref name="benchOrder"/>), i.e. unless the side picks its own replacements.
    /// </summary>
    public static List<(int I, int J)> ReorderSwaps(int n, int leads, bool benchOrder)
    {
        var swaps = new List<(int, int)>();
        for (int i = 0; i < n; i++)
        {
            for (int j = i + 1; j < n; j++)
            {
                bool bothLead = j < leads;
                bool bothBench = i >= leads;
                if (bothLead || (bothBench && !benchOrder)) continue;
                swaps.Add((i, j));
            }
        }
        return swaps;
    }

    /// <summary>
    /// Instantiates a set for <paramref name="side"/> and applies the draft's changes, spreading their
    /// picks against <paramref name="others"/> (the rest of the match).
    /// </summary>
    private TeamSlot? Instantiate(Draft d, int set, Slot slot, int side, List<(int Side, Picks Picks)> others,
        ref Rng rng)
    {
        if (Instantiation.Instantiate(Pool.Sets[set], Tables, ref rng) is not { } inst) return null;
        var member = new TeamSlot(set, inst, slot, null, default, default, new Applied(), false);
        if (d.Changes is not { } changes) return member;
        Changed changed = changes.Apply(Pool.Sets[set], inst, side, others, Tables, ref rng);
        return member with
        {
            Inst = changed.Inst,
            Changed = changed.Set,
            Start = changed.Start,
            Picks = changed.Picks,
            Applied = changed.Applied,
        };
    }

    private static List<(int Side, Picks Picks)> PicksExcept(IReadOnlyList<TeamSlot> blue, IReadOnlyList<TeamSlot> red,
        (int Side, int Member)? except)
    {
        var picks = new List<(int, Picks)>();
        for (int side = 0; side < 2; side++)
        {
            IReadOnlyList<TeamSlot> team = side == 0 ? blue : red;
            for (int i = 0; i < team.Count; i++)
                if (except != (side, i))
                    picks.Add((side, team[i].Picks));
        }
        return picks;
    }

    /// <summary>
    /// What the uniqueness rules see as taken, leaving out <paramref name="except"/> (side, member) when
    /// it is about to be replaced.
    /// </summary>
    private Taken TakenBy(TeamSlot[] blue, TeamSlot[] red, (int Side, int Member)? except)
    {
        var taken = new Taken();
        for (int side = 0; side < 2; side++)
        {
            TeamSlot[] team = side == 0 ? blue : red;
            for (int i = 0; i < team.Length; i++)
                if (except != (side, i))
                    taken.Add(Pool, side, team[i].Set);
        }
        return taken;
    }

    /// <summary>
    /// Drafts both teams: fixed sets are placed first so drawn slots respect them, then each slot is
    /// drawn and instantiated in team order, blue first. Returns null, or the problem if earlier draws left
    /// a slot without a set; drafting again may go better.
    /// </summary>
    private string? TryDraftTeams(Draft d, ref Rng rng, out TeamSlot[] blue, out TeamSlot[] red)
    {
        blue = red = [];
        var taken = new Taken();
        for (int side = 0; side < 2; side++)
            foreach (Slot s in d.Sides[side])
                if (s.FixedSet is { } set)
                    taken.Add(Pool, side, set);
        List<TeamSlot>[] teams = [[], []];
        for (int side = 0; side < 2; side++)
        {
            for (int i = 0; i < d.Sides[side].Length; i++)
            {
                Slot s = d.Sides[side][i];
                int set;
                if (s.FixedSet is { } fixedSet)
                {
                    set = fixedSet;
                }
                else
                {
                    int p = s.Pool!.Value;
                    if (d.Draw(Pool, p, side, taken, ref rng) is not { } drawn)
                        return $"{Draft.SideName(side)} slot {i + 1}: pool \"{d.Pools[p].Name}\" has no set left " +
                               "that the uniqueness rules allow";
                    set = drawn;
                    taken.Add(Pool, side, set);
                }
                List<(int, Picks)> others = PicksExcept(teams[0], teams[1], null);
                if (Instantiate(d, set, s, side, others, ref rng) is not { } member)
                    return $"could not instantiate {Pool.Sets[set].Key}";
                teams[side].Add(member);
            }
        }
        (blue, red) = (teams[0].ToArray(), teams[1].ToArray());
        return null;
    }

    /// <summary>The team as the simulator plays it, with the starting HP and status its changes set.</summary>
    public Side BuildSide(IReadOnlyList<TeamSlot> team)
    {
        Span<Mon> mons = new Mon[team.Count];
        for (int k = 0; k < team.Count; k++)
        {
            TeamSlot s = team[k];
            Mon m = Mon.Build(s.Played(Pool), s.Inst, (ushort)k, Tables, Sim);
            if (s.Start.Hp is { } hp) m.Hp = Math.Clamp(hp, (ushort)1, Math.Max(m.MaxHp, (ushort)1));
            if (s.Start.Status != 0)
            {
                m.Status = s.Start.Status;
                m.StatusCtr = s.Start.Sleep;
            }
            mons[k] = m;
        }
        return Side.Build(mons);
    }

    /// <summary>Battles held in memory at once.</summary>
    private const int BatchSize = 8192;

    /// <summary>Estimates P(blue wins) with <paramref name="n"/> battles played under <paramref name="rules"/>.</summary>
    public BattleStats Estimate(IReadOnlyList<TeamSlot> blue, IReadOnlyList<TeamSlot> red, int n, ulong seed,
        SimConfig cfg, in Rules rules, CancellationToken cancel = default)
    {
        Side b = BuildSide(blue);
        Side r = BuildSide(red);
        var tally = new BattleTally();
        Battle[] batch = ArrayPool<Battle>.Shared.Rent(Math.Min(n, BatchSize));
        try
        {
            while (tally.Battles < n)
            {
                int size = Math.Min(n - tally.Battles, BatchSize);
                for (int i = 0; i < size; i++)
                    batch[i] = Battle.New(in b, in r, seed, (ulong)(tally.Battles + i)).WithRules(in rules);
                BattleRunner.RunBatch(batch, size, Sim, cfg, cancel);
                tally.Add(batch.AsSpan(0, size));
            }
            return tally.Stats();
        }
        finally
        {
            ArrayPool<Battle>.Shared.Return(batch);
        }
    }

    /// <summary>Drafts in a row that may come to a dead end before the search gives up on drafting.</summary>
    private const int MaxDeadEnds = 200;

    /// <summary>
    /// Finds a balanced match for <paramref name="d"/>: drafts teams, estimates the blue win rate by
    /// simulation, and improves a promising draft by reordering teams and replacing Pokémon of the weaker
    /// side, until the estimate is within the tolerance or the budget runs out. The same configuration
    /// and draft always give the same match.
    /// </summary>
    /// <exception cref="MatchException">If the draft can't be played or drafted.</exception>
    /// <exception cref="OperationCanceledException">If <paramref name="cancel"/> is cancelled first.</exception>
    public MatchResult Search(MatchConfig cfg, Draft d, CancellationToken cancel = default)
    {
        Rules rules = cfg.Rules;
        if (rules.Doubles && d.Sides.Any(s => s.Length < 2))
            throw new MatchException("doubles needs at least 2 Pokémon a side (PBR crashes otherwise)");
        var rng = new Rng(cfg.Seed);
        // Traitor: a copy of the draft whose slots are swapped per round.
        Draft? traitorDraft = cfg.Traitor ? d.Copy() : null;
        List<int> positions = [];
        if (traitorDraft != null)
        {
            positions = traitorDraft.TraitorPositions(Pool);
            if (positions.Count == 0)
                throw new MatchException(
                    "traitor: swapping any position would break the uniqueness rules with a fixed set");
        }
        int? swapped = null;
        // So that the first estimate is always within the budget, and there is a result.
        cfg = cfg with { ScreenSims = Math.Min(cfg.ScreenSims, cfg.MaxBattles) };
        var stats = new SearchStats();
        MatchResult? best = null;
        ulong seedCounter = unchecked(cfg.Seed * 0x9E37_79B9UL) ^ 0xA5A5UL;

        ulong NextSeed()
        {
            seedCounter = unchecked(seedCounter + 0x1000_0001UL);
            return seedCounter;
        }

        bool TooLong(double avgTurns) => cfg.MaxAvgTurns is { } max && avgTurns > max;

        void Consider(TeamSlot[] blue, TeamSlot[] red, BattleStats s)
        {
            // A match within the turn limit beats any match over it.
            bool over = TooLong(s.AvgTurns);
            bool better = best == null || (over != TooLong(best.Turns.Avg)
                ? !over
                : Math.Abs(s.PBlue - 0.5) < Math.Abs(best.PBlue - 0.5));
            if (better)
                best = new MatchResult(blue.ToArray(), red.ToArray(), s.PBlue, s.Se, s.Battles, Turns.Of(s), stats);
        }

        string? problem = null;
        int deadEnds = 0;
        while (stats.Rounds < cfg.MaxRounds)
        {
            // A new draft needs its screening and its estimate.
            if (best != null && !Fits(in stats, cfg, (long)cfg.ScreenSims + cfg.Sims)) break;
            int? traitorAt = null;
            if (traitorDraft != null)
            {
                if (swapped is { } previous) traitorDraft.SwapSlots(previous);
                int i = positions[rng.Below(positions.Count)];
                traitorDraft.SwapSlots(i);
                swapped = i;
                traitorAt = i;
            }
            Draft draft = traitorDraft ?? d;
            if (TryDraftTeams(draft, ref rng, out TeamSlot[] blue, out TeamSlot[] red) is { } deadEnd)
            {
                problem ??= deadEnd;
                deadEnds += 1;
                if (deadEnds >= MaxDeadEnds) break;
                continue;
            }
            deadEnds = 0;
            stats.Rounds += 1;
            if (traitorAt is { } at)
            {
                blue[at] = blue[at] with { Traitor = true };
                red[at] = red[at] with { Traitor = true };
            }

            // Cheap screen.
            BattleStats screen = Estimate(blue, red, cfg.ScreenSims, NextSeed(), cfg.Sim, in rules, cancel);
            stats.Battles += screen.Battles;
            if (Math.Abs(screen.PBlue - 0.5) > cfg.Tolerance + 3.0 * screen.Se)
            {
                Consider(blue, red, screen);
                continue;
            }

            for (int step = 0; step <= cfg.MaxSwaps; step++)
            {
                if (!Fits(in stats, cfg, cfg.Sims))
                {
                    if (best == null) Consider(blue, red, screen);
                    break;
                }
                BattleStats s = Estimate(blue, red, cfg.Sims, NextSeed(), cfg.Sim, in rules, cancel);
                stats.Battles += s.Battles;
                double dev = Math.Abs(s.PBlue - 0.5);
                bool tooLong = TooLong(s.AvgTurns);
                if (dev < cfg.Tolerance && !tooLong)
                {
                    stats.Converged = true;
                    Consider(blue, red, s);
                    return best!;
                }
                Consider(blue, red, s);
                // Too slow: balancing these teams won't shorten their battles, so draft afresh.
                if (tooLong) break;
                // First try reordering either team: it keeps the drafted sets.
                if (cfg.Reorder && !cfg.RandomOrder
                    && BestReorder(blue, red, cfg, draft, NextSeed, ref stats, cancel) is { } reorder && reorder.Dev < dev)
                {
                    stats.Reorders += 1;
                    blue = reorder.Blue;
                    red = reorder.Red;
                    continue;
                }
                // Try replacing each member of the weaker side with fresh candidates.
                bool weakerIsBlue = s.PBlue < 0.5;
                int weakSide = weakerIsBlue ? 0 : 1;
                TeamSlot[] weak = weakerIsBlue ? blue : red;
                (double Dev, int Member, TeamSlot Slot)? bestSwap = null;
                for (int member = 0; member < weak.Length; member++)
                {
                    Slot slot = weak[member].Slot;
                    if (!slot.Replaceable || slot.Pool is not { } p) continue;
                    Taken taken = TakenBy(blue, red, (weakSide, member));
                    List<(int, Picks)> others = PicksExcept(blue, red, (weakSide, member));
                    int misses = 0;
                    for (int k = 0; k < cfg.Candidates && misses < MaxDeadEnds; k++)
                    {
                        if (!Fits(in stats, cfg, cfg.ScreenSims)) break;
                        if (draft.Draw(Pool, p, weakSide, taken, ref rng) is not { } idx
                            || Instantiate(draft, idx, slot, weakSide, others, ref rng) is not { } drawn)
                        {
                            misses += 1;
                            continue;
                        }
                        TeamSlot candidate = drawn with { Traitor = weak[member].Traitor };
                        TeamSlot[] newBlue = blue.ToArray(), newRed = red.ToArray();
                        (weakerIsBlue ? newBlue : newRed)[member] = candidate;
                        BattleStats cs = Estimate(newBlue, newRed, cfg.ScreenSims, NextSeed(), cfg.Sim, in rules, cancel);
                        stats.Battles += cs.Battles;
                        double candidateDev = Math.Abs(cs.PBlue - 0.5);
                        if (bestSwap == null || candidateDev < bestSwap.Value.Dev)
                            bestSwap = (candidateDev, member, candidate);
                    }
                }
                if (bestSwap is not { } swap || !(swap.Dev < dev)) break;
                stats.Swaps += 1;
                // The teams may be the arrays of an earlier result: replace, don't modify.
                if (weakerIsBlue) blue = blue.ToArray();
                else red = red.ToArray();
                (weakerIsBlue ? blue : red)[swap.Member] = swap.Slot;
            }
        }
        return best == null
            ? throw new MatchException(problem ?? "matchmaking produced no result")
            : best with { Stats = stats };
    }

    /// <summary>Whether <paramref name="battles"/> more are within the budget.</summary>
    private static bool Fits(in SearchStats stats, MatchConfig cfg, long battles) =>
        stats.Battles + battles <= cfg.MaxBattles;

    /// <summary>
    /// The single position swap, on either team, that brings the screened estimate closest to 50%.
    /// </summary>
    private (double Dev, TeamSlot[] Blue, TeamSlot[] Red)? BestReorder(TeamSlot[] blue, TeamSlot[] red,
        MatchConfig cfg, Draft d, Func<ulong> nextSeed, ref SearchStats stats, CancellationToken cancel)
    {
        Rules rules = cfg.Rules;
        int leads = rules.Doubles ? 2 : 1;
        (double Dev, TeamSlot[] Blue, TeamSlot[] Red)? best = null;
        for (int side = 0; side < 2; side++)
        {
            if (d.KeepOrder[side]) continue;
            TeamSlot[] team = side == 0 ? blue : red;
            // Sides without inputs, and switching off / special, replace fainted Pokémon in starting order.
            bool benchOrder = rules.Switching != Switching.On || (rules.RandomSides & (1 << side)) != 0;
            foreach ((int i, int j) in ReorderSwaps(team.Length, leads, benchOrder))
            {
                if (!Fits(in stats, cfg, cfg.ScreenSims)) return best;
                TeamSlot[] newBlue = blue.ToArray(), newRed = red.ToArray();
                TeamSlot[] changed = side == 0 ? newBlue : newRed;
                (changed[i], changed[j]) = (changed[j], changed[i]);
                BattleStats cs = Estimate(newBlue, newRed, cfg.ScreenSims, nextSeed(), cfg.Sim, in rules, cancel);
                stats.Battles += cs.Battles;
                double dev = Math.Abs(cs.PBlue - 0.5);
                if (best == null || dev < best.Value.Dev) best = (dev, newBlue, newRed);
            }
        }
        return best;
    }
}
