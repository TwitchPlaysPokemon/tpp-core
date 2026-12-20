using System;
using System.Collections.Generic;
using System.Linq;
using System.Globalization;
using System.Text.Json;

namespace TPP.Matchmaker.Matching;

/// <summary>
/// Reads a <see cref="MatchRequest"/> from JSON. Fields have snake_case names; a field the request format
/// doesn't have is an error, so a typo isn't silently ignored.
/// </summary>
public static class MatchRequestReader
{
    /// <exception cref="MatchException">If the text isn't JSON or isn't a request.</exception>
    public static MatchRequest Parse(string text)
    {
        Node root;
        try
        {
            using JsonDocument document = JsonDocument.Parse(text);
            root = Node.From(document.RootElement);
        }
        catch (JsonException e)
        {
            throw new MatchException($"JSON error: {e.Message}");
        }
        catch (InvalidOperationException e)
        {
            // A string that isn't text, such as half of a surrogate pair ("\ud800").
            throw new MatchException($"JSON error: {e.Message}");
        }
        var f = new Fields(root, "");
        Node pools = f.Take("pools") ?? throw new MatchException("missing field `pools`");
        var request = new MatchRequest
        {
            Pools = new Fields(pools, "pools").TakeAll().ToDictionary(p => p.Key, p => Pool(p.Value, $"pools.{p.Key}")),
            Blue = List(f.Take("blue") ?? throw new MatchException("missing field `blue`"), "blue", Slot),
            Red = List(f.Take("red") ?? throw new MatchException("missing field `red`"), "red", Slot),
            UniqueSets = f.Take("unique_sets") is { } us ? Bool(us, "unique_sets") : true,
            UniqueSpecies = f.Take("unique_species") is { } usp
                ? Enum<UniqueSpecies>(usp, "unique_species")
                : UniqueSpecies.Team,
            ShinyChance = f.Take("shiny_chance") is { } sc ? Number(sc, "shiny_chance") : 0.0,
            Rules = f.Take("rules") is { } rules ? Rules(rules) : new RulesRequest(),
            Search = f.Take("search") is { } search ? Search(search) : new SearchRequest(),
            Changes = f.Take("changes") is { } changes ? Changes(changes) : new ChangesRequest(),
        };
        if (f.Take("keep_order") is { } keepOrder)
        {
            var k = new Fields(keepOrder, "keep_order");
            request = request with
            {
                KeepOrderBlue = k.Take("blue") is { } b && Bool(b, "keep_order.blue"),
                KeepOrderRed = k.Take("red") is { } r && Bool(r, "keep_order.red"),
            };
            k.Done();
        }
        f.Done();
        return request;
    }

    private static PoolRequest Pool(Node v, string where)
    {
        var f = new Fields(v, where);
        var pool = new PoolRequest
        {
            Sets = Optional(f.Take("sets")) is { } sets ? List(sets, $"{where}.sets", Candidate) : null,
            TagsAll = f.Take("tags_all") is { } all ? List(all, $"{where}.tags_all", Text) : [],
            TagsAny = f.Take("tags_any") is { } any ? List(any, $"{where}.tags_any", Text) : [],
            TagsNone = f.Take("tags_none") is { } none ? List(none, $"{where}.tags_none", Text) : [],
            BiddableOnly = f.Take("biddable_only") is { } b && Bool(b, $"{where}.biddable_only"),
            IncludeHidden = f.Take("include_hidden") is { } h ? Bool(h, $"{where}.include_hidden") : true,
            RarifyShinies = f.Take("rarify_shinies") is { } r && Bool(r, $"{where}.rarify_shinies"),
            Weights = f.Take("weights") is { } w
                ? new Fields(w, $"{where}.weights").TakeAll()
                    .ToDictionary(p => p.Key, p => Number(p.Value, $"{where}.weights.{p.Key}"))
                : new Dictionary<string, double>(),
            ExcludeSpecies = f.Take("exclude_species") is { } e
                ? List(e, $"{where}.exclude_species", SpeciesRef)
                : [],
        };
        f.Done();
        return pool;
    }

    private static string SpeciesRef(Node v, string where) => v.Kind switch
    {
        NodeKind.Int when v.Int is >= 0 and <= ushort.MaxValue => v.KeyLabel(),
        NodeKind.String => v.Text,
        _ => throw new MatchException($"{where}: expected a dex number or a species name, found {v.Describe()}"),
    };

    private static CandidateRequest Candidate(Node v, string where)
    {
        if (v.Kind == NodeKind.String) return new CandidateRequest(v.Text);
        if (v.Kind != NodeKind.Mapping)
            throw new MatchException($"{where}: expected a set key or {{set, weight}}, found {v.Describe()}");
        var f = new Fields(v, where);
        var candidate = new CandidateRequest(
            Text(f.Take("set") ?? throw new MatchException($"{where}: missing field `set`"), $"{where}.set"),
            Optional(f.Take("weight")) is { } w ? Number(w, $"{where}.weight") : null);
        f.Done();
        return candidate;
    }

    private static SlotRequest Slot(Node v, string where)
    {
        var f = new Fields(v, where);
        var slot = new SlotRequest
        {
            Pool = Optional(f.Take("pool")) is { } p ? Text(p, $"{where}.pool") : null,
            Set = Optional(f.Take("set")) is { } s ? Text(s, $"{where}.set") : null,
            Locked = f.Take("locked") is { } l && Bool(l, $"{where}.locked"),
            Count = Optional(f.Take("count")) is { } c ? Integer(c, $"{where}.count", 0, int.MaxValue) : null,
        };
        f.Done();
        return slot;
    }

    private static RulesRequest Rules(Node v)
    {
        var f = new Fields(v, "rules");
        var rules = new RulesRequest
        {
            Format = f.Take("format") is { } fmt ? Enum<BattleFormat>(fmt, "rules.format") : BattleFormat.Singles,
            Switching = Optional(f.Take("switching")) is { } sw ? Enum<SwitchingRule>(sw, "rules.switching") : null,
            NoInputs = f.Take("no_inputs") is { } ni ? List(ni, "rules.no_inputs", Enum<SideName>) : [],
            AllyHit = f.Take("ally_hit") is { } ah ? Integer(ah, "rules.ally_hit", 0, 255) : 0,
            RandomOrder = f.Take("random_order") is { } ro && Bool(ro, "rules.random_order"),
            Traitor = f.Take("traitor") is { } t && Bool(t, "rules.traitor"),
            Weather = f.Take("weather") is { } w ? Enum<StartWeather>(w, "rules.weather") : StartWeather.None,
            TypeChart = f.Take("type_chart") is { } tc ? Text(tc, "rules.type_chart") : "normal",
            TurnLimit = f.Take("turn_limit") is { } tl ? Integer(tl, "rules.turn_limit", 0, 255) : 0,
            Defeatist = f.Take("defeatist") is { } df && Bool(df, "rules.defeatist"),
        };
        f.Done();
        return rules;
    }

    private static SearchRequest Search(Node v)
    {
        var f = new Fields(v, "search");
        int? Count(string name) =>
            Optional(f.Take(name)) is { } x ? Integer(x, $"search.{name}", 0, int.MaxValue) : null;
        var search = new SearchRequest
        {
            Seed = Optional(f.Take("seed")) is { } seed ? Seed(seed) : null,
            Tolerance = Optional(f.Take("tolerance")) is { } tol ? Number(tol, "search.tolerance") : null,
            MaxAvgTurns = Optional(f.Take("max_avg_turns")) is { } mt ? Number(mt, "search.max_avg_turns") : null,
            Sims = Count("sims"),
            ScreenSims = Count("screen_sims"),
            MaxBattles = Count("max_battles"),
            MaxRounds = Count("max_rounds"),
            MaxSwaps = Count("max_swaps"),
            Candidates = Count("candidates"),
            Reorder = Optional(f.Take("reorder")) is { } reorder ? Bool(reorder, "search.reorder") : null,
            DoublesKeep = Count("doubles_keep"),
        };
        f.Done();
        return search;
    }

    private static ulong Seed(Node v) => v.Kind switch
    {
        NodeKind.Int when v.Int >= 0 => (ulong)v.Int,
        NodeKind.BigInt when ulong.TryParse(v.Text, out ulong big) => big,
        _ => throw new MatchException($"search.seed: expected a whole number of 0 or more, found {v.Describe()}"),
    };

    private static ChangesRequest Changes(Node v)
    {
        var f = new Fields(v, "changes");
        var changes = new ChangesRequest
        {
            Species = Optional(f.Take("species")) is { } species ? SpeciesChange(species) : null,
            Ability = Optional(f.Take("ability")) is { } ability ? AbilityChange(ability) : null,
            Moves = Optional(f.Take("moves")) is { } moves ? MovesChange(moves) : null,
            Item = Optional(f.Take("item")) is { } item ? ItemChange(item) : null,
            Pp = Optional(f.Take("pp")) is { } pp ? Integer(pp, "changes.pp", 0, 255) : null,
            Status = Optional(f.Take("status")) is { } status ? StatusChange(status) : null,
            Hp = Optional(f.Take("hp")) is { } hp ? HpChange(hp) : null,
        };
        f.Done();
        return changes;
    }

    private static IReadOnlyList<string> Pick(Fields f, string where) =>
        List(f.Take("pick") ?? throw new MatchException($"{where}: missing field `pick`"), $"{where}.pick", Text);

    private static Spread SpreadOf(Fields f, string where) =>
        f.Take("spread") is { } s ? Enum<Spread>(s, $"{where}.spread") : Spread.Match;

    private static SpeciesChangeRequest SpeciesChange(Node v)
    {
        const string where = "changes.species";
        var f = new Fields(v, where);
        var change = new SpeciesChangeRequest
        {
            Pick = List(f.Take("pick") ?? throw new MatchException($"{where}: missing field `pick`"),
                $"{where}.pick", SpeciesPick),
            Spread = SpreadOf(f, where),
            RandomIvs = f.Take("random_ivs") is { } ivs && Bool(ivs, $"{where}.random_ivs"),
            RandomEvs = f.Take("random_evs") is { } evs && Bool(evs, $"{where}.random_evs"),
            RandomHappiness = f.Take("random_happiness") is { } h && Bool(h, $"{where}.random_happiness"),
            ShinyChance = f.Take("shiny_chance") is { } sc ? Number(sc, $"{where}.shiny_chance") : 0.0,
            DropAbilities = f.Take("drop_abilities") is { } d ? List(d, $"{where}.drop_abilities", Text) : [],
        };
        f.Done();
        return change;
    }

    /// <summary>A species by name or number, or <c>{species, form}</c> with the form by name or number.</summary>
    private static SpeciesPick SpeciesPick(Node v, string where)
    {
        if (v.Kind != NodeKind.Mapping) return new SpeciesPick(Text(v, where));
        var f = new Fields(v, where);
        string species = Text(f.Take("species") ?? throw new MatchException($"{where}: missing field `species`"),
            $"{where}.species");
        Node form = f.Take("form") ?? throw new MatchException($"{where}: missing field `form`");
        f.Done();
        return form.Kind == NodeKind.String
            ? new SpeciesPick(species, FormName: form.Text)
            : new SpeciesPick(species, FormNumber: Integer(form, $"{where}.form", int.MinValue, int.MaxValue));
    }

    private static PickRequest AbilityChange(Node v)
    {
        const string where = "changes.ability";
        var f = new Fields(v, where);
        var change = new PickRequest { Pick = Pick(f, where), Spread = SpreadOf(f, where) };
        f.Done();
        return change;
    }

    private static MovesChangeRequest MovesChange(Node v)
    {
        const string where = "changes.moves";
        var f = new Fields(v, where);
        var change = new MovesChangeRequest
        {
            Pick = Pick(f, where),
            Spread = SpreadOf(f, where),
            ReplaceAll = f.Take("replace_all") is { } r && Bool(r, $"{where}.replace_all"),
            Pp = Optional(f.Take("pp")) is { } pp ? Integer(pp, $"{where}.pp", 0, 255) : null,
        };
        f.Done();
        return change;
    }

    private static ItemChangeRequest ItemChange(Node v)
    {
        const string where = "changes.item";
        var f = new Fields(v, where);
        var change = new ItemChangeRequest
        {
            Pick = Pick(f, where),
            Spread = SpreadOf(f, where),
            OnlySpecies = f.Take("only_species") is { } o ? List(o, $"{where}.only_species", Text) : [],
            ExceptTags = f.Take("except_tags") is { } e ? List(e, $"{where}.except_tags", Text) : [],
        };
        f.Done();
        return change;
    }

    private static StatusChangeRequest StatusChange(Node v)
    {
        const string where = "changes.status";
        var f = new Fields(v, where);
        var change = new StatusChangeRequest
        {
            Pick = List(f.Take("pick") ?? throw new MatchException($"{where}: missing field `pick`"),
                $"{where}.pick", Enum<StatusName>),
            Spread = SpreadOf(f, where),
        };
        f.Done();
        return change;
    }

    private static HpChangeRequest HpChange(Node v)
    {
        const string where = "changes.hp";
        var f = new Fields(v, where);
        var change = new HpChangeRequest
        {
            Fraction = Optional(f.Take("fraction")) is { } fraction ? Number(fraction, $"{where}.fraction") : null,
            Value = Optional(f.Take("value")) is { } value ? Integer(value, $"{where}.value", 0, ushort.MaxValue) : null,
        };
        f.Done();
        return change;
    }

    // ---- values ----

    private static Node? Optional(Node? v) => v is { IsNull: false } ? v : null;

    private static List<T> List<T>(Node v, string where, Func<Node, string, T> item)
    {
        if (v.Kind != NodeKind.Sequence)
            throw new MatchException($"{where}: expected a list, found {v.Describe()}");
        return v.Items.Select((x, i) => item(x, $"{where}[{i + 1}]")).ToList();
    }

    /// <summary>A string; a whole number counts as its digits (a species or set given by number).</summary>
    private static string Text(Node v, string where) => v.Kind switch
    {
        NodeKind.String => v.Text,
        NodeKind.Int or NodeKind.BigInt => v.KeyLabel(),
        _ => throw new MatchException($"{where}: expected text, found {v.Describe()}"),
    };

    private static bool Bool(Node v, string where) => v.Kind == NodeKind.Bool
        ? v.Bool
        : throw new MatchException($"{where}: expected true or false, found {v.Describe()}");

    private static double Number(Node v, string where) => v.Kind switch
    {
        NodeKind.Int => v.Int,
        NodeKind.Float => v.Float,
        _ => throw new MatchException($"{where}: expected a number, found {v.Describe()}"),
    };

    private static int Integer(Node v, string where, int min, int max) =>
        v.Kind == NodeKind.Int && v.Int >= min && v.Int <= max
            ? (int)v.Int
            : throw new MatchException($"{where}: expected a whole number from {min} to {max}, found {v.Describe()}");

    private static T Enum<T>(Node v, string where) where T : struct, Enum
    {
        string[] names = System.Enum.GetNames<T>();
        if (v.Kind == NodeKind.String)
            foreach (string name in names)
                if (name.ToLowerInvariant() == v.Text)
                    return System.Enum.Parse<T>(name);
        throw new MatchException(
            $"{where}: expected one of {string.Join(", ", names.Select(n => n.ToLowerInvariant()))}, found {v.Describe()}");
    }

    /// <summary>The fields of a mapping; <see cref="Done"/> rejects any that weren't taken.</summary>
    private sealed class Fields
    {
        private readonly List<KeyValuePair<string, Node>> _left = [];
        private readonly string _where;

        public Fields(Node v, string where)
        {
            _where = where;
            if (v.Kind != NodeKind.Mapping)
                throw new MatchException($"{Prefix}expected an object, found {v.Describe()}");
            // A repeated key keeps its last value.
            foreach (KeyValuePair<string, Node> pair in v.Pairs)
            {
                _left.RemoveAll(p => p.Key == pair.Key);
                _left.Add(pair);
            }
        }

        private string Prefix => _where.Length == 0 ? "" : $"{_where}: ";

        public Node? Take(string key)
        {
            int i = _left.FindIndex(p => p.Key == key);
            if (i < 0) return null;
            Node value = _left[i].Value;
            _left.RemoveAt(i);
            return value;
        }

        public List<KeyValuePair<string, Node>> TakeAll()
        {
            var all = _left.ToList();
            _left.Clear();
            return all;
        }

        public void Done()
        {
            if (_left.Count > 0) throw new MatchException($"{Prefix}unknown field `{_left[0].Key}`");
        }
    }

    private enum NodeKind
    {
        Null,
        Bool,
        Int,
        BigInt,
        Float,
        String,
        Sequence,
        Mapping,
    }

    /// <summary>A JSON value, read out of its document.</summary>
    private sealed class Node
    {
        public NodeKind Kind { get; private init; }
        public bool Bool { get; private init; }
        public long Int { get; private init; }
        public double Float { get; private init; }
        /// <summary>The string, or the digits of a whole number too large for <see cref="Int"/>.</summary>
        public string Text { get; private init; } = "";
        public IReadOnlyList<Node> Items { get; private init; } = [];
        public IReadOnlyList<KeyValuePair<string, Node>> Pairs { get; private init; } = [];

        public bool IsNull => Kind == NodeKind.Null;

        public static Node From(JsonElement e) => e.ValueKind switch
        {
            JsonValueKind.True => new Node { Kind = NodeKind.Bool, Bool = true },
            JsonValueKind.False => new Node { Kind = NodeKind.Bool },
            JsonValueKind.String => new Node { Kind = NodeKind.String, Text = e.GetString()! },
            JsonValueKind.Number when e.TryGetInt64(out long n) => new Node { Kind = NodeKind.Int, Int = n },
            JsonValueKind.Number when e.TryGetUInt64(out _) => new Node { Kind = NodeKind.BigInt, Text = e.GetRawText() },
            JsonValueKind.Number => new Node { Kind = NodeKind.Float, Float = e.GetDouble() },
            JsonValueKind.Array => new Node { Kind = NodeKind.Sequence, Items = e.EnumerateArray().Select(From).ToList() },
            JsonValueKind.Object => new Node
            {
                Kind = NodeKind.Mapping,
                Pairs = e.EnumerateObject().Select(p => new KeyValuePair<string, Node>(p.Name, From(p.Value))).ToList(),
            },
            _ => new Node { Kind = NodeKind.Null },
        };

        /// <summary>The value as a string, for a species or set given by number.</summary>
        public string KeyLabel() => Kind switch
        {
            NodeKind.Int => Int.ToString(CultureInfo.InvariantCulture),
            _ => Text,
        };

        public string Describe() => Kind switch
        {
            NodeKind.Null => "null",
            NodeKind.Bool => Bool ? "true" : "false",
            NodeKind.Int => $"the number {Int.ToString(CultureInfo.InvariantCulture)}",
            NodeKind.BigInt => $"the number {Text}",
            NodeKind.Float => $"the number {Float.ToString("R", CultureInfo.InvariantCulture)}",
            NodeKind.String => $"the text \"{Text}\"",
            NodeKind.Sequence => "a list",
            _ => "an object",
        };
    }
}
