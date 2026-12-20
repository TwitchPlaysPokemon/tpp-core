using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using NUnit.Framework;
using TPP.Matchmaker.Data;
using TPP.Matchmaker.Sets;
using TPP.Matchmaker.Sim;

namespace TPP.Matchmaker.Tests;

/// <summary>
/// The recorded expectations kept in the <c>Golden</c> folder, and helpers to compare with them.
/// <para>
/// With the environment variable <c>TPP_MATCHMAKER_RECORD=1</c> the tests that have a recording write
/// what the code does now into that folder (in the source tree) instead of checking it. Run the tests
/// normally first: their failures say what changed.
/// </para>
/// </summary>
public static class Golden
{
    /// <summary>True when the tests write their recordings instead of checking them.</summary>
    public static bool Recording => Environment.GetEnvironmentVariable("TPP_MATCHMAKER_RECORD") == "1";

    private static string SourceDirectory([CallerFilePath] string here = "") =>
        Path.Combine(Path.GetDirectoryName(here)!, "Golden");

    /// <summary>A recorded file: the copy next to the tests, or the one in the source tree when recording.</summary>
    public static string Vendored(string file) =>
        Path.Combine(Recording ? SourceDirectory() : Path.Combine(AppContext.BaseDirectory, "Golden"), file);

    /// <summary>Replaces a recorded file in the source tree.</summary>
    public static void Write(string file, string text) =>
        File.WriteAllText(Path.Combine(SourceDirectory(), file), text.ReplaceLineEndings("\n"));

    public static readonly JsonSerializerOptions Compact =
        new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static readonly JsonSerializerOptions Indented =
        new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping, WriteIndented = true };

    public static JsonElement ReadJson(string path)
    {
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllBytes(path));
        return doc.RootElement.Clone();
    }

    public static IEnumerable<JsonElement> ReadJsonLines(string path) =>
        File.ReadLines(path).Where(l => l.Length > 0).Select(l =>
        {
            using JsonDocument doc = JsonDocument.Parse(l);
            return doc.RootElement.Clone();
        });

    private static readonly Lazy<GameTables> LazyTables = new(() => GameTables.Load());
    public static GameTables Tables => LazyTables.Value;

    private static readonly Lazy<SimTables> LazySim =
        new(() => new SimTables(Tables, Effects.Default));
    public static SimTables Sim => LazySim.Value;

    /// <summary>
    /// The first difference between two JSON values as <c>path: expected … but was …</c>, or null if they
    /// are equal. Numbers compare by value, object keys in any order.
    /// </summary>
    public static string? Difference(JsonElement expected, JsonElement actual, string path = "$")
    {
        string Show(JsonElement e)
        {
            string s = e.GetRawText();
            return s.Length > 200 ? s[..200] + "…" : s;
        }

        if (expected.ValueKind != actual.ValueKind)
            return $"{path}: expected {Show(expected)} but was {Show(actual)}";
        switch (expected.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (JsonProperty p in expected.EnumerateObject())
                {
                    if (!actual.TryGetProperty(p.Name, out JsonElement other))
                        return $"{path}.{p.Name}: expected {Show(p.Value)} but is missing";
                    if (Difference(p.Value, other, $"{path}.{p.Name}") is { } diff) return diff;
                }
                foreach (JsonProperty p in actual.EnumerateObject())
                    if (!expected.TryGetProperty(p.Name, out _))
                        return $"{path}.{p.Name}: unexpected {Show(p.Value)}";
                return null;
            case JsonValueKind.Array:
                int n = expected.GetArrayLength();
                if (n != actual.GetArrayLength())
                    return $"{path}: expected {n} items but was {actual.GetArrayLength()}: " +
                           $"{Show(expected)} vs {Show(actual)}";
                for (int i = 0; i < n; i++)
                    if (Difference(expected[i], actual[i], $"{path}[{i}]") is { } diff)
                        return diff;
                return null;
            case JsonValueKind.Number:
                return expected.GetDouble().Equals(actual.GetDouble())
                    ? null
                    : $"{path}: expected {Show(expected)} but was {Show(actual)}";
            case JsonValueKind.String:
                return expected.GetString() == actual.GetString()
                    ? null
                    : $"{path}: expected {Show(expected)} but was {Show(actual)}";
            default:
                return null;
        }
    }

    public static string? Difference(JsonElement expected, JsonNode? actual, string path = "$")
    {
        using JsonDocument doc = JsonDocument.Parse(actual?.ToJsonString() ?? "null");
        return Difference(expected, doc.RootElement, path);
    }

    // ---- values as the recordings hold them ----

    public static JsonArray Array<T>(IEnumerable<T> items) => new(items.Select(i => (JsonNode?)JsonValue.Create(i)).ToArray());

    private static string SnakeCase(string name)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < name.Length; i++)
        {
            if (char.IsUpper(name[i]) && i > 0) sb.Append('_');
            sb.Append(char.ToLowerInvariant(name[i]));
        }
        return sb.ToString();
    }

    private static T[] InlineArrayItems<TBuffer, T>(TBuffer buffer, int length) where TBuffer : struct =>
        MemoryMarshal.CreateReadOnlySpan(ref Unsafe.As<TBuffer, T>(ref buffer), length).ToArray();

    private static JsonNode FieldValue(object value)
    {
        Type type = value.GetType();
        if (type.GetCustomAttribute<InlineArrayAttribute>() is { } inline)
        {
            Type element = type.GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)[0].FieldType;
            var items = (Array)typeof(Golden)
                .GetMethod(nameof(InlineArrayItems), BindingFlags.Static | BindingFlags.NonPublic)!
                .MakeGenericMethod(type, element).Invoke(null, [value, inline.Length])!;
            return new JsonArray(items.Cast<object>().Select(i => (JsonNode?)FieldValue(i)).ToArray());
        }
        if (type.IsEnum) return JsonValue.Create(Convert.ToInt64(value));
        if (type.IsPrimitive) return JsonValue.Create(Convert.ToDouble(value));
        return Struct(value);
    }

    /// <summary>A plain struct as JSON: every public field by its snake_case name.</summary>
    public static JsonObject Struct(object value)
    {
        var obj = new JsonObject();
        foreach (FieldInfo field in value.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public))
            obj[SnakeCase(field.Name)] = FieldValue(field.GetValue(value)!);
        return obj;
    }

    private static bool IsZero(JsonNode? node) => node switch
    {
        JsonArray a => a.All(IsZero),
        JsonValue v when v.TryGetValue(out double d) => d == 0,
        JsonValue v when v.TryGetValue(out bool b) => !b,
        _ => false,
    };

    /// <summary>Drops fields that are 0, false or arrays of only zeros, as the recordings do.</summary>
    public static JsonNode? Strip(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject obj:
                var stripped = new JsonObject();
                foreach ((string key, JsonNode? value) in obj)
                    if (!IsZero(value))
                        stripped[key] = Strip(value?.DeepClone());
                return stripped;
            case JsonArray array:
                return new JsonArray(array.Select(i => Strip(i?.DeepClone())).ToArray());
            default:
                return node?.DeepClone();
        }
    }

    // ---- battle states ----

    private static readonly MethodInfo SetInlineItemMethod =
        typeof(Golden).GetMethod(nameof(SetInlineItem), BindingFlags.Static | BindingFlags.NonPublic)!;

    private static void SetInlineItem<TBuffer, T>(object box, int index, T value) where TBuffer : struct =>
        MemoryMarshal.CreateSpan(ref Unsafe.As<TBuffer, T>(ref Unsafe.Unbox<TBuffer>(box)), index + 1)[index] = value;

    private static Type InlineElementType(Type type) =>
        type.GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)[0].FieldType;

    /// <summary>
    /// Reads a plain struct the way the golden files write it: fields by their snake_case names, fields
    /// that are left out stay zero. A name that isn't a field of the struct is an error.
    /// </summary>
    public static object FromJson(Type type, JsonElement e)
    {
        if (type == typeof(bool)) return e.GetBoolean();
        if (type.IsPrimitive) return Convert.ChangeType(e.GetInt64(), type);
        object box = Activator.CreateInstance(type)!;
        if (type.GetCustomAttribute<InlineArrayAttribute>() is { } inline)
        {
            Type element = InlineElementType(type);
            MethodInfo set = SetInlineItemMethod.MakeGenericMethod(type, element);
            int i = 0;
            foreach (JsonElement item in e.EnumerateArray())
            {
                if (i >= inline.Length) throw new InvalidDataException($"{type.Name} has only {inline.Length} items");
                set.Invoke(null, [box, i++, FromJson(element, item)]);
            }
            return box;
        }
        Dictionary<string, FieldInfo> fields = type.GetFields(BindingFlags.Instance | BindingFlags.Public)
            .ToDictionary(f => SnakeCase(f.Name));
        foreach (JsonProperty p in e.EnumerateObject())
        {
            if (!fields.TryGetValue(p.Name, out FieldInfo? field))
                throw new InvalidDataException($"{type.Name} has no field {p.Name}");
            field.SetValue(box, FromJson(field.FieldType, p.Value));
        }
        return box;
    }

    public static Battle ReadBattle(JsonElement e) => (Battle)FromJson(typeof(Battle), e);

    /// <summary>
    /// A battle as the recordings hold it: every field by name, each side's Pokémon cut to the team
    /// size, zero fields dropped.
    /// </summary>
    public static JsonNode BattleJson(ref Battle b)
    {
        JsonObject json = Struct(b);
        for (int s = 0; s < 2; s++)
        {
            int n = b.Sides[s].N;
            bool restEmpty = true;
            for (int i = n; i < BattleConst.MaxTeam; i++)
                foreach (byte x in MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref b.Sides[s].Mons[i], 1)))
                    restEmpty &= x == 0;
            if (!restEmpty) continue;
            JsonArray mons = json["sides"]![s]!["mons"]!.AsArray();
            while (mons.Count > n) mons.RemoveAt(mons.Count - 1);
        }
        return Strip(json)!;
    }

    /// <summary>FNV-1a (64-bit) over the battle's bytes, as the recordings hold it.</summary>
    public static string StateHash(ref Battle b)
    {
        ulong h = 0xcbf29ce484222325;
        foreach (byte x in MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref b, 1)))
        {
            h ^= x;
            h *= 0x100000001b3;
        }
        return h.ToString("x16");
    }

    /// <summary>
    /// A settings record as JSON: its public properties by their snake_case names, nested records and
    /// lists included.
    /// </summary>
    public static JsonNode Record(object value)
    {
        Type type = value.GetType();
        if (value is bool flag) return JsonValue.Create(flag);
        if (type.IsPrimitive) return JsonValue.Create(Convert.ToDouble(value));
        if (type.GetCustomAttribute<InlineArrayAttribute>() != null) return FieldValue(value);
        if (value is System.Collections.IEnumerable items and not string)
            return new JsonArray(items.Cast<object>().Select(i => (JsonNode?)Record(i)).ToArray());
        var obj = new JsonObject();
        foreach (PropertyInfo property in type.GetProperties(BindingFlags.Instance | BindingFlags.Public))
            if (property.GetIndexParameters().Length == 0)
                obj[SnakeCase(property.Name)] = Record(property.GetValue(value)!);
        return obj;
    }
}
