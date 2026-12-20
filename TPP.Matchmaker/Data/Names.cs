using System.Linq;
using System.Text;

namespace TPP.Matchmaker.Data;

/// <summary>
/// Name normalisation, mirroring pokecat's <c>normalize_name</c> and the case-insensitive
/// matching it does for moves, items, abilities, natures and balls.
/// </summary>
public static class Names
{
    private static readonly (string Search, string Replace)[] PokemonNameNormalizations =
    [
        ("nidoran♂", "nidoran-m"),
        ("nidoran♀", "nidoran-f"),
        ("nidoranm", "nidoran-m"),
        ("nidoranf", "nidoran-f"),
        ("nidoran(m)", "nidoran-m"),
        ("nidoran(f)", "nidoran-f"),
        ("nidoran\u000b", "nidoran-m"),
        ("nidoran\u000c", "nidoran-f"),
        ("farfetch'd", "farfetchd"),
        ("flabébé", "flabebe"),
        ("mime jr.", "mime-jr"),
        ("mime-jr.", "mime-jr"),
    ];

    /// <summary>Key for species names.</summary>
    public static string NormalizeSpecies(string name)
    {
        name = name.ToLowerInvariant();
        foreach ((string search, string replace) in PokemonNameNormalizations)
            name = name.Replace(search, replace);
        name = name.Trim().Replace(' ', '-');
        var sb = new StringBuilder(name.Length);
        foreach (char c in name)
            if (c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-')
                sb.Append(c);
        return sb.ToString();
    }

    /// <summary>Lower-case, lightly ASCII-folded key for move, item, ability, nature and ball lookups.</summary>
    public static string NormalizeGeneric(string name)
    {
        name = name.Trim().ToLowerInvariant();
        var sb = new StringBuilder(name.Length);
        foreach (char c in name)
            sb.Append(c switch
            {
                'é' or 'è' or 'ê' => 'e',
                '’' => '\'',
                _ => c,
            });
        return sb.ToString();
    }

    /// <summary>
    /// Looser key: <see cref="NormalizeGeneric"/> without spaces and hyphens. pokecat's fuzzy matcher
    /// silently accepts such variants ("Solarbeam", "Mega Horn", "Sand-Attack").
    /// </summary>
    public static string NormalizeLoose(string name) =>
        new(NormalizeGeneric(name).Where(c => c != ' ' && c != '-').ToArray());

    /// <summary>Balls may be given with or without the " Ball" suffix.</summary>
    public static string NormalizeBall(string name)
    {
        string n = NormalizeGeneric(name);
        return n.EndsWith(" ball", System.StringComparison.Ordinal) ? n[..^5] : n;
    }
}
