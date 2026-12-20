using System;
using System.Collections.Generic;
using System.Linq;
using TPP.Matchmaker.Data;
using TPP.Matchmaker.Sets;
using TPP.Matchmaker.Sim;

namespace TPP.Matchmaker.Matching;

// Changes applied to every Pokémon in a match after it is drafted, as tpp's gimmicks make them: a new
// species, ability, item or moves, fixed PP, a starting status or starting HP. They apply to fixed sets
// too, and to every replacement drawn while balancing, so the match is balanced as it will be played.
//
// Values picked from a list are spread out: a value is picked again only once every value has been
// used (across the match, or per team).

/// <summary>The changes of a match request.</summary>
public sealed record ChangesRequest
{
    public SpeciesChangeRequest? Species { get; init; }
    public PickRequest? Ability { get; init; }
    public MovesChangeRequest? Moves { get; init; }
    public ItemChangeRequest? Item { get; init; }
    /// <summary>Every move's PP (after the other move changes).</summary>
    public int? Pp { get; init; }
    public StatusChangeRequest? Status { get; init; }
    public HpChangeRequest? Hp { get; init; }
}

/// <summary>
/// Where picks are spread: no value repeats in the match (or on a team) before every value has been
/// used there.
/// </summary>
public enum Spread
{
    Match,
    Team,
}

public sealed record PickRequest
{
    public required IReadOnlyList<string> Pick { get; init; }
    public Spread Spread { get; init; }
}

/// <summary>
/// One species a Pokémon may become, by name or number. Without a form it is the species' first form;
/// the form is given by name (<c>random</c>: a random form for each Pokémon) or by number.
/// </summary>
public sealed record SpeciesPick(string Species, string? FormName = null, int? FormNumber = null)
{
    public static implicit operator SpeciesPick(string species) => new(species);
}

public sealed record SpeciesChangeRequest
{
    /// <summary>
    /// The species each Pokémon may become, keeping its nature, IVs, EVs and level unless randomised.
    /// </summary>
    public required IReadOnlyList<SpeciesPick> Pick { get; init; }
    public Spread Spread { get; init; }
    /// <summary>New random IVs (0-31 each).</summary>
    public bool RandomIvs { get; init; }
    /// <summary>New random EVs (0-255 each).</summary>
    public bool RandomEvs { get; init; }
    /// <summary>New random happiness (0-255).</summary>
    public bool RandomHappiness { get; init; }
    /// <summary>Chance that the Pokémon becomes shiny.</summary>
    public double ShinyChance { get; init; }
    /// <summary>
    /// Abilities a Pokémon loses when its species changes (it then has none), e.g. Wonder Guard.
    /// </summary>
    public IReadOnlyList<string> DropAbilities { get; init; } = [];
}

public sealed record MovesChangeRequest
{
    public required IReadOnlyList<string> Pick { get; init; }
    public Spread Spread { get; init; }
    /// <summary>
    /// Replace all moves with four picked moves (distinct when the list is long enough). Otherwise one
    /// picked move replaces a random move, or fills a free slot, unless the Pokémon already knows it.
    /// </summary>
    public bool ReplaceAll { get; init; }
    /// <summary>PP of the new moves (default: the move's normal PP).</summary>
    public int? Pp { get; init; }
}

public sealed record ItemChangeRequest
{
    public required IReadOnlyList<string> Pick { get; init; }
    public Spread Spread { get; init; }
    /// <summary>Only these species get the item (default: all).</summary>
    public IReadOnlyList<string> OnlySpecies { get; init; } = [];
    /// <summary>Sets with any of these tags keep their item, e.g. <c>keep-item</c>.</summary>
    public IReadOnlyList<string> ExceptTags { get; init; } = [];
}

public enum StatusName
{
    Slp,
    Psn,
    Brn,
    Par,
    Tox,
    Frz,
}

public sealed record StatusChangeRequest
{
    /// <summary>Starting statuses. Sleep lasts a random 2-5 turn counter, as the game sets it.</summary>
    public required IReadOnlyList<StatusName> Pick { get; init; }
    public Spread Spread { get; init; }
}

/// <summary>Starting HP: a fraction of the maximum (rounded up), or a value. Exactly one is given.</summary>
public sealed record HpChangeRequest
{
    public double? Fraction { get; init; }
    public int? Value { get; init; }
}

/// <summary>Which pick each change made for a Pokémon, to spread later picks.</summary>
public readonly record struct Picks(int? Species, int? Ability, int? Moves, int? Item, int? Status);

/// <summary>A Pokémon's starting state beyond its set.</summary>
/// <param name="Hp">Starting HP, when changed.</param>
/// <param name="Status">Starting status (<see cref="StatusCode"/>).</param>
/// <param name="Sleep">For sleep, its turn counter.</param>
public readonly record struct Start(ushort? Hp, byte Status, byte Sleep);

/// <summary>What the changes did to one Pokémon, for the match output.</summary>
public sealed record Applied
{
    public string? Species { get; init; }
    /// <summary>The form's name, when the species change asked for a form.</summary>
    public string? Form { get; init; }
    public bool? Shiny { get; init; }
    public string? Ability { get; init; }
    public IReadOnlyList<string> Moves { get; init; } = [];
    public string? Item { get; init; }
    public int? Pp { get; init; }
    public StatusName? Status { get; init; }
    public int? Hp { get; init; }

    public bool IsEmpty => Species == null && Shiny == null && Ability == null && Moves.Count == 0 && Item == null
                           && Pp == null && Status == null && Hp == null;
}

/// <summary>A drafted Pokémon after the changes.</summary>
/// <param name="Set">The set after a species change (stats, types, IVs, EVs...).</param>
public sealed record Changed(PopulatedSet? Set, InstantiatedSet Inst, Start Start, Picks Picks, Applied Applied);

/// <summary>The changes of a request, resolved against the game tables.</summary>
public sealed class Changes
{
    private sealed record Pick<T>(T[] Values, string[] Names, Spread Spread);

    /// <summary>The form a species pick asks for: none, <see cref="Fixed"/>, or one of <see cref="Random"/>.</summary>
    private readonly record struct FormChoice(int? Fixed, int Random);

    private sealed record SpeciesOptions(
        FormChoice[] Forms,
        bool RandomIvs,
        bool RandomEvs,
        bool RandomHappiness,
        double ShinyChance,
        int[] DropAbilities);

    private Pick<Species>? _species;
    private SpeciesOptions? _speciesOptions;
    private Pick<int>? _ability;
    private Pick<int>? _moves;
    private bool _replaceAllMoves;
    private byte? _movesPp;
    private Pick<int>? _item;
    private string[] _itemOnlySpecies = [];
    private string[] _itemExceptTags = [];
    private byte? _pp;
    private Pick<StatusName>? _status;
    private double? _hpFraction;
    private ushort? _hpValue;

    private Changes() { }

    private static Pick<T> MakePick<T>(string what, IReadOnlyList<string> names, Spread spread,
        Func<string, (bool Found, T Value)> lookup)
    {
        if (names.Count is 0 or > 65535)
            throw new MatchException($"changes: {what}: pick needs 1 to 65535 values");
        var values = new T[names.Count];
        for (int i = 0; i < names.Count; i++)
        {
            (bool found, T value) = lookup(names[i]);
            if (!found) throw new MatchException($"changes: {what}: unknown {what} \"{names[i]}\"");
            values[i] = value;
        }
        return new Pick<T>(values, names.ToArray(), spread);
    }

    private static (bool, int) Id(int? id) => (id != null, id ?? 0);

    private static Species? SpeciesLookup(GameTables tables, string s) =>
        ushort.TryParse(s.Trim(), out ushort id) ? tables.SpeciesById(id) : tables.SpeciesByName(s);

    /// <summary>Null when the request changes nothing.</summary>
    public static Changes? Resolve(ChangesRequest req, GameTables tables)
    {
        var c = new Changes();
        if (req.Species is { } sp)
        {
            if (!(sp.ShinyChance >= 0.0 && sp.ShinyChance <= 1.0))
                throw new MatchException("changes: species: shiny_chance must be 0 to 1");
            var drop = new List<int>();
            foreach (string a in sp.DropAbilities)
                drop.Add(tables.AbilityId(a) ?? throw new MatchException($"changes: species: unknown ability \"{a}\""));
            c._species = MakePick("species", sp.Pick.Select(p => p.Species).ToArray(), sp.Spread, s =>
            {
                Species? found = SpeciesLookup(tables, s);
                return (found != null, found!);
            });
            var forms = new FormChoice[sp.Pick.Count];
            for (int i = 0; i < forms.Length; i++)
            {
                Species species = c._species.Values[i];
                int count = Forms.FormCount(species.Id);
                switch (sp.Pick[i])
                {
                    case { FormNumber: { } n }:
                        if (n < 0 || n >= count)
                            throw new MatchException($"changes: species: {species.Name} has no form {n}");
                        forms[i] = new FormChoice(n, 0);
                        break;
                    case { FormName: { } name } when name.Equals("random", StringComparison.OrdinalIgnoreCase):
                        forms[i] = new FormChoice(null, count);
                        break;
                    case { FormName: { } name }:
                        forms[i] = new FormChoice((int)(Forms.FormNumber(species.Id, name) ?? throw new MatchException(
                            $"changes: species: {species.Name} has no form \"{name}\"")), 0);
                        break;
                }
            }
            c._speciesOptions = new SpeciesOptions(forms, sp.RandomIvs, sp.RandomEvs, sp.RandomHappiness, sp.ShinyChance,
                drop.ToArray());
        }
        if (req.Ability is { } ab)
            c._ability = MakePick("ability", ab.Pick, ab.Spread, s => Id(tables.AbilityId(s)));
        if (req.Moves is { } mv)
        {
            if (mv.Pp == 0) throw new MatchException("changes: moves: pp must be at least 1");
            c._moves = MakePick("move", mv.Pick, mv.Spread, s => Id(tables.MoveIndex(s)));
            c._replaceAllMoves = mv.ReplaceAll;
            c._movesPp = (byte?)mv.Pp;
        }
        if (req.Item is { } it)
        {
            var only = new List<string>();
            foreach (string s in it.OnlySpecies)
                only.Add((SpeciesLookup(tables, s) ?? throw new MatchException($"changes: item: unknown species \"{s}\""))
                    .Name);
            c._item = MakePick("item", it.Pick, it.Spread, s => Id(tables.ItemId(s)));
            c._itemOnlySpecies = only.ToArray();
            c._itemExceptTags = it.ExceptTags.ToArray();
        }
        if (req.Pp == 0) throw new MatchException("changes: pp must be at least 1");
        c._pp = (byte?)req.Pp;
        if (req.Status is { } st)
        {
            string[] names = st.Pick.Select(s => s.ToString().ToLowerInvariant()).ToArray();
            StatusName[] values = st.Pick.ToArray();
            c._status = MakePick("status", names, st.Spread, n =>
            {
                int i = Array.IndexOf(names, n);
                return (i >= 0, i >= 0 ? values[i] : default);
            });
        }
        switch (req.Hp)
        {
            case null:
                break;
            case { Fraction: { } f, Value: null }:
                if (!(f > 0.0 && f <= 1.0))
                    throw new MatchException("changes: hp: fraction must be above 0 and at most 1");
                c._hpFraction = f;
                break;
            case { Fraction: null, Value: { } v }:
                if (v == 0) throw new MatchException("changes: hp: value must be at least 1");
                c._hpValue = (ushort)v;
                break;
            default:
                throw new MatchException("changes: hp: give exactly one of `fraction` or `value`");
        }
        bool none = c._species == null && c._ability == null && c._moves == null && c._item == null && c._pp == null
                    && c._status == null && c._hpFraction == null && c._hpValue == null;
        return none ? null : c;
    }

    /// <summary>The first least-used value's index; ties are broken at random.</summary>
    private static int LeastUsed(int[] count, ref Rng rng)
    {
        int min = count.Min();
        var ties = new List<int>();
        for (int i = 0; i < count.Length; i++)
            if (count[i] == min)
                ties.Add(i);
        return ties[ties.Count == 1 ? 0 : rng.Below(ties.Count)];
    }

    private static int LeastUsed(int n, Spread spread, Func<Picks, int?> get, int side,
        IReadOnlyList<(int Side, Picks Picks)> others, ref Rng rng)
    {
        var count = new int[n];
        foreach ((int s, Picks p) in others)
            if ((spread == Spread.Match || s == side) && get(p) is { } i)
                count[i] += 1;
        return LeastUsed(count, ref rng);
    }

    /// <summary>
    /// Applies the changes to a freshly instantiated Pokémon of <paramref name="side"/>.
    /// <paramref name="others"/> holds the picks of the other Pokémon in the match, with their side, so
    /// picks can be spread.
    /// </summary>
    public Changed Apply(PopulatedSet set, InstantiatedSet original, int side,
        IReadOnlyList<(int Side, Picks Picks)> others, GameTables tables, ref Rng rng)
    {
        int ability = original.Ability;
        int item = original.Item;
        string? gender = original.Gender;
        List<MoveInstance> moves = original.Moves.ToList();
        var picks = new Picks();
        var applied = new Applied();
        var appliedMoves = new List<string>();
        var start = new Start();
        PopulatedSet? changed = null;

        // Species: a new species with recalculated stats.
        if (_species is { } sp && _speciesOptions is { } o)
        {
            int k = LeastUsed(sp.Values.Length, sp.Spread, x => x.Species, side, others, ref rng);
            picks = picks with { Species = k };
            FormChoice choice = o.Forms[k];
            int? form = choice.Random > 0 ? rng.Below(choice.Random) : choice.Fixed;
            PopulatedSet s = set.AsSpecies(sp.Values[k], form, tables);
            if (o.RandomIvs)
            {
                var ivs = new byte[s.Ivs.Length];
                for (int i = 0; i < ivs.Length; i++) ivs[i] = (byte)rng.Below(32);
                s = s with { Ivs = ivs };
            }
            if (o.RandomEvs)
            {
                var evs = new ushort[s.Evs.Length];
                for (int i = 0; i < evs.Length; i++) evs[i] = (ushort)rng.Below(256);
                s = s with { Evs = evs };
            }
            if (o.ShinyChance > 0.0 && rng.NextDouble() < o.ShinyChance)
            {
                s = s with { Shiny = true };
                applied = applied with { Shiny = true };
            }
            if (o.RandomHappiness) s = s with { Happiness = rng.Below(256) };
            s = s.WithRecalculatedStats();
            if (o.DropAbilities.Contains(ability)) ability = 0;
            gender = LegalGender(s.Species, gender, ref rng);
            applied = applied with
            {
                Species = s.Species.Name,
                Form = form is { } f ? Forms.FormName(s.Species.Id, f) : null,
            };
            changed = s;
        }

        if (_ability is { } ab)
        {
            int k = LeastUsed(ab.Values.Length, ab.Spread, x => x.Ability, side, others, ref rng);
            picks = picks with { Ability = k };
            ability = ab.Values[k];
            applied = applied with { Ability = ab.Names[k] };
        }

        if (_moves is { } mp)
        {
            MoveInstance NewMove(int mv) => new(mv, tables.Moves[mv].Type, tables.Moves[mv].Power,
                _movesPp ?? (byte)Math.Min(tables.Moves[mv].Pp, 255), 0, tables.Moves[mv].Name);

            if (_replaceAllMoves)
            {
                // Four picks, spread within this Pokémon.
                var count = new int[mp.Values.Length];
                moves.Clear();
                for (int i = 0; i < 4; i++)
                {
                    int k = LeastUsed(count, ref rng);
                    count[k] += 1;
                    moves.Add(NewMove(mp.Values[k]));
                    appliedMoves.Add(mp.Names[k]);
                }
            }
            else
            {
                int k = LeastUsed(mp.Values.Length, mp.Spread, x => x.Moves, side, others, ref rng);
                picks = picks with { Moves = k };
                int mv = mp.Values[k];
                int known = moves.FindIndex(m => m.Move == mv);
                if (known >= 0)
                {
                    if (_movesPp is { } pp) moves[known] = moves[known] with { Pp = pp };
                }
                else if (moves.Count >= 4)
                {
                    moves[rng.Below(moves.Count)] = NewMove(mv);
                }
                else
                {
                    moves.Add(NewMove(mv));
                }
                appliedMoves.Add(mp.Names[k]);
            }
        }

        if (_item is { } ip)
        {
            PopulatedSet s = changed ?? set;
            bool applies = (_itemOnlySpecies.Length == 0 || _itemOnlySpecies.Contains(s.Species.Name))
                           && !s.Tags.Any(t => _itemExceptTags.Contains(t));
            if (applies)
            {
                int k = LeastUsed(ip.Values.Length, ip.Spread, x => x.Item, side, others, ref rng);
                picks = picks with { Item = k };
                item = ip.Values[k];
                applied = applied with { Item = ip.Names[k] };
            }
        }

        if (_pp is { } allPp)
        {
            for (int i = 0; i < moves.Count; i++) moves[i] = moves[i] with { Pp = allPp };
            applied = applied with { Pp = allPp };
        }

        if (_status is { } stp)
        {
            int k = LeastUsed(stp.Values.Length, stp.Spread, x => x.Status, side, others, ref rng);
            picks = picks with { Status = k };
            StatusName st = stp.Values[k];
            start = start with
            {
                Status = st switch
                {
                    StatusName.Slp => StatusCode.Slp,
                    StatusName.Psn => StatusCode.Psn,
                    StatusName.Brn => StatusCode.Brn,
                    StatusName.Par => StatusCode.Par,
                    StatusName.Tox => StatusCode.Tox,
                    _ => StatusCode.Frz,
                },
            };
            if (st == StatusName.Slp) start = start with { Sleep = (byte)(2 + rng.Below(4)) };
            applied = applied with { Status = st };
        }

        // Arceus's type follows its plate; dependent moves follow the new IVs, happiness and item.
        PopulatedSet current = changed ?? set;
        if (current.Species.Name == "Arceus")
        {
            current = current with
            {
                Species = current.Species with { Types = [Forms.MultitypeType(tables.ItemName(item))] },
            };
            changed = current;
        }
        for (int i = 0; i < moves.Count; i++)
            moves[i] = Instantiation.FixMove(current, tables, moves[i].Move, moves[i].Pp, moves[i].PpUps, item);

        if (_hpFraction != null || _hpValue != null)
        {
            double max = current.Stats[0];
            ushort v = _hpFraction is { } fraction ? SaturateU16(Math.Ceiling(max * fraction)) : _hpValue!.Value;
            v = Math.Clamp(v, (ushort)1, Math.Max(current.Stats[0], (ushort)1));
            start = start with { Hp = v };
            applied = applied with { Hp = v };
        }

        return new Changed(changed, new InstantiatedSet(ability, item, original.Ball, gender, moves), start, picks,
            applied with { Moves = appliedMoves });
    }

    private static ushort SaturateU16(double v) => v >= ushort.MaxValue ? ushort.MaxValue : v > 0 ? (ushort)v : (ushort)0;

    /// <summary>
    /// Keeps the gender if the species allows it, otherwise picks one by its gender ratios (none for a
    /// genderless species).
    /// </summary>
    private static string? LegalGender(Species species, string? gender, ref Rng rng)
    {
        if (species.GenderRatios is not { } r) return null;
        double m = r.M ?? 0.0, f = r.F ?? 0.0;
        if (gender == "m" && m > 0.0 || gender == "f" && f > 0.0) return gender;
        if (m + f <= 0.0) return null;
        return rng.NextDouble() * (m + f) < m ? "m" : "f";
    }
}
