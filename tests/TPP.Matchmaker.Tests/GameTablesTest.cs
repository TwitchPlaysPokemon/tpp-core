using System;
using System.Linq;
using NUnit.Framework;
using TPP.Matchmaker.Data;

namespace TPP.Matchmaker.Tests;

public class GameTablesTest
{
    private static GameTables T => Golden.Tables;
    private static int Type(string name) => T.TypeId(name)!.Value;

    [Test]
    public void DecodesTheGameTypeChart()
    {
        TypeChart chart = T.TypeChart;
        Assert.That(chart[Type("Fire"), Type("Grass")], Is.EqualTo(20));
        Assert.That(chart[Type("Electric"), Type("Ground")], Is.EqualTo(0));
        Assert.That(chart[Type("Ghost"), Type("Normal")], Is.EqualTo(0));
        // Listed after the 0xFE separator in the game's table.
        Assert.That(chart[Type("Normal"), Type("Ghost")], Is.EqualTo(0));
        Assert.That(chart[Type("Fighting"), Type("Ghost")], Is.EqualTo(0));
        Assert.That(chart[Type("Normal"), Type("Normal")], Is.EqualTo(10));
        Assert.That(chart[Type("Water"), Type("Fire")], Is.EqualTo(20));
        // 108 entries before the separator, 2 Ghost immunities after it.
        Assert.That(chart.Mult.Count(m => m != 10), Is.EqualTo(110));
    }

    [Test]
    public void LoadsEveryTypeChart()
    {
        Assert.That(T.TypeCharts.Select(c => c.Name),
            Is.EqualTo(new[] { "normal", "ice-se-on-bug", "inverse", "inverse-of-ice-se-on-bug" }));
        TypeChart normal = T.TypeCharts[0].Chart;
        Assert.That(normal.IsIgnorable(Type("Normal"), Type("Ghost")));
        Assert.That(normal.IsIgnorable(Type("Fighting"), Type("Ghost")));
        Assert.That(normal.Ignorable.Count(x => x), Is.EqualTo(2));

        TypeChart inverse = T.TypeCharts[T.TypeChartIndex("inverse")].Chart;
        Assert.That(inverse[Type("Electric"), Type("Ground")], Is.EqualTo(20));
        Assert.That(inverse[Type("Water"), Type("Fire")], Is.EqualTo(5));
        Assert.That(inverse[Type("Normal"), Type("Ghost")], Is.EqualTo(20));
        Assert.That(inverse.IsIgnorable(Type("Normal"), Type("Ghost")));
        // Immunities and resistances become weaknesses, and the reverse.
        for (int a = 0; a < GameTables.NumTypes; a++)
            for (int d = 0; d < GameTables.NumTypes; d++)
                Assert.That(inverse[a, d], Is.EqualTo(normal[a, d] switch { 0 or 5 => 20, 20 => 5, _ => 10 }),
                    $"{a} vs {d}");

        Assert.That(T.TypeCharts[T.TypeChartIndex("ice-se-on-bug")].Chart[Type("Ice"), Type("Bug")], Is.EqualTo(20));
        Assert.That(Assert.Throws<ArgumentException>(() => T.TypeChartIndex("sideways"))!.Message,
            Does.Contain("inverse"));
    }

    [Test]
    public void LooksThingsUpByName()
    {
        Assert.That(T.SpeciesByName("charizard")!.Id, Is.EqualTo(6));
        Assert.That(T.SpeciesByName("Nidoran-F")!.Id, Is.EqualTo(29));
        Assert.That(T.Moves[T.MoveIndex("earthquake")!.Value].Power, Is.EqualTo(100));
        Assert.That(T.Moves[T.MoveIndex("Solarbeam")!.Value].Name, Is.EqualTo("Solar Beam"));
        Assert.That(T.Moves[T.MoveIndex("Sand-Attack")!.Value].Name, Is.EqualTo("Sand Attack"));
        Assert.That(T.AbilityName(T.AbilityId("Lightningrod")!.Value), Is.EqualTo("Lightning Rod"));
        Assert.That(T.AbilityName(T.AbilityId("Levitate")!.Value), Is.EqualTo("Levitate"));
        Assert.That(T.ItemName(T.ItemId("focus sash")!.Value), Is.EqualTo("Focus Sash"));
        Assert.That(T.Balls[T.BallIndex("Poké")!.Value].Name, Is.EqualTo("Poké Ball"));
        Assert.That(T.Balls[T.BallIndex("Ultra Ball")!.Value].Name, Is.EqualTo("Ultra Ball"));
        Assert.That(T.Natures[T.NatureIndex("quiet")!.Value].Increased, Is.EqualTo("spA"));
        Assert.That(T.Moves, Has.Count.EqualTo(467));
        Assert.That(T.Species, Has.Count.EqualTo(494));
        Assert.That(T.MoveIndex("No Such Move"), Is.Null);
    }

    [Test]
    public void NormalizesNames()
    {
        Assert.That(Names.NormalizeSpecies("Nidoran♀"), Is.EqualTo("nidoran-f"));
        Assert.That(Names.NormalizeSpecies("Mr. Mime"), Is.EqualTo("mr-mime"));
        Assert.That(Names.NormalizeSpecies("Farfetch'd"), Is.EqualTo("farfetchd"));
        Assert.That(Names.NormalizeSpecies("Porygon-Z"), Is.EqualTo("porygon-z"));
        Assert.That(Names.NormalizeBall("Poké Ball"), Is.EqualTo("poke"));
        Assert.That(Names.NormalizeBall("Ultra"), Is.EqualTo("ultra"));
    }

    [Test]
    public void NumbersAndNamesForms()
    {
        Assert.That(Forms.FormNumber(Forms.Deoxys, "attack"), Is.EqualTo(1));
        Assert.That(Forms.FormName(Forms.Deoxys, 1), Is.EqualTo("Attack"));
        Assert.That(Forms.FormNumber(Forms.Wormadam, "Sandy"), Is.EqualTo(1));
        Assert.That(Forms.FormName(Forms.Unown, 27), Is.EqualTo("?"));
        Assert.That(Forms.FormNumber(Forms.Unown, "b"), Is.EqualTo(1));
        Assert.That(Forms.FormName(6, 1), Is.Null);
        Assert.That(Forms.FormName(Forms.Deoxys, 4), Is.Null);
        Assert.That(Forms.FormName(Forms.Deoxys, -1), Is.Null);
    }

    private static Nature Nature(string? increased, string? decreased) => new(0, "x", increased, decreased);

    [Test]
    public void CalculatesStats()
    {
        // Charizard, Quiet (+spA -spe), IV 31, EVs 136/120/0/252/0/0
        var baseStats = new BaseStats(78, 84, 78, 109, 85, 100);
        Assert.That(
            StatCalc.CalculateAll(baseStats, [136, 120, 0, 252, 0, 0], [31, 31, 31, 31, 31, 31], Nature("spA", "spe"), 100),
            Is.EqualTo(new ushort[] { 331, 234, 192, 348, 206, 212 }));
        // Shedinja's HP is always 1.
        Assert.That(StatCalc.CalculateStat(1, 252, 31, StatCalc.Hp, Nature(null, null), 100), Is.EqualTo(1));
        Assert.That(StatCalc.CalculateStat(100, 0, 0, StatCalc.Atk, Nature(null, null), 100), Is.EqualTo(205));
    }
}
