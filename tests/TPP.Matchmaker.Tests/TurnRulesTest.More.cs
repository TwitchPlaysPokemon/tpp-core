using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using TPP.Matchmaker.Data;
using TPP.Matchmaker.Sim;

namespace TPP.Matchmaker.Tests;

/// <summary>When a battle ends, what the AI thinks an attack can do, and more rules of single moves.</summary>
public partial class TurnRulesTest
{
    /// <summary>Plays a doubles turn in which everyone uses its first move at the given target.</summary>
    private static void PlayDoubles(ref Battle b, byte blue1, byte red1, byte blue2, byte red2)
    {
        Turn turn = Turn.None;
        for (int p = 0; p < 4; p++) turn.Acts[p] = 0;
        (turn.Tgts[0], turn.Tgts[1], turn.Tgts[2], turn.Tgts[3]) = (blue1, red1, blue2, red2);
        Mechanics.RunTurn(ref b, Golden.Sim, in turn, Chooser);
    }

    /// <summary>The share of battles in which <paramref name="happens"/>.</summary>
    private static double Share(int battles, Func<ulong, bool> happens) =>
        Enumerable.Range(0, battles).Count(i => happens((ulong)i)) / (double)battles;

    /// <summary>The value of the position for blue.</summary>
    private static int Value(Mon blue, Mon red)
    {
        Battle b = New(blue, red);
        return Policy.Eval(ref b, Golden.Sim, new EvalWeights());
    }

    private static Mon WithHp(Mon m, ushort hp)
    {
        m.Hp = hp;
        return m;
    }

    private static Mon WithStatus(Mon m, byte status)
    {
        (m.Status, m.StatusCtr) = (status, 5);
        return m;
    }

    // ---- the end of a battle ----

    [Test]
    public void TheBattleEndsWhenASideHasNoPokemonLeft()
    {
        Mon dying = WithStatus(WithHp(Make(300, ["Seismic Toss"]), 20), StatusCode.Psn);
        Battle b = New(dying, WithHp(Make(100, ["Splash"]), 50));
        Play(ref b, 0, 0);
        Assert.That((b.Outcome, b.At(0).Hp, b.Turn), Is.EqualTo((Outcome.Blue, (ushort)20, (byte)1)));
    }

    [Test]
    public void NobodyMovesOnceTheBattleIsOver()
    {
        Mon weak = WithHp(Make(200, ["Splash"]), 1);
        Battle b = New([Make(300, ["Surf"]), Make(100, ["Explosion"])], [weak, weak]).Doubles();
        PlayDoubles(ref b, 1, 0, 1, 0);
        Assert.That((b.Outcome, b.At(2).Alive()), Is.EqualTo((Outcome.Blue, true)));
    }

    [Test]
    public void TheEndOfATurnStopsOnceTheBattleIsOver()
    {
        // Hail comes before poison.
        Mon poisoned = WithStatus(WithHp(Make(300, ["Splash"], type: TypeId.Ice), 5), StatusCode.Psn);
        Battle b = New(poisoned, WithHp(Make(100, ["Splash"]), 5));
        (b.Weather, b.WeatherCtr) = (WeatherCode.Hail, 5);
        Play(ref b, 0, 0);
        Assert.That(b.Outcome, Is.EqualTo(Outcome.Blue));
    }

    // ---- what the AI expects of an attack ----

    [TestCase("Thunderbolt", "Volt Absorb")]
    [TestCase("Thunderbolt", "Motor Drive")]
    [TestCase("Surf", "Water Absorb")]
    [TestCase("Surf", "Dry Skin")]
    [TestCase("Flamethrower", "Flash Fire")]
    [TestCase("Hyper Voice", "Soundproof")]
    [TestCase("Tackle", "Wonder Guard")]
    [TestCase("Fissure", "Sturdy")]
    public void AnAttackTheAbilityStopsIsNoThreat(string move, string ability)
    {
        Mon blocker = Make(100, ["Splash"], ability);
        int harmless = Value(Make(100, ["Splash"]), blocker);
        Assert.That(Value(Make(100, [move]), blocker), Is.EqualTo(harmless));
        Assert.That(Value(Make(100, [move], "Mold Breaker"), blocker), Is.GreaterThan(harmless));
    }

    [TestCase("Seismic Toss")]
    [TestCase("Super Fang")]
    [TestCase("Dragon Rage")]
    [TestCase("Psywave")]
    [TestCase("Fissure")]
    public void AttacksWithoutPowerAreAThreat(string move)
    {
        Mon foe = Make(100, ["Splash"]);
        Assert.That(Value(Make(100, [move]), foe), Is.GreaterThan(Value(Make(100, ["Splash"]), foe)));
    }

    [Test]
    public void SeismicTossIsNoThreatToAGhost()
    {
        Mon ghost = Make(100, ["Splash"], type: TypeId.Ghost);
        Assert.That(Value(Make(100, ["Seismic Toss"]), ghost), Is.EqualTo(Value(Make(100, ["Splash"]), ghost)));
    }

    [TestCase("Double Kick", "Guts")]
    [TestCase("Bullet Seed", "Guts")]
    [TestCase("Bullet Seed", "Skill Link")]
    public void ExpectsTheRightNumberOfHits(string move, string ability)
    {
        Mon blue = Make(300, [move], ability);
        Battle b = New(blue, Sturdy(["Splash"]));
        ref readonly MoveRec rec = ref Golden.Sim.Moves[blue.Moves[0]];
        uint expected = Damage.ExpectedDamage(ref b, Golden.Sim, 0, 1, in rec, rec.Power, rec.Type);
        Assert.That(expected / Damages(move, ability), Is.EqualTo(1).Within(8).Percent);
    }

    // ---- secondary effects ----

    [TestCase("Overheat", Stage.SpA, -2)]
    [TestCase("Close Combat", Stage.Def, -1)]
    public void AnAttackLowersItsUsersStatsEvenIfItKnocksOut(string move, int stat, int stages)
    {
        for (ulong i = 0; i < 20; i++)
        {
            Battle b = New([Make(300, [move])], [WithHp(Make(100, ["Splash"]), 1), Make(100, ["Splash"])], i);
            Play(ref b, 0, 0);
            Assert.That(b.At(0).Stages[stat], Is.EqualTo(b.At(1).Alive() ? 0 : stages));
        }
    }

    // 95% accuracy × 10%. A frozen target that doesn't flinch has a 20% chance to thaw as it moves.
    [TestCase("Ice Fang", StatusCode.Frz, 0.078)]
    [TestCase("Fire Fang", StatusCode.Brn, 0.095)]
    [TestCase("Thunder Fang", StatusCode.Par, 0.095)]
    public void TheFangsHaveTwoSecondaryEffects(string move, byte status, double statusRate)
    {
        int flinches = 0, ill = 0, both = 0;
        const int battles = 4000;
        for (ulong i = 0; i < battles; i++)
        {
            Battle b = New(Make(300, [move]), Sturdy(["Splash"]), i);
            Play(ref b, 0, 0);
            bool flinched = (b.At(1).Volatile & Vol.Flinch) != 0, hasStatus = b.At(1).Status == status;
            if (flinched) flinches++;
            if (hasStatus) ill++;
            if (flinched && hasStatus) both++;
        }
        Assert.That(flinches / (double)battles, Is.EqualTo(0.095).Within(0.016));
        Assert.That(ill / (double)battles, Is.EqualTo(statusRate).Within(0.016));
        Assert.That(both, Is.InRange(1, battles * 0.025), "independent of each other");
    }

    [Test]
    public void BoneClubCanMakeItsTargetFlinch() =>
        Assert.That(Share(1000, i =>
        {
            Battle b = New(Make(300, ["Bone Club"]), Sturdy(["Splash"]), i);
            Play(ref b, 0, 0);
            return (b.At(1).Volatile & Vol.Flinch) != 0;
        }), Is.InRange(0.05, 0.13));

    /// <summary>The statuses seen in many battles after one turn.</summary>
    private static HashSet<byte> Statuses(Mon blue, Mon red, int pos)
    {
        var seen = new HashSet<byte>();
        for (ulong i = 0; i < 600; i++)
        {
            Battle b = New(blue, red, i);
            Play(ref b, 0, 0);
            seen.Add(b.At(pos).Status);
        }
        return seen;
    }

    [Test]
    public void TriAttackBurnsFreezesOrParalyses() =>
        Assert.That(Statuses(Make(300, ["Tri Attack"]), Sturdy(["Splash"]), 1),
            Is.EquivalentTo(new[] { StatusCode.None, StatusCode.Brn, StatusCode.Frz, StatusCode.Par }));

    [Test]
    public void EffectSporePoisonsParalysesOrPutsToSleep() =>
        Assert.That(Statuses(Make(300, ["Tackle"]), Sturdy(["Splash"], "Effect Spore"), 0),
            Is.EquivalentTo(new[] { StatusCode.None, StatusCode.Psn, StatusCode.Par, StatusCode.Slp }));

    // ---- single moves ----

    [TestCase(100, 100, 0.3)]
    [TestCase(100, 70, 0.6)]
    [TestCase(100, 5, 1)]
    [TestCase(70, 100, 0)]
    public void OneHitKosDependOnTheLevels(int level, int foeLevel, double chance)
    {
        Mon blue = Make(300, ["Fissure"]), red = Make(100, ["Splash"]);
        (blue.Level, red.Level) = ((byte)level, (byte)foeLevel);
        Assert.That(Share(800, i =>
        {
            Battle b = New(blue, red, i);
            Play(ref b, 0, 0);
            return !b.At(1).Alive();
        }), Is.EqualTo(chance).Within(0.05));
    }

    [TestCase(50, true)]
    [TestCase(400, false)]
    public void FakeOutIsNoFasterThanQuickAttack(int speed, bool isHit)
    {
        Battle b = New(Make(speed, ["Fake Out"]), Make(300, ["Quick Attack"]));
        b.At(0).Volatile |= Vol.FirstTurn;
        Play(ref b, 0, 0);
        Assert.That(Lost(ref b, 0) > 0, Is.EqualTo(isHit));
    }

    [TestCase("Protect", true)]
    [TestCase("Splash", false)]
    public void FeintHitsOnlyAPokemonThatProtectsItself(string foeMove, bool hits)
    {
        Battle b = New(Make(300, ["Feint"]), Make(100, [foeMove]));
        Play(ref b, 0, 0);
        Assert.That(Lost(ref b, 1) > 0, Is.EqualTo(hits));
    }

    [Test]
    public void FeintLiftsTheProtection()
    {
        Battle b = New([Make(300, ["Feint"]), Make(200, ["Seismic Toss"])],
            [Sturdy(["Protect"]), Sturdy(["Splash"])]).Doubles();
        PlayDoubles(ref b, 1, 0, 1, 0);
        Assert.That(Lost(ref b, 1), Is.GreaterThan(100));
    }

    [Test]
    public void FalseSwipeLeavesOneHp()
    {
        Battle b = New(Make(300, ["False Swipe"]), WithHp(Make(100, ["Splash"]), 5));
        Play(ref b, 0, 0);
        Assert.That(b.At(1).Hp, Is.EqualTo(1));
        Play(ref b, 0, 0);
        Assert.That(b.At(1).Hp, Is.EqualTo(1));
    }

    [Test]
    public void RageBuildsWhileItsUserIsHit()
    {
        Battle b = New(Make(300, ["Rage", "Splash"]), Make(100, ["Seismic Toss", "Splash"]));
        Play(ref b, 0, 0);
        Assert.That(b.At(0).Stages[Stage.Atk], Is.EqualTo(1));
        Play(ref b, 0, 1);
        Assert.That(b.At(0).Stages[Stage.Atk], Is.EqualTo(1), "not hit");
        Play(ref b, 1, 0);
        Assert.That(b.At(0).Stages[Stage.Atk], Is.EqualTo(1), "used another move");
    }

    [Test]
    public void SkullBashRaisesDefenseAsItCharges()
    {
        Battle b = New(Make(300, ["Skull Bash"]), Sturdy(["Splash"]));
        Play(ref b, 0, 0);
        Assert.That((b.At(0).Stages[Stage.Def], Lost(ref b, 1)), Is.EqualTo(((sbyte)1, 0)));
        Play(ref b, 0, 0);
        Assert.That(b.At(0).Stages[Stage.Def], Is.EqualTo(1));
    }

    /// <summary>The average damage of blue's last move, after the moves given before it.</summary>
    private static double After(string[] moves, Mon red, byte redFirst = 0)
    {
        double[] hits = Enumerable.Range(0, 500).Select(i =>
        {
            Battle b = New(Make(50, moves), red, (ulong)i);
            for (int k = 0; k < moves.Length; k++)
            {
                int before = Lost(ref b, 1);
                Play(ref b, (byte)k, k == 0 ? redFirst : (byte)(red.NMoves - 1));
                if (k == moves.Length - 1) return (double)(Lost(ref b, 1) - before);
            }
            return 0;
        }).Where(d => d > 0).ToArray();
        return hits.Average();
    }

    [Test]
    public void ChargeDoublesTheNextElectricMove()
    {
        Mon foe = Sturdy(["Splash"]);
        double plain = After(["Splash", "Shock Wave"], foe);
        Assert.That(After(["Charge", "Shock Wave"], foe) / plain, Is.EqualTo(2).Within(5).Percent);
        Assert.That(After(["Charge", "Splash", "Shock Wave"], foe) / plain, Is.EqualTo(1).Within(5).Percent);
    }

    [Test]
    public void StompDoublesOnAMinimizedTarget()
    {
        double minimized = After(["Splash", "Stomp"], Sturdy(["Minimize", "Splash"]));
        double evasive = After(["Splash", "Stomp"], Sturdy(["Double Team", "Splash"]));
        Assert.That(minimized / evasive, Is.EqualTo(2).Within(5).Percent);
    }

    [TestCase("Gust", 2)]
    [TestCase("Twister", 2)]
    [TestCase("Thunder", 1)]
    public void SomeMovesDoubleOnAFlyingTarget(string move, double factor)
    {
        Mon up = Sturdy(["Fly"]), down = Sturdy(["Splash"]);
        (up.Stats[Stage.Spe], down.Stats[Stage.Spe]) = (400, 400);
        Assert.That(After([move], up) / After([move], down), Is.EqualTo(factor).Within(6).Percent);
    }

    [Test]
    public void PsywaveDoesHalfToOneAndAHalfTimesTheLevel()
    {
        var seen = new HashSet<int>();
        for (ulong i = 0; i < 400; i++)
        {
            Battle b = New(Make(300, ["Psywave"]), Sturdy(["Splash"]), i);
            Play(ref b, 0, 0);
            if (Lost(ref b, 1) > 0) seen.Add(Lost(ref b, 1));
        }
        Assert.That(seen.Order(), Is.EqualTo(Enumerable.Range(5, 11).Select(x => 10 * x)));
    }

    [TestCase("Encore", 3, 7)]
    [TestCase("Disable", 3, 6)]
    public void EncoreAndDisableLastARandomTime(string move, int fewest, int most)
    {
        var left = new HashSet<int>();
        for (ulong i = 0; i < 300; i++)
        {
            Battle b = New(Make(50, [move]), Make(100, ["Splash"]), i);
            Play(ref b, 0, 0);
            int ctr = move == "Encore" ? b.At(1).EncoreCtr : b.At(1).DisableCtr;
            if (ctr > 0) left.Add(ctr);
        }
        Assert.That(left.Order(), Is.EqualTo(Enumerable.Range(fewest, most - fewest + 1)), "after the first turn");
    }

    [Test]
    public void ViceGripMakesContact()
    {
        Battle b = New(Make(300, ["Vice Grip"]), Sturdy(["Splash"], "Rough Skin"));
        Play(ref b, 0, 0);
        Assert.That(Lost(ref b, 0), Is.EqualTo(50));
    }

    // ---- items and abilities ----

    [TestCase("Knock Off", 2)]
    [TestCase("Splash", 1)]
    public void AChoiceItemLocksOnlyWhileItIsHeld(string foeMove, int choices)
    {
        Battle b = New(Make(300, ["Splash", "Tackle"], item: "Choice Band"), Make(100, [foeMove]));
        Play(ref b, 0, 0);
        Assert.That(Legal(ref b), Has.Length.EqualTo(choices));
    }

    [Test]
    public void TrickCannotTakeArceusPlate()
    {
        for (ulong i = 0; i < 10; i++)
        {
            Battle b = New(Make(300, ["Trick"], item: "Choice Band"),
                Make(100, ["Splash"], "Multitype", "Flame Plate"), i);
            Play(ref b, 0, 0);
            Assert.That(b.At(1).Item, Is.EqualTo(ItemId("Flame Plate")));
        }
    }

    [TestCase("Dream Eater", true)]
    [TestCase("Giga Drain", false)]
    public void LiquidOozeSparesDreamEater(string move, bool heals)
    {
        Mon asleep = WithStatus(Sturdy(["Splash"], "Liquid Ooze"), StatusCode.Slp);
        Battle b = New(WithHp(Make(300, [move]), 200), asleep);
        Play(ref b, 0, 0);
        Assert.That(b.At(0).Hp, heals ? Is.GreaterThan(200) : Is.LessThan(200));
    }

    [TestCase("Tackle", 1, 1)]
    [TestCase("Tackle", 3, 2)]
    [TestCase("Surf", 1, 2)]
    public void PressureCostsPpOnlyWhenItsPokemonIsATarget(string move, byte target, int cost)
    {
        Battle b = New([Make(300, [move]), Make(300, ["Splash"])],
            [Sturdy(["Splash"]), Sturdy(["Splash"], "Pressure")]).Doubles();
        byte pp = b.At(0).Pp[0];
        PlayDoubles(ref b, target, 0, 1, 0);
        Assert.That(pp - b.At(0).Pp[0], Is.EqualTo(cost));
    }

    [Test]
    public void UnburdenEndsWhenItsPokemonSwitchesOut()
    {
        Mon mon = WithHp(Make(100, ["Splash"], "Unburden", "Sitrus Berry"), 150);
        Battle b = New([mon, Make(100, ["Splash"])], [Make(50, ["Splash"])]);
        Play(ref b, 0, 0);
        Assert.That(Mechanics.EffectiveSpeed(ref b, Golden.Sim, 0), Is.EqualTo(200));
        Play(ref b, SwitchTo(1), 0);
        Play(ref b, SwitchTo(0), 0);
        Assert.That(Mechanics.EffectiveSpeed(ref b, Golden.Sim, 0), Is.EqualTo(100));
    }

    [Test]
    public void UnburdenWorksAgainForAnItemWonBack()
    {
        // The berry was eaten before; Recycle brings it back and it is eaten again at once.
        Mon mon = WithHp(Make(100, ["Recycle"], "Unburden", "Sitrus Berry"), 100);
        mon.ItemConsumed = 1;
        Battle b = New([Make(100, ["Splash"]), mon], [Make(50, ["Splash"])]);
        b.Sides[0].Recycled[0] = mon.Item;
        Play(ref b, SwitchTo(1), 0);
        Assert.That(Mechanics.EffectiveSpeed(ref b, Golden.Sim, 0), Is.EqualTo(100));
        Play(ref b, 0, 0);
        Assert.That((b.At(0).Hp > 100, b.At(0).HasItem()), Is.EqualTo((true, false)), "ate it");
        Assert.That(Mechanics.EffectiveSpeed(ref b, Golden.Sim, 0), Is.EqualTo(200));
    }
}
