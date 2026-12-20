using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using TPP.Matchmaker.Sim;

namespace TPP.Matchmaker.Tests;

/// <summary>
/// Gen 4 rules that play out over several turns, checked on plain Pokémon built for the purpose: 400 HP,
/// 200 in every stat but Speed.
/// </summary>
public partial class TurnRulesTest
{
    private const byte Idle = Act.None;
    private static readonly EvalChooser Chooser = new(new EvalWeights());

    private static ushort AbilityId(string name) => (ushort)Golden.Tables.AbilityId(name)!.Value;
    private static ushort ItemId(string name) => (ushort)Golden.Tables.ItemId(name)!.Value;

    /// <summary>A Snorlax-like Pokémon of one type.</summary>
    private static Mon Make(int speed, string[] moves, string ability = "Guts", string? item = null,
        byte type = TypeId.Normal, byte gender = 1)
    {
        var m = new Mon
        {
            ChoiceLock = 0xFF,
            Species = 143,
            MaxHp = 400,
            Hp = 400,
            Level = 100,
            Gender = gender,
            Ability = AbilityId(ability),
            Item = item == null ? (ushort)0 : ItemId(item),
            NMoves = (byte)moves.Length,
            BaseAtk = 100,
            BaseDef = 100,
        };
        for (int i = 0; i < 4; i++) m.Stats[i] = 200;
        m.Stats[Stage.Spe] = (ushort)speed;
        m.Types[0] = type;
        m.Types[1] = TypeId.None;
        for (int i = 0; i < moves.Length; i++)
        {
            int move = Golden.Tables.MoveIndex(moves[i])!.Value;
            m.Moves[i] = (ushort)move;
            m.MovePower[i] = Golden.Sim.Moves[move].Power;
            m.MoveType[i] = Golden.Sim.Moves[move].Type;
            m.Pp[i] = Golden.Sim.Moves[move].Pp;
        }
        return m;
    }

    private static Battle New(Mon[] blue, Mon[] red, ulong index = 0)
    {
        Side b = Side.Build(blue), r = Side.Build(red);
        return Battle.New(in b, in r, 99, index);
    }

    private static Battle New(Mon blue, Mon red, ulong index = 0) => New([blue], [red], index);

    private static void Play(ref Battle b, byte blue, byte red)
    {
        Turn turn = Turn.Singles(blue, red);
        Mechanics.RunTurn(ref b, Golden.Sim, in turn, Chooser);
    }

    private static byte SwitchTo(int member) => (byte)(Act.SwitchBase + member);

    // ---- sleep ----

    /// <summary>The turns red loses to sleep when blue puts it to sleep before it moves.</summary>
    private static int TurnsLost(string ability, ulong index)
    {
        Battle b = New(Make(300, ["Spore"]), Make(100, ["Seismic Toss"], ability), index);
        for (int lost = 0; ; lost++)
        {
            ushort hp = b.At(0).Hp;
            Play(ref b, lost == 0 ? (byte)0 : Idle, 0);
            if (b.At(0).Hp < hp) return lost;
        }
    }

    [TestCase("Guts", new[] { 1, 2, 3, 4 })]
    [TestCase("Early Bird", new[] { 0, 1, 2 })]
    public void SleepCostsOneToFourTurns(string ability, int[] expected)
    {
        IEnumerable<int> lost = Enumerable.Range(0, 200).Select(i => TurnsLost(ability, (ulong)i));
        Assert.That(lost.Distinct().Order(), Is.EqualTo(expected));
    }

    [TestCase(null, 2)]
    [TestCase("Chesto Berry", 0)]
    [TestCase("Lum Berry", 0)]
    public void RestCostsTwoTurnsUnlessABerryWakesTheUser(string? item, int expected)
    {
        Battle b = New(Make(300, ["Rest", "Seismic Toss"], item: item), Make(100, ["Splash"]));
        b.At(0).Hp = 100;
        Play(ref b, 0, Idle);
        Assert.That(b.At(0).Hp, Is.EqualTo(400));
        int lost = 0;
        for (; b.At(1).Hp == 400; lost++) Play(ref b, 1, Idle);
        Assert.That(lost - 1, Is.EqualTo(expected));
    }

    private static Battle Asleep(string[] moves, byte turns, Mon red, ulong index = 0)
    {
        Battle b = New(Make(100, moves), red, index);
        b.At(0).Status = StatusCode.Slp;
        b.At(0).StatusCtr = turns;
        return b;
    }

    [Test]
    public void MovesCalledBySleepTalkCanMiss()
    {
        int hits = 0;
        for (ulong i = 0; i < 400; i++)
        {
            Battle b = Asleep(["Sleep Talk", "Dynamic Punch"], 4, Make(300, ["Splash"]), i);
            Play(ref b, 0, Idle);
            if (b.At(1).Hp < 400) hits++;
        }
        Assert.That(hits, Is.InRange(150, 250), "Dynamic Punch is 50% accurate");
    }

    [Test]
    public void ProtectStopsMovesCalledBySleepTalk()
    {
        Battle b = Asleep(["Sleep Talk", "Seismic Toss"], 4, Make(300, ["Protect"]));
        Play(ref b, 0, 0);
        Assert.That(b.At(1).Hp, Is.EqualTo(400));
        Play(ref b, 0, Idle);
        Assert.That(b.At(1).Hp, Is.EqualTo(300));
    }

    [TestCase("Sleep Talk")]
    [TestCase("Snore")]
    public void SleepMovesWorkOnlyWhileAsleep(string move)
    {
        Mon red = Make(300, ["Splash"], "Inner Focus");
        Battle b = Asleep([move, "Seismic Toss"], 3, red);
        Play(ref b, 0, Idle);
        Assert.That(b.At(1).Hp, Is.LessThan(400), "asleep");
        Battle waking = Asleep([move, "Seismic Toss"], 1, red);
        Play(ref waking, 0, Idle);
        Assert.That(waking.At(0).Status, Is.EqualTo(StatusCode.None));
        Assert.That(waking.At(1).Hp, Is.EqualTo(400), "woke up this turn");
    }

    [Test]
    public void SleepTalkDoesNotCallRestOrFocusPunch()
    {
        for (ulong i = 0; i < 30; i++)
        {
            Battle b = Asleep(["Sleep Talk", "Rest", "Focus Punch"], 4, Make(300, ["Splash"]), i);
            b.At(0).Hp = 100;
            Play(ref b, 0, Idle);
            Assert.That(b.At(0).Hp, Is.EqualTo(100), "Rest fails while asleep");
            Assert.That(b.At(1).Hp, Is.EqualTo(400));
        }
    }

    // ---- Protect, Destiny Bond, two-turn moves, Fake Out ----

    private static int Blocked(int protectsBefore, int otherMovesBetween)
    {
        int blocked = 0;
        for (ulong i = 0; i < 400; i++)
        {
            Battle b = New(Make(300, ["Protect", "Splash"]), Make(100, ["Seismic Toss"]), i);
            for (int k = 0; k < protectsBefore; k++) Play(ref b, 0, Idle);
            for (int k = 0; k < otherMovesBetween; k++) Play(ref b, 1, Idle);
            ushort hp = b.At(0).Hp;
            Play(ref b, 0, 0);
            if (b.At(0).Hp == hp) blocked++;
        }
        return blocked;
    }

    [Test]
    public void ProtectWeakensOnlyWhenUsedInARow()
    {
        Assert.That(Blocked(0, 0), Is.EqualTo(400));
        Assert.That(Blocked(1, 1), Is.EqualTo(400), "another move in between");
        Assert.That(Blocked(1, 0), Is.InRange(150, 250), "half the time the second time in a row");
    }

    [Test]
    public void ProtectLooksUsableAgainToTheLookahead()
    {
        Battle b = New(Make(300, ["Protect", "Splash"]), Make(100, ["Seismic Toss"]));
        Play(ref b, 0, Idle);
        Play(ref b, 1, Idle);
        b.Mode = Mode.Expected;
        Play(ref b, 0, 0);
        Assert.That(b.At(0).Hp, Is.EqualTo(400));
    }

    [Test]
    public void DestinyBondLastsUntilItsUserMovesAgain()
    {
        Battle b = New(Make(100, ["Destiny Bond", "Splash"]), Make(300, ["Seismic Toss"]));
        b.At(0).Hp = 150;
        Play(ref b, 0, 0);
        Battle later = b;
        Play(ref b, 0, 0);
        Assert.That((b.At(0).Alive(), b.At(1).Alive()), Is.EqualTo((false, false)), "taken down before it moved again");
        Play(ref later, 1, Idle);
        Play(ref later, 1, 0);
        Assert.That((later.At(0).Alive(), later.At(1).Alive()), Is.EqualTo((false, true)), "it had moved on");
    }

    [Test]
    public void ATwoTurnMoveCostsOnePp()
    {
        Battle b = New(Make(300, ["Dig"]), Make(100, ["Splash"]));
        byte pp = b.At(0).Pp[0];
        Play(ref b, 0, Idle);
        Play(ref b, 0, Idle);
        Assert.That(b.At(1).Hp, Is.LessThan(400), "it hit");
        Assert.That(b.At(0).Pp[0], Is.EqualTo(pp - 1));
    }

    [Test]
    public void TormentDoesNotKeepAPokemonInTheAir()
    {
        Battle b = New(Make(300, ["Dig", "Splash"]), Make(100, ["Torment"]));
        b.At(0).Vol2 |= Vol2.Torment;
        Play(ref b, 0, Idle);
        Assert.That(b.At(0).Volatile & Vol.SemiInvuln, Is.Not.EqualTo(0u));
        Play(ref b, 0, Idle);
        Assert.That(b.At(0).Volatile & (Vol.SemiInvuln | Vol.Charging), Is.EqualTo(0u));
        Assert.That(b.At(1).Hp, Is.LessThan(400));
    }

    [Test]
    public void AStoppedTwoTurnMoveIsOver()
    {
        Battle b = New(Make(300, ["Dig"]), Make(100, ["Splash"]));
        Play(ref b, 0, Idle);
        b.At(0).Status = StatusCode.Slp;
        b.At(0).StatusCtr = 4;
        Play(ref b, 0, Idle);
        Assert.That(b.At(0).Volatile & (Vol.SemiInvuln | Vol.Charging), Is.EqualTo(0u));
    }

    private static Battle SwitchedIntoFakeOut(string? item = null)
    {
        Battle b = New([Make(200, ["Splash"]), Make(200, ["Fake Out", "Seismic Toss"], item: item)],
            [Make(100, ["Splash"])]);
        Play(ref b, SwitchTo(1), Idle);
        return b;
    }

    private static byte[] Legal(ref Battle b)
    {
        (U8X9 acts, int n) = Policy.LegalActions(ref b, Golden.Sim, 0);
        return Enumerable.Range(0, n).Select(i => acts[i]).ToArray();
    }

    [Test]
    public void FakeOutWorksOnTheFirstMoveAfterSwitchingIn()
    {
        Battle b = SwitchedIntoFakeOut();
        Assert.That(Legal(ref b), Does.Contain((byte)0));
        Play(ref b, 0, Idle);
        ushort hp = b.At(1).Hp;
        Assert.That(hp, Is.LessThan(400));
        Assert.That(Legal(ref b), Does.Not.Contain((byte)0));
        Play(ref b, 0, Idle);
        Assert.That(b.At(1).Hp, Is.EqualTo(hp), "it fails the second time");
    }

    [Test]
    public void APokemonLockedIntoFakeOutDoesNotStruggle()
    {
        Battle b = SwitchedIntoFakeOut("Choice Band");
        Play(ref b, 0, Idle);
        Assert.That(Legal(ref b), Is.EqualTo(new[] { (byte)0, SwitchTo(0) }));
        byte pp = b.At(0).Pp[0];
        Play(ref b, 0, Idle);
        Assert.That(b.At(0).Pp[0], Is.EqualTo(pp - 1), "failing still costs PP");
    }

    // ---- holds that end with their user ----

    [TestCase("Attract")]
    [TestCase("Mean Look")]
    [TestCase("Wrap")]
    public void AHoldEndsWhenItsUserLeavesOrFaints(string move)
    {
        for (ulong i = 0; i < 20; i++)
        {
            Battle b = New([Make(300, [move]), Make(300, ["Splash"])],
                [Make(100, ["Splash"], gender: 2), Make(100, ["Splash"])], i);
            Play(ref b, 0, Idle);
            if (!Held(ref b)) continue; // Wrap missed
            Battle faints = b;
            Play(ref b, SwitchTo(1), Idle);
            Assert.That(Held(ref b), Is.False, "it left");
            faints.At(0).Hp = 0;
            Play(ref faints, Idle, Idle);
            Assert.That(Held(ref faints), Is.False, "it fainted");
            return;
        }
        Assert.Fail($"{move} never worked");

        static bool Held(ref Battle b) =>
            (b.At(1).Volatile & Vol.Attract) != 0 || !Mechanics.CanSwitch(ref b, Golden.Sim, 1);
    }

    [Test]
    public void InDoublesOnlyTheHoldersOwnHoldEnds()
    {
        Side blue = Side.Build([Make(300, ["Mean Look"]), Make(300, ["Splash"]), Make(300, ["Splash"])]);
        Side red = Side.Build([Make(100, ["Splash"]), Make(100, ["Splash"]), Make(100, ["Splash"])]);
        Battle b = Battle.New(in blue, in red, 1, 0).Doubles();
        Turn look = Turn.None;
        (look.Acts[0], look.Tgts[0]) = (0, 1);
        Mechanics.RunTurn(ref b, Golden.Sim, in look, Chooser);
        Battle partnerLeaves = b;
        Mechanics.DoSwitch(ref partnerLeaves, Golden.Sim, 2, 2);
        Assert.That(Mechanics.CanSwitch(ref partnerLeaves, Golden.Sim, 1), Is.False);
        Mechanics.DoSwitch(ref b, Golden.Sim, 0, 2);
        Assert.That(Mechanics.CanSwitch(ref b, Golden.Sim, 1), Is.True);
    }

    [Test]
    public void MeanLookOutlastsBatonPass()
    {
        Battle b = New([Make(300, ["Mean Look", "Baton Pass"]), Make(300, ["Splash"])],
            [Make(100, ["Splash"]), Make(100, ["Splash"])]);
        Play(ref b, 0, Idle);
        Play(ref b, 1, Idle);
        Assert.That(b.Sides[0].Active[0], Is.EqualTo(1));
        Assert.That(Mechanics.CanSwitch(ref b, Golden.Sim, 1), Is.False);
    }

    [Test]
    public void BatonPassedStagesAddToEntryAbilities()
    {
        Battle b = New([Make(300, ["Baton Pass"]), Make(300, ["Splash"], "Download")], [Make(100, ["Splash"])]);
        b.At(0).Stages[Stage.SpA] = 2;
        Play(ref b, 0, Idle);
        Assert.That(b.At(0).Stages[Stage.SpA], Is.EqualTo(3));
    }

    // ---- Substitute ----

    private static Battle BehindASubstitute(Mon blue, Mon red, ulong index = 0)
    {
        Battle b = New(blue, red, index);
        b.At(0).Volatile |= Vol.Substitute;
        b.At(0).SubHp = 100;
        return b;
    }

    [Test]
    public void FocusPunchWorksWhenASubstituteTookTheHit()
    {
        Battle b = BehindASubstitute(Make(100, ["Focus Punch"]), Make(300, ["Tackle", "Seismic Toss"]));
        Battle broken = b, exposed = New(b.At(0), b.At(1));
        exposed.At(0).Volatile = 0;
        Play(ref b, 0, 0);
        Assert.That(b.At(1).Hp, Is.LessThan(400));
        Play(ref broken, 0, 1);
        Assert.That(broken.At(0).Volatile & Vol.Substitute, Is.EqualTo(0u));
        Assert.That(broken.At(1).Hp, Is.LessThan(400), "even if it broke");
        Play(ref exposed, 0, 1);
        Assert.That(exposed.At(1).Hp, Is.EqualTo(400), "a hit on the user still stops it");
    }

    [TestCase("Rough Skin")]
    [TestCase("Static")]
    public void ContactAbilitiesNeedContact(string ability)
    {
        int behind = 0, exposed = 0;
        for (ulong i = 0; i < 100; i++)
        {
            Battle b = New(Make(100, ["Splash"], ability), Make(300, ["Tackle"]), i);
            Battle sub = b;
            sub.At(0).Volatile |= Vol.Substitute;
            sub.At(0).SubHp = 200;
            Play(ref b, Idle, 0);
            Play(ref sub, Idle, 0);
            if (Touched(ref b)) exposed++;
            if (Touched(ref sub)) behind++;
        }
        Assert.That(exposed, Is.GreaterThan(10));
        Assert.That(behind, Is.EqualTo(0));

        static bool Touched(ref Battle b) => b.At(1).Hp < 400 || b.At(1).Status != StatusCode.None;
    }

    // ---- Rapid Spin, Pecha Berry, Safeguard, infatuation ----

    [Test]
    public void RapidSpinIsStoppedLikeAnyAttack()
    {
        Battle b = New(Make(100, ["Rapid Spin"]), Make(300, ["Protect", "Splash"]));
        b.Sides[0].Spikes = 1;
        Battle air = b, hit = b;
        Play(ref b, 0, 0);
        Assert.That((b.At(1).Hp, b.Sides[0].Spikes), Is.EqualTo(((ushort)400, (byte)1)), "Protect");
        air.At(1).Volatile |= Vol.InAir | Vol.Charging;
        Play(ref air, 0, Idle);
        Assert.That((air.At(1).Hp, air.Sides[0].Spikes), Is.EqualTo(((ushort)400, (byte)1)), "in the air");
        Play(ref hit, 0, 1);
        Assert.That(hit.At(1).Hp, Is.LessThan(400));
        Assert.That(hit.Sides[0].Spikes, Is.EqualTo(0));
    }

    [Test]
    public void PechaBerryCuresToxic()
    {
        for (ulong i = 0; i < 20; i++)
        {
            Battle b = New(Make(100, ["Splash"], item: "Pecha Berry"), Make(300, ["Toxic"]), i);
            Play(ref b, Idle, 0);
            Assert.That(b.At(0).Status, Is.EqualTo(StatusCode.None));
            if (b.At(0).ItemConsumed == 1) return;
        }
        Assert.Fail("Toxic never hit");
    }

    [Test]
    public void LumBerryCuresConfusion()
    {
        Battle b = New(Make(100, ["Splash"], item: "Lum Berry"), Make(300, ["Confuse Ray"]));
        Play(ref b, Idle, 0);
        Assert.That(b.At(0).Volatile & Vol.Confused, Is.EqualTo(0u));
        Assert.That(b.At(0).ItemConsumed, Is.EqualTo(1));
    }

    [TestCase(0, true)]
    [TestCase(3, false)]
    public void SafeguardStopsConfusion(int safeguard, bool confused)
    {
        Battle b = New(Make(100, ["Splash"]), Make(300, ["Confuse Ray"]));
        b.Sides[0].Safeguard = (byte)safeguard;
        Play(ref b, Idle, 0);
        Assert.That((b.At(0).Volatile & Vol.Confused) != 0, Is.EqualTo(confused));
    }

    [Test]
    public void TheLookaheadLetsAnInfatuatedPokemonAct()
    {
        Battle b = New(Make(300, ["Seismic Toss"]), Make(100, ["Splash"], gender: 2));
        b.At(0).Volatile |= Vol.Attract;
        b.Mode = Mode.Expected;
        Play(ref b, 0, Idle);
        Assert.That(b.At(1).Hp, Is.EqualTo(300));
    }

    // ---- Pursuit ----

    /// <summary>The damage Pursuit does to blue's lead when it leaves, or stays (<paramref name="act"/>).</summary>
    private static int PursuitDamage(byte act, ulong index, int evasion = 0)
    {
        Battle b = New([Make(300, ["Splash"]), Make(300, ["Splash"])], [Make(100, ["Pursuit"])], index);
        b.At(0).Stages[Stage.Eva] = (sbyte)evasion;
        Play(ref b, act, 0);
        Assert.That(b.Sides[0].Mons[1].Hp, Is.EqualTo(400), "only the one that left is hit");
        Assert.That(b.At(1).Pp[0], Is.EqualTo(Golden.Sim.Moves[b.At(1).Moves[0]].Pp - 1), "used once");
        return 400 - b.Sides[0].Mons[0].Hp;
    }

    [Test]
    public void PursuitHitsASwitchingPokemonTwiceAsHard()
    {
        double stays = Enumerable.Range(0, 300).Average(i => PursuitDamage(0, (ulong)i));
        double leaves = Enumerable.Range(0, 300).Average(i => PursuitDamage(SwitchTo(1), (ulong)i));
        Assert.That(stays, Is.GreaterThan(10));
        Assert.That(leaves / stays, Is.InRange(1.8, 2.1));
    }

    [Test]
    public void PursuitCannotMissASwitchingPokemon()
    {
        Assert.That(Enumerable.Range(0, 100).Count(i => PursuitDamage(0, (ulong)i, 6) == 0), Is.GreaterThan(30));
        Assert.That(Enumerable.Range(0, 100).Count(i => PursuitDamage(SwitchTo(1), (ulong)i, 6) == 0), Is.Zero);
    }

    [Test]
    public void AnotherMoveHitsThePokemonComingIn()
    {
        Battle b = New([Make(300, ["Splash"]), Make(300, ["Splash"])], [Make(100, ["Tackle", "Pursuit"])]);
        Play(ref b, SwitchTo(1), 0);
        Assert.That(b.Sides[0].Mons[0].Hp, Is.EqualTo(400));
        Assert.That(b.Sides[0].Mons[1].Hp, Is.LessThan(400));
    }

    [Test]
    public void TheChosenPokemonComesInIfPursuitKnocksOutTheLeaver()
    {
        Battle b = New([Make(300, ["Splash"]), Make(300, ["Splash"]), Make(300, ["Splash"])], [Make(100, ["Pursuit"])]);
        b.At(0).Hp = 1;
        Play(ref b, SwitchTo(2), 0);
        Assert.That(b.Sides[0].Mons[0].Alive(), Is.False);
        Assert.That((b.Sides[0].Active[0], b.At(0).Hp), Is.EqualTo(((byte)2, (ushort)400)));
        Assert.That(b.Sides[1].Kos, Is.EqualTo(1));
    }

    [Test]
    public void ASleepingPokemonDoesNotPursue()
    {
        Battle b = New([Make(300, ["Splash"]), Make(300, ["Splash"])], [Make(100, ["Pursuit"])]);
        b.At(1).Status = StatusCode.Slp;
        b.At(1).StatusCtr = 4;
        Play(ref b, SwitchTo(1), 0);
        Assert.That((b.Sides[0].Mons[0].Hp, b.Sides[0].Mons[1].Hp), Is.EqualTo(((ushort)400, (ushort)400)));
        Assert.That(b.At(1).StatusCtr, Is.EqualTo(3), "it lost one turn, not two");
    }

    [TestCase(300, true)]
    [TestCase(50, false)]
    public void PursuitCatchesAUTurnUserOnlyIfItHasNotMovedYet(int speed, bool caught)
    {
        Battle b = New([Make(speed, ["U-turn"]), Make(300, ["Splash"])], [Make(100, ["Pursuit"])]);
        Battle normal = New([Make(speed, ["Splash"]), Make(300, ["Splash"])], [Make(100, ["Pursuit"])]);
        b.At(1).Hp = b.At(1).MaxHp = 2000;
        Play(ref b, 0, 0);
        Play(ref normal, 0, 0);
        Assert.That(b.At(1).Hp, Is.LessThan(2000), "U-turn hit");
        Assert.That(b.Sides[0].Active[0], Is.EqualTo(1));
        Assert.That(b.Sides[0].Mons[1].Hp, Is.EqualTo(400));
        // 1.5 tells double power from a lucky roll (0.85 to 1) without a critical hit.
        double ratio = (400.0 - b.Sides[0].Mons[0].Hp) / (400 - normal.At(0).Hp);
        Assert.That(ratio > 1.5, Is.EqualTo(caught), $"ratio {ratio}");
    }

    [Test]
    public void AUTurnUserKnockedOutByPursuitDoesNotSwitch()
    {
        Battle b = New([Make(300, ["U-turn"], item: "Shell Bell"), Make(300, ["Splash"])], [Make(100, ["Pursuit"])]);
        b.At(0).Hp = 1;
        Play(ref b, 0, 0);
        Assert.That((b.Sides[0].Active[0], b.At(0).Hp), Is.EqualTo(((byte)0, (ushort)0)));
        BattleRunner.ReplaceFainted(ref b, Golden.Sim, new EvalWeights());
        Assert.That(b.Sides[0].Active[0], Is.EqualTo(1));
    }

    [Test]
    public void PursuitDoesNotCatchBatonPass()
    {
        Battle b = New([Make(300, ["Baton Pass"]), Make(300, ["Splash"])], [Make(100, ["Pursuit"])]);
        Play(ref b, 0, 0);
        Assert.That(b.Sides[0].Mons[0].Hp, Is.EqualTo(400));
        Assert.That(b.Sides[0].Mons[1].Hp, Is.LessThan(400));
    }

    /// <summary>Both of red's Pokémon aim at blue's other slot.</summary>
    [Test]
    public void InDoublesEveryPursuerTurnsOnTheLeavingPokemon()
    {
        Side blue = Side.Build([Make(300, ["Splash"]), Make(300, ["Splash"]), Make(300, ["Splash"])]);
        Side red = Side.Build([Make(100, ["Pursuit"]), Make(120, ["Pursuit"])]);
        Battle b = Battle.New(in blue, in red, 1, 0).Doubles();
        Turn turn = Turn.None;
        (turn.Acts[0], turn.Acts[1], turn.Acts[3]) = (SwitchTo(2), 0, 0);
        (turn.Tgts[1], turn.Tgts[3]) = (2, 2);
        Battle one = b;
        Mechanics.RunTurn(ref b, Golden.Sim, in turn, Chooser);
        Assert.That((b.At(1).Pp[0], b.At(3).Pp[0]), Is.EqualTo(((byte)19, (byte)19)));
        Assert.That((b.At(0).Hp, b.At(2).Hp), Is.EqualTo(((ushort)400, (ushort)400)));
        turn.Acts[3] = Idle;
        Mechanics.RunTurn(ref one, Golden.Sim, in turn, Chooser);
        Assert.That(b.Sides[0].Mons[0].Hp, Is.LessThan(one.Sides[0].Mons[0].Hp), "both hit it");
        Assert.That(one.Sides[0].Mons[0].Hp, Is.LessThan(400));
    }

    [Test]
    public void FollowMeDoesNotDrawPursuitFromALeavingPokemon()
    {
        Side blue = Side.Build([Make(300, ["U-turn"]), Make(300, ["Follow Me"]), Make(300, ["Splash"])]);
        Side red = Side.Build([Make(100, ["Pursuit"]), Make(100, ["Splash"])]);
        Battle b = Battle.New(in blue, in red, 1, 0).Doubles();
        Turn turn = Turn.None;
        (turn.Acts[0], turn.Acts[1], turn.Acts[2]) = (0, 0, 0);
        (turn.Tgts[0], turn.Tgts[1]) = (3, 0);
        Mechanics.RunTurn(ref b, Golden.Sim, in turn, Chooser);
        Assert.That(b.Sides[0].Active[0], Is.EqualTo(2));
        Assert.That(b.Sides[0].Mons[0].Hp, Is.LessThan(400));
        Assert.That(b.At(2).Hp, Is.EqualTo(400));
    }

    [Test]
    public void TheLookaheadSeesPursuitComing()
    {
        Battle b = New([Make(300, ["Splash"]), Make(300, ["Splash"])], [Make(100, ["Pursuit"])]);
        b.Mode = Mode.Expected;
        Battle stays = b;
        Play(ref b, SwitchTo(1), 0);
        Play(ref stays, 0, 0);
        Assert.That((400.0 - b.Sides[0].Mons[0].Hp) / (400 - stays.At(0).Hp), Is.InRange(1.8, 2.1));
    }

    // ---- Shell Bell ----

    [TestCase("Tackle")]
    [TestCase("U-turn")]
    public void ShellBellHealsTheAttacker(string move)
    {
        Battle b = New([Make(300, [move], item: "Shell Bell"), Make(300, ["Splash"])], [Make(100, ["Splash"])]);
        b.At(0).Hp = 100;
        Play(ref b, 0, Idle);
        int dealt = 400 - b.At(1).Hp;
        Assert.That(b.Sides[0].Mons[0].Hp, Is.EqualTo(100 + dealt / 8));
    }

    [Test]
    public void ShellBellDoesNotHealThePokemonUTurnBringsIn()
    {
        Battle b = New([Make(300, ["U-turn"]), Make(300, ["Splash"], item: "Shell Bell")], [Make(100, ["Splash"])]);
        b.Sides[0].Mons[0].Hp = b.Sides[0].Mons[1].Hp = 100;
        Play(ref b, 0, Idle);
        Assert.That(b.Sides[0].Active[0], Is.EqualTo(1));
        Assert.That((b.Sides[0].Mons[0].Hp, b.Sides[0].Mons[1].Hp), Is.EqualTo(((ushort)100, (ushort)100)));
    }

    // ---- neither side has an edge ----

    /// <summary>Plays one full battle and returns the weather after the leads came in.</summary>
    private static byte FirstWeather(Mon blue, Mon red, ulong index)
    {
        Battle b = New(blue, red, index);
        byte weather = WeatherCode.None;
        bool first = true;
        BattleRunner.RunBattleTraced(ref b, Golden.Sim, new SimConfig(), (ref Battle before, in Turn _, ref Battle _) =>
        {
            if (first) weather = before.Weather;
            first = false;
        });
        return weather;
    }

    [Test]
    public void TheSlowerLeadsWeatherStays()
    {
        Mon Rain(int speed) => Make(speed, ["Seismic Toss"], "Drizzle");
        Mon Sun(int speed) => Make(speed, ["Seismic Toss"], "Drought");
        Assert.That(FirstWeather(Rain(100), Sun(300), 0), Is.EqualTo(WeatherCode.Rain));
        Assert.That(FirstWeather(Sun(300), Rain(100), 0), Is.EqualTo(WeatherCode.Rain));
        Assert.That(FirstWeather(Rain(300), Sun(100), 0), Is.EqualTo(WeatherCode.Sun));
        Assert.That(FirstWeather(Sun(100), Rain(300), 0), Is.EqualTo(WeatherCode.Sun));
        int rain = Enumerable.Range(0, 200).Count(i => FirstWeather(Rain(200), Sun(200), (ulong)i) == WeatherCode.Rain);
        Assert.That(rain, Is.InRange(70, 130), "a speed tie is a coin flip");
    }

    /// <summary>
    /// Both actives are down and each side has the same two Pokémon left: whatever one side picks, so
    /// does the other.
    /// </summary>
    [Test]
    public void SimultaneousReplacementsAreChosenBlind()
    {
        Mon[] Team() =>
        [
            Make(100, ["Splash"]),
            Make(150, ["Surf"], type: TypeId.Water),
            Make(150, ["Flamethrower"], type: TypeId.Fire),
            Make(150, ["Energy Ball"], type: TypeId.Grass),
        ];
        Battle b = New(Team(), Team());
        b.At(0).Hp = b.At(1).Hp = 0;
        BattleRunner.ReplaceFainted(ref b, Golden.Sim, new EvalWeights());
        Assert.That(b.At(0).Alive() && b.At(1).Alive());
        Assert.That(b.Sides[0].Active[0], Is.EqualTo(b.Sides[1].Active[0]));
    }

    [Test]
    public void AReplacementHazardsKnockOutIsReplacedAtOnce()
    {
        Battle b = New([Make(100, ["Splash"]), Make(100, ["Splash"]), Make(100, ["Splash"])], [Make(100, ["Splash"])]);
        b.Switching = Switching.Off;
        b.At(0).Hp = 0;
        b.Sides[0].Mons[1].Hp = 10;
        b.Sides[0].Spikes = 3;
        BattleRunner.ReplaceFainted(ref b, Golden.Sim, new EvalWeights());
        Assert.That(b.Sides[0].Active[0], Is.EqualTo(2));
        Assert.That(b.At(0).Alive(), Is.True);
    }

    [Test]
    public void TwoFaintedPartnersAreReplacedByDifferentPokemon()
    {
        Mon[] Team() => Enumerable.Range(0, 4).Select(i => Make(100 + i, ["Seismic Toss"])).ToArray();
        Side blue = Side.Build(Team()), red = Side.Build(Team());
        Battle b = Battle.New(in blue, in red, 1, 0).Doubles();
        for (int p = 0; p < 4; p++) b.At(p).Hp = 0;
        BattleRunner.ReplaceFainted(ref b, Golden.Sim, new EvalWeights());
        for (int s = 0; s < 2; s++)
            Assert.That(new[] { b.Sides[s].Active[0], b.Sides[s].Active[1] }.Order(), Is.EqualTo(new byte[] { 2, 3 }));
    }
}
