using System;
using System.Collections.Generic;
using System.Linq;

namespace TPP.Matchmaker.Sets;

/// <summary>A problem with one entry of the sets file.</summary>
/// <param name="File">Name of the file.</param>
/// <param name="Doc">Index of the entry in the file.</param>
public sealed record LoadMessage(string File, int Doc, string Message);

public sealed record LoadReport(
    int Files,
    int Sets,
    IReadOnlyList<LoadMessage> Errors,
    IReadOnlyList<LoadMessage> Warnings);

/// <summary>
/// The loaded sets, in a fixed order (drafting and <see cref="Rng.ForIndex"/> go by it). Load them with
/// <see cref="CompiledSets"/>.
/// </summary>
public sealed class SetPool
{
    public IReadOnlyList<PopulatedSet> Sets { get; }

    public SetPool(IReadOnlyList<PopulatedSet> sets) => Sets = sets;

    /// <summary>
    /// Finds a set by <c>&lt;species&gt;:&lt;setname&gt;</c>, where species is the dex number (the set's key,
    /// e.g. <c>248:Standard</c>) or the species name (<c>Tyranitar:Standard</c>). Set names match
    /// case-insensitively.
    /// </summary>
    /// <returns>The set's index in <see cref="Sets"/>.</returns>
    /// <exception cref="ArgumentException">If no set, or more than one, matches.</exception>
    public int Find(string key)
    {
        int colon = key.IndexOf(':');
        if (colon < 0)
            throw new ArgumentException($"\"{key}\": expected <species>:<setname>, e.g. 248:Standard");
        string who = key[..colon].Trim();
        string setName = key[(colon + 1)..].Trim();
        int? id = ushort.TryParse(who, System.Globalization.NumberStyles.AllowLeadingSign,
            System.Globalization.CultureInfo.InvariantCulture, out ushort parsed)
            ? parsed
            : null;
        const StringComparison ignoreCase = StringComparison.OrdinalIgnoreCase;
        List<int> hits = Enumerable.Range(0, Sets.Count).Where(i =>
        {
            PopulatedSet s = Sets[i];
            return s.SetName.Equals(setName, ignoreCase)
                   && (id == s.Species.Id || s.Species.Name.Equals(who, ignoreCase));
        }).ToList();
        return hits.Count switch
        {
            1 => hits[0],
            0 => throw new ArgumentException($"unknown set \"{key}\""),
            _ => throw new ArgumentException(
                $"\"{key}\" is ambiguous: {string.Join(", ", hits.Select(i => Sets[i].Key))}"),
        };
    }

    public int DistinctSpecies => Sets.Select(s => s.Species.Id).Distinct().Count();
}
