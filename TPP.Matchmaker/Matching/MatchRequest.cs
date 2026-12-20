using System;
using System.Collections.Generic;
using System.Globalization;
using TPP.Matchmaker.Data;
using TPP.Matchmaker.Sets;
using TPP.Matchmaker.Sim;

namespace TPP.Matchmaker.Matching;

/// <summary>A match request that can't be fulfilled, or a search that found nothing. The message says why.</summary>
public sealed class MatchException(string message) : Exception(message);

/// <summary>How strictly a species may repeat.</summary>
public enum UniqueSpecies
{
    /// <summary>Any species may appear any number of times.</summary>
    None,
    /// <summary>No species twice on one team (tpp's default, <c>allow_duplicate_team_species: no</c>).</summary>
    Team,
    /// <summary>No species twice in the whole match.</summary>
    Match,
}

public enum BattleFormat
{
    Singles,
    /// <summary>The first two Pokémon of each team lead.</summary>
    Doubles,
}

/// <summary>tpp's switching setting.</summary>
public enum SwitchingRule
{
    /// <summary>Switch freely; each side picks every replacement.</summary>
    On,
    /// <summary>
    /// No switching by choice; every replacement (faint, U-turn, Baton Pass) is the first living Pokémon
    /// in starting order.
    /// </summary>
    Off,
    /// <summary>As off, except the side picks who comes in after U-turn / Baton Pass.</summary>
    Special,
}

/// <summary>Weather at the start of the battle.</summary>
public enum StartWeather
{
    None,
    Sun,
    Rain,
    Sand,
    Hail,
    /// <summary>PBR's deep fog: moves are 60% as accurate.</summary>
    Fog,
}

public enum SideName
{
    Blue,
    Red,
}

/// <summary>
/// A match request: what the match may be drafted from (candidate pools, team slots, fixed sets,
/// uniqueness rules), how its battles are played, and how hard to search for a balanced pairing. Sets
/// are named by key (<c>&lt;species id&gt;:&lt;setname&gt;</c>, or anything <see cref="SetPool.Find"/> accepts).
/// </summary>
public sealed record MatchRequest
{
    /// <summary>Named candidate pools that slots draw from.</summary>
    public required IReadOnlyDictionary<string, PoolRequest> Pools { get; init; }
    public required IReadOnlyList<SlotRequest> Blue { get; init; }
    public required IReadOnlyList<SlotRequest> Red { get; init; }
    /// <summary>No set (species + set name) twice in the match (tpp's default, <c>allow_duplicate_pokesets: no</c>).</summary>
    public bool UniqueSets { get; init; } = true;
    public UniqueSpecies UniqueSpecies { get; init; } = UniqueSpecies.Team;
    /// <summary>
    /// Chance that a slot drawing from a pool with <see cref="PoolRequest.RarifyShinies"/> draws from its
    /// shiny sets (tpp's <c>shiny_chance</c>); otherwise, and when no shiny set is allowed, it draws from
    /// the others.
    /// </summary>
    public double ShinyChance { get; init; }
    /// <summary>
    /// Keep blue's order as drafted (for example a team a bid named in order): the search never
    /// reorders it.
    /// </summary>
    public bool KeepOrderBlue { get; init; }
    public bool KeepOrderRed { get; init; }
    /// <summary>How the battles are played.</summary>
    public RulesRequest Rules { get; init; } = new();
    /// <summary>How hard to search.</summary>
    public SearchRequest Search { get; init; } = new();
    /// <summary>
    /// Changes applied to every Pokémon after it is drafted (tpp's gimmicks): species, ability, moves,
    /// item, PP, status, HP.
    /// </summary>
    public ChangesRequest Changes { get; init; } = new();

    /// <summary>Reads a request written as JSON.</summary>
    public static MatchRequest Parse(string text) => MatchRequestReader.Parse(text);

    /// <summary>The battle rules.</summary>
    public Rules ToRules(GameTables tables)
    {
        RulesRequest r = Rules;
        byte randomSides = 0;
        foreach (SideName s in r.NoInputs) randomSides |= s == SideName.Blue ? (byte)1 : (byte)2;
        byte switching;
        if (randomSides == 0)
        {
            switching = r.Switching switch
            {
                null or SwitchingRule.On => Switching.On,
                SwitchingRule.Off => Switching.Off,
                _ => Switching.Special,
            };
        }
        else if (r.Switching is null or SwitchingRule.Off)
        {
            switching = Switching.Off;
        }
        else
        {
            throw new MatchException("rules: switching must be off when a side has no inputs (got " +
                                     $"{(r.Switching == SwitchingRule.On ? "on" : "special")})");
        }
        if (r.AllyHit is < 0 or > 100)
            throw new MatchException($"rules: ally_hit is a percentage, 0 to 100 (got {r.AllyHit})");
        if (r.TurnLimit < 0 || r.TurnLimit > BattleConst.TurnCap)
            throw new MatchException($"rules: turn_limit is at most {BattleConst.TurnCap} (got {r.TurnLimit})");
        int chart;
        try
        {
            chart = tables.TypeChartIndex(r.TypeChart);
        }
        catch (ArgumentException e)
        {
            throw new MatchException($"rules: type_chart: {e.Message}");
        }
        return new Rules
        {
            Doubles = r.Format == BattleFormat.Doubles,
            Switching = switching,
            RandomSides = randomSides,
            AllyHit = (byte)r.AllyHit,
            Weather = (byte)r.Weather,
            Chart = (byte)chart,
            TurnLimit = (byte)r.TurnLimit,
            Defeatist = r.Defeatist,
        };
    }

    /// <summary>The search settings and rules, starting from the defaults.</summary>
    public MatchConfig ToConfig(GameTables tables)
    {
        SearchRequest s = Search;
        var d = new MatchConfig();
        MatchConfig c = d with
        {
            Seed = s.Seed ?? d.Seed,
            Tolerance = s.Tolerance ?? d.Tolerance,
            MaxAvgTurns = s.MaxAvgTurns,
            Sims = s.Sims ?? d.Sims,
            ScreenSims = s.ScreenSims ?? d.ScreenSims,
            MaxBattles = s.MaxBattles ?? d.MaxBattles,
            MaxRounds = s.MaxRounds ?? d.MaxRounds,
            MaxSwaps = s.MaxSwaps ?? d.MaxSwaps,
            Candidates = s.Candidates ?? d.Candidates,
            Reorder = s.Reorder ?? d.Reorder,
            Rules = ToRules(tables),
            RandomOrder = Rules.RandomOrder,
            Traitor = Rules.Traitor,
        };
        if (s.DoublesKeep is { } keep)
        {
            if (keep is < 1 or > 4) throw new MatchException($"search: doubles_keep must be 1 to 4 (got {keep})");
            c = c with { Sim = c.Sim with { Policy = c.Sim.Policy with { DoublesKeep = keep } } };
        }
        if (c.MaxAvgTurns is { } maxTurns && !(maxTurns >= 1.0))
            throw new MatchException("search: max_avg_turns must be at least 1 (got " +
                                     $"{maxTurns.ToString(CultureInfo.InvariantCulture)})");
        if (!(c.Tolerance > 0.0 && c.Tolerance < 0.5))
            throw new MatchException("search: tolerance must be between 0 and 0.5 (got " +
                                     $"{c.Tolerance.ToString(CultureInfo.InvariantCulture)})");
        foreach ((string name, int value) in new[]
                 {
                     ("sims", c.Sims), ("screen_sims", c.ScreenSims), ("max_battles", c.MaxBattles),
                     ("max_rounds", c.MaxRounds), ("candidates", c.Candidates),
                 })
            if (value < 1)
                throw new MatchException($"search: {name} must be at least 1");
        if (c.MaxSwaps < 0) throw new MatchException("search: max_swaps must be 0 or more");
        return c;
    }

    /// <summary>The draft and the search configuration together.</summary>
    public (Draft Draft, MatchConfig Config) Resolve(SetPool pool, GameTables tables) =>
        (Draft.Resolve(this, pool, tables), ToConfig(tables));
}

/// <summary>
/// A candidate pool. Candidates are the listed <see cref="Sets"/>, or every loaded set with a rarity
/// above 0 when that is null; either way they are then narrowed by the tag filters,
/// <see cref="BiddableOnly"/>, <see cref="IncludeHidden"/> and <see cref="ExcludeSpecies"/>, and
/// reweighted by <see cref="Weights"/>.
/// </summary>
public sealed record PoolRequest
{
    public IReadOnlyList<CandidateRequest>? Sets { get; init; }
    /// <summary>Keep sets that have every one of these tags.</summary>
    public IReadOnlyList<string> TagsAll { get; init; } = [];
    /// <summary>Keep sets that have at least one of these tags.</summary>
    public IReadOnlyList<string> TagsAny { get; init; } = [];
    /// <summary>Drop sets that have any of these tags.</summary>
    public IReadOnlyList<string> TagsNone { get; init; } = [];
    public bool BiddableOnly { get; init; }
    /// <summary>
    /// Draw <c>hidden</c> sets too. tpp does: hidden only keeps a set off the public set list (shiny sets
    /// are hidden by default).
    /// </summary>
    public bool IncludeHidden { get; init; } = true;
    /// <summary>Shiny sets are drawn only with the request's shiny chance (tpp's <c>rarify_shinies</c>).</summary>
    public bool RarifyShinies { get; init; }
    /// <summary>
    /// Per-set weight multipliers, by set key: 0.2 makes a set a fifth as likely as its listed weight or
    /// rarity, 0 drops it. For the caller's recent-use weighting, without listing the whole pool.
    /// </summary>
    public IReadOnlyDictionary<string, double> Weights { get; init; } = new Dictionary<string, double>();
    /// <summary>Drop every set of these species, given by dex number or name.</summary>
    public IReadOnlyList<string> ExcludeSpecies { get; init; } = [];
}

/// <summary>A listed candidate: a set key, with a weight or (when null) the set's own rarity.</summary>
public sealed record CandidateRequest(string Set, double? Weight = null);

/// <summary>A team slot: drawn from a pool, or a fixed set. Exactly one of the two is given.</summary>
public sealed record SlotRequest
{
    /// <summary>Draw this slot from the named pool.</summary>
    public string? Pool { get; init; }
    /// <summary>Always this set.</summary>
    public string? Set { get; init; }
    /// <summary>
    /// Never replace what this slot drew while balancing a draft (a fixed set is never replaced anyway).
    /// A new search round still redraws it.
    /// </summary>
    public bool Locked { get; init; }
    /// <summary>Repeat this slot this many times.</summary>
    public int? Count { get; init; }
}

/// <summary>How the battles are played.</summary>
public sealed record RulesRequest
{
    public BattleFormat Format { get; init; }
    /// <summary>Default: on, or off when a side has no inputs (the only setting allowed then).</summary>
    public SwitchingRule? Switching { get; init; }
    /// <summary>
    /// Sides that play without inputs: random usable moves, no switching by choice. Both is tpp's
    /// Defiance, red alone its Man vs Machine.
    /// </summary>
    public IReadOnlyList<SideName> NoInputs { get; init; } = [];
    /// <summary>
    /// Doubles without inputs: chance in percent that a single-target move is aimed at the ally (tpp's
    /// <c>ally_hit</c>).
    /// </summary>
    public int AllyHit { get; init; }
    /// <summary>
    /// tpp's Random Order: the drafted order is the (random) order that will be played, so teams are
    /// never reordered.
    /// </summary>
    public bool RandomOrder { get; init; }
    /// <summary>tpp's Traitor: the Pokémon at one random position swap teams.</summary>
    public bool Traitor { get; init; }
    /// <summary>Weather at the start, lasting until something replaces it (tpp's Hail and Fog).</summary>
    public StartWeather Weather { get; init; }
    /// <summary>
    /// Type chart: the name of an <c>effectiveness-&lt;name&gt;.bin</c> in the data folder (<c>normal</c>,
    /// <c>inverse</c> for tpp's Inverse, ...).
    /// </summary>
    public string TypeChart { get; init; } = "normal";
    /// <summary>
    /// End each battle after this many turns and judge it as PBR's battle timer does: more Pokémon left
    /// wins, then the higher average HP share left. 0: no limit.
    /// </summary>
    public int TurnLimit { get; init; }
    /// <summary>tpp's Defeatist: the loser gets the payout, so each side with inputs plays to lose.</summary>
    public bool Defeatist { get; init; }
}

/// <summary>How hard to search. Null fields keep their defaults (see <see cref="MatchConfig"/>).</summary>
public sealed record SearchRequest
{
    /// <summary>Seed for drafting and battles; the same request and seed give the same match.</summary>
    public ulong? Seed { get; init; }
    /// <summary>Accept when |P(blue wins) − 0.5| is below this.</summary>
    public double? Tolerance { get; init; }
    /// <summary>Accept only a match whose battles average at most this many turns (null: no limit).</summary>
    public double? MaxAvgTurns { get; init; }
    /// <summary>Battles for the final estimate of a pairing.</summary>
    public int? Sims { get; init; }
    /// <summary>Battles for screening and comparing candidates.</summary>
    public int? ScreenSims { get; init; }
    /// <summary>The most battles the search may simulate.</summary>
    public int? MaxBattles { get; init; }
    /// <summary>Fresh drafts tried at most.</summary>
    public int? MaxRounds { get; init; }
    /// <summary>Improvement steps per draft at most.</summary>
    public int? MaxSwaps { get; init; }
    /// <summary>Replacement candidates drawn per member and step.</summary>
    public int? Candidates { get; init; }
    /// <summary>Also balance by reordering teams.</summary>
    public bool? Reorder { get; init; }
    /// <summary>Doubles: candidate actions kept per Pokémon (1-4); lower is faster, higher plays better.</summary>
    public int? DoublesKeep { get; init; }
}
