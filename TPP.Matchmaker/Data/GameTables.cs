using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;

namespace TPP.Matchmaker.Data;

public readonly record struct BaseStats(ushort Hp, ushort Atk, ushort Def, ushort SpA, ushort SpD, ushort Spe)
{
    /// <summary>By stat index (<see cref="StatCalc.Hp"/> …).</summary>
    public ushort this[int stat] => stat switch
    {
        0 => Hp,
        1 => Atk,
        2 => Def,
        3 => SpA,
        4 => SpD,
        5 => Spe,
        _ => throw new ArgumentOutOfRangeException(nameof(stat)),
    };

    public ushort[] ToArray() => [Hp, Atk, Def, SpA, SpD, Spe];
}

public sealed record GenderRatios(double? M, double? F);

public sealed record Species(
    int Id,
    IReadOnlyList<string> Types,
    BaseStats BaseStats,
    string Name,
    string Color,
    GenderRatios? GenderRatios);

public sealed record MoveData(
    string NameId,
    string Category,
    int Id,
    int? Accuracy,
    string Name,
    int Power,
    int Pp,
    string Type,
    string Target);

public sealed record Nature(int Id, string Name, string? Increased, string? Decreased);

public sealed record Ball(int Id, string Name, string Description);

/// <summary>A type chart as the game reads it.</summary>
public sealed class TypeChart
{
    /// <summary>Multiplier × 10 (0, 5, 10, 20), at <c>attacker * NumTypes + defender</c>.</summary>
    public byte[] Mult { get; } = new byte[GameTables.NumTypes * GameTables.NumTypes];

    /// <summary>
    /// Entries after the 0xFE separator: the game skips them for a target identified by Foresight or
    /// Odor Sleuth or hit by a Scrappy attacker (in the normal chart, Normal and Fighting against Ghost).
    /// </summary>
    public bool[] Ignorable { get; } = new bool[GameTables.NumTypes * GameTables.NumTypes];

    private readonly ushort[] _order = new ushort[GameTables.NumTypes * GameTables.NumTypes];

    /// <summary>Where the entry stands in the chart (0: it has none): the game applies them in that order.</summary>
    public int Order(int attacker, int defender) => _order[attacker * GameTables.NumTypes + defender];

    public byte this[int attacker, int defender] => Mult[attacker * GameTables.NumTypes + defender];

    public bool IsIgnorable(int attacker, int defender) => Ignorable[attacker * GameTables.NumTypes + defender];

    /// <summary>
    /// Decodes PBR's <c>effectiveness-*.bin</c>: triplets (attacker, defender, multiplier × 10) up to a
    /// 0xFF triplet. A 0xFE triplet separates the entries Foresight ignores; they still apply normally.
    /// </summary>
    public static TypeChart Decode(ReadOnlySpan<byte> bytes)
    {
        var chart = new TypeChart();
        Array.Fill(chart.Mult, (byte)10);
        int count = 0;
        bool after = false;
        for (int i = 0; i + 2 < bytes.Length; i += 3)
        {
            byte a = bytes[i], d = bytes[i + 1], m = bytes[i + 2];
            if (a == 0xFF) break;
            if (a == 0xFE)
            {
                after = true;
                continue;
            }
            if (a >= GameTables.NumTypes || d >= GameTables.NumTypes)
                throw new InvalidDataException($"type chart entry out of range at byte {i}: ({a}, {d}, {m})");
            chart.Mult[a * GameTables.NumTypes + d] = m;
            chart._order[a * GameTables.NumTypes + d] = (ushort)(count + 1);
            if (after) chart.Ignorable[a * GameTables.NumTypes + d] = true;
            count++;
        }
        if (count == 0) throw new InvalidDataException("type chart binary contained no entries");
        return chart;
    }
}

/// <summary>
/// Gen 4 reference tables: pokecat's JSON data and PBR's type-effectiveness binaries.
/// </summary>
public sealed class GameTables
{
    public const int NumTypes = 18;

    public IReadOnlyList<string> Types { get; }

    /// <summary>
    /// Every <c>effectiveness-&lt;name&gt;.bin</c> of the game data, by name; <c>normal</c> (the game's
    /// own chart) is first.
    /// </summary>
    public IReadOnlyList<(string Name, TypeChart Chart)> TypeCharts { get; }

    /// <summary>The game's own type chart.</summary>
    public TypeChart TypeChart => TypeCharts[0].Chart;

    /// <summary>Indexed by national dex id (index 0 is null).</summary>
    public IReadOnlyList<Species?> Species { get; }

    /// <summary>Species weight in hectograms (0.1 kg), by national dex id (index 0 unused).</summary>
    public IReadOnlyList<ushort> WeightsHg { get; }

    public IReadOnlyList<MoveData> Moves { get; }

    /// <summary>Indexed by ability id; index 0 = no ability.</summary>
    public IReadOnlyList<string?> Abilities { get; }

    /// <summary>Indexed by item id; index 0 = no item.</summary>
    public IReadOnlyList<string?> Items { get; }

    public IReadOnlyList<Ball> Balls { get; }
    public IReadOnlyList<Nature> Natures { get; }
    public IReadOnlyDictionary<string, BaseStats> DeoxysBaseStats { get; }
    public IReadOnlyDictionary<string, BaseStats> WormadamBaseStats { get; }

    /// <summary>Natural Gift's type and power by berry name.</summary>
    public IReadOnlyDictionary<string, (string Type, int? Power)> NaturalGift { get; }

    private readonly Dictionary<string, int> _speciesByName = new();
    private readonly Dictionary<string, int> _moveByName = new();
    private readonly Dictionary<string, int> _abilityByName = new();
    private readonly Dictionary<string, int> _itemByName = new();
    private readonly Dictionary<string, int> _ballByName = new();
    private readonly Dictionary<string, int> _natureByName = new();
    private readonly Dictionary<string, int> _typeByName = new();

    /// <summary>
    /// Prefix of the game data files (<c>GameData/gen4</c>) among this assembly's resources. They are
    /// embedded so that a single-file publish of the core carries them.
    /// </summary>
    private const string ResourcePrefix = "gen4/";

    /// <summary>The game data built into this assembly.</summary>
    public static GameTables Load() => new();

    /// <summary>Names of the game data files, without the folder.</summary>
    private static IEnumerable<string> FileNames() =>
        typeof(GameTables).Assembly.GetManifestResourceNames()
            .Where(n => n.StartsWith(ResourcePrefix, StringComparison.Ordinal))
            .Select(n => n[ResourcePrefix.Length..]);

    private static byte[] ReadFile(string file)
    {
        Assembly assembly = typeof(GameTables).Assembly;
        using Stream stream = assembly.GetManifestResourceStream(ResourcePrefix + file)
            ?? throw new InvalidDataException($"game data file {file} is missing from {assembly.GetName().Name}");
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }

    private static JsonElement ReadJson(string file)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(ReadFile(file));
            return doc.RootElement.Clone();
        }
        catch (JsonException e)
        {
            throw new InvalidDataException($"reading game data file {file}: {e.Message}", e);
        }
    }

    private static string? StringOrNull(JsonElement e) => e.ValueKind == JsonValueKind.Null ? null : e.GetString();

    private static BaseStats ReadBaseStats(JsonElement e) => new(
        e.GetProperty("hp").GetUInt16(), e.GetProperty("atk").GetUInt16(), e.GetProperty("def").GetUInt16(),
        e.GetProperty("spA").GetUInt16(), e.GetProperty("spD").GetUInt16(), e.GetProperty("spe").GetUInt16());

    private static Dictionary<string, BaseStats> ReadBaseStatsMap(JsonElement e) =>
        e.EnumerateObject().ToDictionary(p => p.Name, p => ReadBaseStats(p.Value));

    private GameTables()
    {
        Types = ReadJson("types.json").EnumerateArray().Select(t => t.GetString()!).ToList();
        if (Types.Count != NumTypes)
            throw new InvalidDataException($"expected {NumTypes} types, found {Types.Count}");
        TypeCharts = LoadTypeCharts();

        var species = new List<Species?>();
        foreach (JsonElement s in ReadJson("pokedex.json").EnumerateArray())
        {
            if (s.ValueKind == JsonValueKind.Null)
            {
                species.Add(null);
                continue;
            }
            GenderRatios? ratios = null;
            if (s.TryGetProperty("gender_ratios", out JsonElement g) && g.ValueKind == JsonValueKind.Object)
                ratios = new GenderRatios(
                    g.TryGetProperty("m", out JsonElement m) && m.ValueKind == JsonValueKind.Number ? m.GetDouble() : null,
                    g.TryGetProperty("f", out JsonElement f) && f.ValueKind == JsonValueKind.Number ? f.GetDouble() : null);
            species.Add(new Species(
                s.GetProperty("id").GetInt32(),
                s.GetProperty("types").EnumerateArray().Select(t => t.GetString()!).ToList(),
                ReadBaseStats(s.GetProperty("basestats")),
                s.GetProperty("name").GetString()!,
                s.GetProperty("color").GetString()!,
                ratios));
        }
        Species = species;

        WeightsHg = ReadJson("weights.json").EnumerateArray()
            .Select(w => w.ValueKind == JsonValueKind.Null ? (ushort)0 : w.GetUInt16()).ToList();
        if (WeightsHg.Count != Species.Count)
            throw new InvalidDataException(
                $"weights.json has {WeightsHg.Count} entries, pokedex.json {Species.Count}");

        var moves = new List<MoveData>();
        foreach (JsonElement m in ReadJson("moves.json").EnumerateArray())
        {
            // Entries without an id aren't moves of this generation.
            if (!m.TryGetProperty("id", out JsonElement id) || id.ValueKind == JsonValueKind.Null) continue;
            JsonElement acc = m.GetProperty("accuracy");
            moves.Add(new MoveData(
                m.GetProperty("name_id").GetString()!,
                m.GetProperty("category").GetString()!,
                id.GetInt32(),
                acc.ValueKind == JsonValueKind.Null ? null : acc.GetInt32(),
                m.GetProperty("name").GetString()!,
                m.GetProperty("power").GetInt32(),
                m.GetProperty("pp").GetInt32(),
                m.GetProperty("type").GetString()!,
                m.GetProperty("target").GetString()!));
        }
        Moves = moves;

        Abilities = ReadJson("abilities.json").EnumerateArray().Select(StringOrNull).ToList();
        Items = ReadJson("items.json").EnumerateArray().Select(StringOrNull).ToList();
        Balls = ReadJson("balls.json").EnumerateArray().Select(b => new Ball(
            b.GetProperty("id").GetInt32(),
            b.GetProperty("name").GetString()!,
            b.TryGetProperty("description", out JsonElement d) ? d.GetString() ?? "" : "")).ToList();
        Natures = ReadJson("natures.json").EnumerateArray().Select(n => new Nature(
            n.GetProperty("id").GetInt32(),
            n.GetProperty("name").GetString()!,
            StringOrNull(n.GetProperty("increased")),
            StringOrNull(n.GetProperty("decreased")))).ToList();
        DeoxysBaseStats = ReadBaseStatsMap(ReadJson("deoxys_basestats.json"));
        WormadamBaseStats = ReadBaseStatsMap(ReadJson("wormadam_basestats.json"));
        NaturalGift = ReadJson("natural_gift_effects.json").EnumerateObject().ToDictionary(
            p => p.Name,
            p => (p.Value[0].GetString()!,
                p.Value[1].ValueKind == JsonValueKind.Null ? (int?)null : p.Value[1].GetInt32()));

        BuildIndexes();
    }

    /// <summary>Every <c>effectiveness-&lt;name&gt;.bin</c>, <c>normal</c> first, then by name.</summary>
    private static List<(string, TypeChart)> LoadTypeCharts()
    {
        const string prefix = "effectiveness-", suffix = ".bin";
        var charts = new List<(string Name, TypeChart Chart)>();
        foreach (string file in FileNames())
        {
            if (!file.StartsWith(prefix, StringComparison.Ordinal) || !file.EndsWith(suffix, StringComparison.Ordinal))
                continue;
            string name = file[prefix.Length..^suffix.Length];
            try
            {
                charts.Add((name, TypeChart.Decode(ReadFile(file))));
            }
            catch (InvalidDataException e)
            {
                throw new InvalidDataException($"decoding game data file {file}: {e.Message}", e);
            }
        }
        charts.Sort((a, b) =>
        {
            int byNormal = (a.Name != "normal").CompareTo(b.Name != "normal");
            return byNormal != 0 ? byNormal : string.CompareOrdinal(a.Name, b.Name);
        });
        if (charts.Count == 0 || charts[0].Name != "normal")
            throw new InvalidDataException("no effectiveness-normal.bin in the game data");
        return charts;
    }

    private void BuildIndexes()
    {
        for (int i = 0; i < Types.Count; i++)
            _typeByName[Names.NormalizeGeneric(Types[i])] = i;
        foreach (Species? sp in Species)
            if (sp != null)
                _speciesByName[Names.NormalizeSpecies(sp.Name)] = sp.Id;
        // Exact (normalised) keys take precedence over loose keys.
        for (int i = 0; i < Moves.Count; i++) _moveByName.TryAdd(Names.NormalizeGeneric(Moves[i].Name), i);
        for (int i = 0; i < Moves.Count; i++) _moveByName.TryAdd(Names.NormalizeLoose(Moves[i].Name), i);
        for (int i = 0; i < Abilities.Count; i++)
            if (Abilities[i] is { } name)
                _abilityByName.TryAdd(Names.NormalizeGeneric(name), i);
        for (int i = 0; i < Abilities.Count; i++)
            if (Abilities[i] is { } name)
                _abilityByName.TryAdd(Names.NormalizeLoose(name), i);
        for (int i = 0; i < Items.Count; i++)
            if (Items[i] is { } name)
                _itemByName.TryAdd(Names.NormalizeGeneric(name), i);
        for (int i = 0; i < Items.Count; i++)
            if (Items[i] is { } name)
                _itemByName.TryAdd(Names.NormalizeLoose(name), i);
        for (int i = 0; i < Balls.Count; i++) _ballByName.TryAdd(Names.NormalizeBall(Balls[i].Name), i);
        for (int i = 0; i < Natures.Count; i++) _natureByName.TryAdd(Names.NormalizeGeneric(Natures[i].Name), i);
    }

    private static int? Find(Dictionary<string, int> index, string key) =>
        index.TryGetValue(key, out int value) ? value : null;

    public int? TypeId(string name) => Find(_typeByName, Names.NormalizeGeneric(name));

    /// <summary>Index of the type chart named <paramref name="name"/> in <see cref="TypeCharts"/>.</summary>
    public int TypeChartIndex(string name)
    {
        for (int i = 0; i < TypeCharts.Count; i++)
            if (TypeCharts[i].Name == name)
                return i;
        throw new ArgumentException(
            $"no type chart named \"{name}\" (have: {string.Join(", ", TypeCharts.Select(c => c.Name))})");
    }

    public Species? SpeciesById(long id) => id >= 0 && id < Species.Count ? Species[(int)id] : null;

    public Species? SpeciesByName(string name) =>
        Find(_speciesByName, Names.NormalizeSpecies(name)) is { } id ? SpeciesById(id) : null;

    /// <summary>Index into <see cref="Moves"/> by (case-insensitive) name.</summary>
    public int? MoveIndex(string name) =>
        Find(_moveByName, Names.NormalizeGeneric(name)) ?? Find(_moveByName, Names.NormalizeLoose(name));

    public int? AbilityId(string name) =>
        Find(_abilityByName, Names.NormalizeGeneric(name)) ?? Find(_abilityByName, Names.NormalizeLoose(name));

    public string? AbilityName(long id) => id >= 0 && id < Abilities.Count ? Abilities[(int)id] : null;

    public int? ItemId(string name) =>
        Find(_itemByName, Names.NormalizeGeneric(name)) ?? Find(_itemByName, Names.NormalizeLoose(name));

    public string? ItemName(long id) => id >= 0 && id < Items.Count ? Items[(int)id] : null;

    /// <summary>Index into <see cref="Balls"/> by name (with or without " Ball").</summary>
    public int? BallIndex(string name) => Find(_ballByName, Names.NormalizeBall(name));

    public int? NatureIndex(string name) => Find(_natureByName, Names.NormalizeGeneric(name));
}
