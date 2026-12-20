using System;
using System.Text;

namespace TPP.Matchmaker.Data;

/// <summary>Pokémon forms, as pokecat's <c>forms.py</c> numbers and names them.</summary>
public static class Forms
{
    public const int Deoxys = 386;
    public const int Unown = 201;
    public const int Burmy = 412;
    public const int Wormadam = 413;
    public const int Shellos = 422;
    public const int Gastrodon = 423;

    private const string Unowns = "ABCDEFGHIJKLMNOPQRSTUVWXYZ!?";
    private static readonly string[] BurmyWormadam = ["Plant", "Sandy", "Trash"];
    private static readonly string[] DeoxysForms = ["Normal", "Attack", "Defense", "Speed"];
    private static readonly string[] ShellosGastrodon = ["West", "East"];

    private static string[]? FormList(int species) => species switch
    {
        Deoxys => DeoxysForms,
        Burmy or Wormadam => BurmyWormadam,
        Shellos or Gastrodon => ShellosGastrodon,
        _ => null,
    };

    public static string? FormName(int species, long form)
    {
        if (form < 0) return null;
        if (species == Unown) return form < Unowns.Length ? Unowns[(int)form].ToString() : null;
        string[]? list = FormList(species);
        return list != null && form < list.Length ? list[form] : null;
    }

    /// <summary>How many forms a species has (1: it has no forms).</summary>
    public static int FormCount(int species) =>
        species == Unown ? Unowns.Length : FormList(species)?.Length ?? 1;

    private static string TitleCase(string s)
    {
        var sb = new StringBuilder(s.Length);
        bool newWord = true;
        foreach (char c in s)
        {
            if (char.IsLetterOrDigit(c))
            {
                sb.Append(newWord ? char.ToUpperInvariant(c) : char.ToLowerInvariant(c));
                newWord = false;
            }
            else
            {
                sb.Append(c);
                newWord = true;
            }
        }
        return sb.ToString();
    }

    public static long? FormNumber(int species, string name)
    {
        name = TitleCase(name);
        if (species == Unown)
        {
            int i = name.Length == 1 ? Unowns.IndexOf(name[0]) : -1;
            return i >= 0 ? i : null;
        }
        string[]? list = FormList(species);
        if (list == null) return null;
        int idx = Array.IndexOf(list, name);
        return idx >= 0 ? idx : null;
    }

    /// <summary>Arceus's and Judgment's type for a plate item name (null: no item).</summary>
    public static string MultitypeType(string? plate) => plate switch
    {
        "Meadow Plate" => "Grass",
        "Flame Plate" => "Fire",
        "Splash Plate" => "Water",
        "Sky Plate" => "Flying",
        "Insect Plate" => "Bug",
        "Toxic Plate" => "Poison",
        "Zap Plate" => "Electric",
        "Mind Plate" => "Psychic",
        "Stone Plate" => "Rock",
        "Earth Plate" => "Ground",
        "Dread Plate" => "Dark",
        "Spooky Plate" => "Ghost",
        "Iron Plate" => "Steel",
        "Fist Plate" => "Fighting",
        "Icicle Plate" => "Ice",
        "Draco Plate" => "Dragon",
        "Pixie Plate" => "Fairy",
        _ => "Normal",
    };

    public static string MultitypeColor(string? plate) => plate switch
    {
        "Meadow Plate" or "Insect Plate" => "Green",
        "Flame Plate" => "Red",
        "Splash Plate" or "Sky Plate" or "Icicle Plate" => "Blue",
        "Toxic Plate" or "Spooky Plate" or "Draco Plate" => "Purple",
        "Zap Plate" or "Stone Plate" => "Yellow",
        "Mind Plate" or "Pixie Plate" => "Pink",
        "Earth Plate" or "Fist Plate" => "Brown",
        "Dread Plate" => "Black",
        "Iron Plate" => "Gray",
        _ => "White",
    };
}
