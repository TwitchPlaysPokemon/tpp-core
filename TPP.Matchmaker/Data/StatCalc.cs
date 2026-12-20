using System;

namespace TPP.Matchmaker.Data;

/// <summary>Gen 4 stat calculation, as pokecat's <c>stats.calculate_stat</c>.</summary>
public static class StatCalc
{
    /// <summary>Stat index order used throughout (pokecat's <c>statnames</c>).</summary>
    public const int Hp = 0, Atk = 1, Def = 2, SpA = 3, SpD = 4, Spe = 5;

    public static readonly string[] StatNames = ["hp", "atk", "def", "spA", "spD", "spe"];

    public static ushort CalculateStat(int baseStat, int ev, int iv, int stat, Nature nature, int level)
    {
        bool isHp = stat == Hp;
        if (isHp && baseStat == 1) return 1; // Shedinja
        uint growth = (uint)(baseStat * 2 + ev / 4 + iv + (isHp ? 100 : 0));
        uint statVal = (isHp ? 10u : 5u) + growth * (uint)level / 100;
        uint natureVal = 10;
        if (nature.Increased != null && nature.Decreased != null)
        {
            string name = StatNames[stat];
            if (string.Equals(nature.Increased, name, StringComparison.OrdinalIgnoreCase)) natureVal = 11;
            else if (string.Equals(nature.Decreased, name, StringComparison.OrdinalIgnoreCase)) natureVal = 9;
        }
        return unchecked((ushort)(statVal * natureVal / 10));
    }

    public static ushort[] CalculateAll(BaseStats baseStats, ushort[] evs, byte[] ivs, Nature nature, int level)
    {
        var result = new ushort[6];
        for (int i = 0; i < 6; i++)
            result[i] = CalculateStat(baseStats[i], evs[i], ivs[i], i, nature, level);
        return result;
    }
}
