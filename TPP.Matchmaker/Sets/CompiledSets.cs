using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using TPP.Matchmaker.Data;

namespace TPP.Matchmaker.Sets;

/// <summary>
/// Reads sets from <c>pbrpokemondb.json</c>: the file tpp's <c>compile.py</c> writes from the pokeset
/// YAML files, a JSON array of sets as pokecat populated them. tpp loads its sets from that same file, so
/// the two agree on which sets exist and what they are. Everything is taken as written (species with
/// form adjustments, stats, tags, in-game name); only ids are checked against the game tables.
/// </summary>
public static class CompiledSets
{
    /// <summary>
    /// Loads every set of the file, in file order. A set that can't be used is left out and reported;
    /// the first set with a given species and set name wins.
    /// </summary>
    /// <exception cref="InvalidDataException">If the file isn't a JSON array.</exception>
    public static (SetPool Pool, LoadReport Report) Load(string path, GameTables tables)
    {
        using FileStream stream = File.OpenRead(path);
        return Read(stream, Path.GetFileName(path), tables);
    }

    /// <param name="file">The name recorded as each set's <see cref="PopulatedSet.File"/>.</param>
    public static (SetPool Pool, LoadReport Report) Read(Stream json, string file, GameTables tables)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException e)
        {
            throw new InvalidDataException($"{file}: {e.Message}");
        }
        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Array)
                throw new InvalidDataException($"{file}: expected an array of sets");
            var ids = new Ids(tables);
            var sets = new List<PopulatedSet>();
            var errors = new List<LoadMessage>();
            var seen = new Dictionary<(int, string), int>();
            int index = 0;
            foreach (JsonElement e in document.RootElement.EnumerateArray())
            {
                try
                {
                    PopulatedSet set = ReadSet(e, file, index, tables, ids);
                    if (seen.TryGetValue((set.Species.Id, set.SetName), out int first))
                        errors.Add(new LoadMessage(file, index,
                            $"duplicate set \"{set.SetName}\" for species {set.Species.Id} ({set.Species.Name}): " +
                            $"already defined by entry {first}"));
                    else
                    {
                        seen[(set.Species.Id, set.SetName)] = index;
                        sets.Add(set);
                    }
                }
                catch (Exception ex) when (ex is InvalidDataException or KeyNotFoundException
                                               or InvalidOperationException or FormatException)
                {
                    errors.Add(new LoadMessage(file, index, ex.Message));
                }
                index++;
            }
            return (new SetPool(sets), new LoadReport(1, sets.Count, errors, []));
        }
    }

    /// <summary>Lookups from the ids the file uses to table indexes.</summary>
    private sealed class Ids(GameTables tables)
    {
        public Dictionary<int, int> Moves { get; } =
            Enumerable.Range(0, tables.Moves.Count).ToDictionary(i => tables.Moves[i].Id);
        public Dictionary<int, int> Balls { get; } =
            Enumerable.Range(0, tables.Balls.Count).ToDictionary(i => tables.Balls[i].Id);
        public Dictionary<int, Nature> Natures { get; } = tables.Natures.ToDictionary(n => n.Id);
    }

    private static InvalidDataException Bad(string what) => new(what);

    private static JsonElement Field(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out JsonElement value)
            ? value
            : throw Bad($"missing field `{name}`");

    private static string Text(JsonElement e, string name)
    {
        JsonElement v = Field(e, name);
        return v.ValueKind == JsonValueKind.String ? v.GetString()! : throw Bad($"{name}: expected text");
    }

    private static string? OptionalText(JsonElement v, string name) => v.ValueKind switch
    {
        JsonValueKind.Null => null,
        JsonValueKind.String => v.GetString(),
        _ => throw Bad($"{name}: expected text or null"),
    };

    private static bool Flag(JsonElement e, string name) => Field(e, name).ValueKind switch
    {
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        _ => throw Bad($"{name}: expected true or false"),
    };

    private static long Whole(JsonElement v, string name, long min, long max) =>
        v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out long n) && n >= min && n <= max
            ? n
            : throw Bad($"{name}: expected a whole number from {min} to {max}, found {v.GetRawText()}");

    private static long Whole(JsonElement e, string name, long min, long max, bool field) =>
        Whole(Field(e, name), name, min, max);

    private static T[] Stats<T>(JsonElement e, string name, long max, Func<long, T> convert)
    {
        JsonElement map = Field(e, name);
        return StatCalc.StatNames.Select(stat => convert(Whole(Field(map, stat), $"{name}.{stat}", 0, max))).ToArray();
    }

    private static List<JsonElement> Items(JsonElement e, string name)
    {
        JsonElement v = Field(e, name);
        return v.ValueKind == JsonValueKind.Array ? v.EnumerateArray().ToList() : throw Bad($"{name}: expected a list");
    }

    private static IReadOnlyList<IReadOnlyList<string?>> NameGroups(JsonElement e, string name) =>
        Items(e, name).Select(group => group.ValueKind == JsonValueKind.Array
            ? (IReadOnlyList<string?>)group.EnumerateArray().Select(n => OptionalText(n, name)).ToList()
            : throw Bad($"{name}: expected a list of lists")).ToList();

    private static Species ReadSpecies(JsonElement e)
    {
        JsonElement sp = Field(e, "species");
        // pokecat leaves an Arceus's colour as a one-element list.
        JsonElement colour = Field(sp, "color");
        string colourName = colour.ValueKind == JsonValueKind.Array && colour.GetArrayLength() > 0
            ? OptionalText(colour[0], "species.color") ?? ""
            : OptionalText(colour, "species.color") ?? "";
        GenderRatios? ratios = null;
        if (sp.TryGetProperty("gender_ratios", out JsonElement gr) && gr.ValueKind == JsonValueKind.Object)
            ratios = new GenderRatios(
                gr.TryGetProperty("m", out JsonElement m) ? m.GetDouble() : null,
                gr.TryGetProperty("f", out JsonElement f) ? f.GetDouble() : null);
        ushort[] baseStats = Stats(sp, "basestats", ushort.MaxValue, n => (ushort)n);
        return new Species(
            (int)Whole(sp, "id", 1, ushort.MaxValue, true),
            Items(sp, "types").Select(t => OptionalText(t, "species.types") ?? throw Bad("species.types: null")).ToList(),
            new BaseStats(baseStats[0], baseStats[1], baseStats[2], baseStats[3], baseStats[4], baseStats[5]),
            Text(sp, "name"),
            colourName,
            ratios);
    }

    private static PopulatedSet ReadSet(JsonElement e, string file, int index, GameTables tables, Ids ids)
    {
        if (e.ValueKind != JsonValueKind.Object) throw Bad("not a set");

        List<int> IdsOf(string name, int count) => Items(e, name)
            .Select(x => (int)Whole(Field(x, "id"), $"{name}.id", 0, count - 1)).ToList();

        long natureId = Whole(Field(Field(e, "nature"), "id"), "nature.id", 0, int.MaxValue);
        if (!ids.Natures.TryGetValue((int)natureId, out Nature? nature)) throw Bad($"nature.id: unknown nature {natureId}");

        var moves = new List<IReadOnlyList<MoveSlot>>();
        foreach (JsonElement slot in Items(e, "moves"))
        {
            if (slot.ValueKind != JsonValueKind.Array || slot.GetArrayLength() == 0)
                throw Bad("moves: expected a non-empty list for each slot");
            moves.Add(slot.EnumerateArray().Select(m =>
            {
                long id = Whole(Field(m, "id"), "moves.id", 0, int.MaxValue);
                if (!ids.Moves.TryGetValue((int)id, out int move)) throw Bad($"moves.id: unknown move {id}");
                return new MoveSlot(move, (byte)Whole(Field(m, "pp"), "moves.pp", 0, 255),
                    (byte)Whole(Field(m, "pp_ups"), "moves.pp_ups", 0, 255));
            }).ToList());
        }
        if (moves.Count is 0 or > 4) throw Bad($"moves: expected 1 to 4 slots, found {moves.Count}");

        List<string?> genders = Items(e, "gender").Select(g => OptionalText(g, "gender")).ToList();
        if (genders.Count == 0 || genders.Any(g => g is not (null or "m" or "f")))
            throw Bad("gender: expected a non-empty list of \"m\", \"f\" or null");

        List<int> balls = Items(e, "ball").Select(b =>
        {
            long id = Whole(Field(b, "id"), "ball.id", 0, int.MaxValue);
            return ids.Balls.TryGetValue((int)id, out int ball) ? ball : throw Bad($"ball.id: unknown ball {id}");
        }).ToList();
        List<int> abilities = IdsOf("ability", tables.Abilities.Count);
        List<int> items = IdsOf("item", tables.Items.Count);
        if (abilities.Count == 0 || items.Count == 0 || balls.Count == 0)
            throw Bad("ability, item and ball each need at least one candidate");

        JsonElement rarity = Field(e, "rarity");
        if (rarity.ValueKind != JsonValueKind.Number || !(rarity.GetDouble() >= 0.0) || double.IsInfinity(rarity.GetDouble()))
            throw Bad("rarity: expected a number of 0 or more");

        return new PopulatedSet
        {
            File = file,
            DocIndex = index,
            Species = ReadSpecies(e),
            SetName = Text(e, "setname"),
            DisplayName = Text(e, "displayname"),
            IngameName = Text(e, "ingamename"),
            Nature = nature,
            Ivs = Stats(e, "ivs", 31, n => (byte)n),
            Evs = Stats(e, "evs", ushort.MaxValue, n => (ushort)n),
            Stats = Stats(e, "stats", ushort.MaxValue, n => (ushort)n),
            Level = (byte)Whole(e, "level", 1, 100, true),
            Happiness = Whole(e, "happiness", 0, 255, true),
            Form = Whole(e, "form", 0, 255, true),
            Shiny = Flag(e, "shiny"),
            Biddable = Flag(e, "biddable"),
            Hidden = Flag(e, "hidden"),
            Rarity = rarity.GetDouble(),
            CurrHp = (ushort)Whole(e, "curr_hp", 0, ushort.MaxValue, true),
            Ability = abilities,
            Item = items,
            Ball = balls,
            Gender = genders,
            Moves = moves,
            Combinations = NameGroups(e, "combinations"),
            Separations = NameGroups(e, "separations"),
            Tags = Items(e, "tags").Select(t => OptionalText(t, "tags") ?? throw Bad("tags: null")).ToList(),
            Warnings = [],
        };
    }
}
