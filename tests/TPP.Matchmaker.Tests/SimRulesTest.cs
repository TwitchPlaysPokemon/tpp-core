using System.Linq;
using NUnit.Framework;
using TPP.Matchmaker.Data;
using TPP.Matchmaker.Matching;
using TPP.Matchmaker.Sets;
using TPP.Matchmaker.Sim;

namespace TPP.Matchmaker.Tests;

/// <summary>Single battle rules, checked on battles set up by hand from the test sets.</summary>
public class SimRulesTest
{
    private static Side Team(params string[] keys)
    {
        var rng = new Rng(1);
        SetPool pool = MatchCasesTest.Pool;
        return Side.Build(keys.Select((key, i) =>
        {
            PopulatedSet set = pool.Sets[pool.Find(key)];
            InstantiatedSet inst = Instantiation.Instantiate(set, Golden.Tables, ref rng)!;
            return Mon.Build(set, inst, (ushort)i, Golden.Tables, Golden.Sim);
        }).ToArray());
    }

    private static Battle Singles(string blue, string red)
    {
        Side b = Team(blue), r = Team(red);
        return Battle.New(in b, in r, 1, 0);
    }

    private static byte MoveSlot(ref Battle b, int pos, string move)
    {
        int id = Golden.Tables.MoveIndex(move)!.Value;
        for (byte i = 0; i < 4; i++)
            if (b.At(pos).Moves[i] == id)
                return i;
        throw new AssertionException($"the Pokémon at {pos} doesn't know {move}");
    }

    [Test]
    public void RecordsTheStatANatureLowers()
    {
        Assert.That(Team("Snorlax:A").Mons[0].NatureMinus, Is.EqualTo(Stage.SpA + 1));
        Assert.That(Team("Gengar:A").Mons[0].NatureMinus, Is.EqualTo(Stage.Atk + 1));
        Assert.That(Team("Snorlax:B").Mons[0].NatureMinus, Is.EqualTo(0));
    }

    /// <summary>Wiki Berry is dry, the flavour natures lowering Sp. Atk dislike.</summary>
    [TestCase("Snorlax:A", true)]
    [TestCase("Gengar:A", false)]
    public void ABerryOfADislikedFlavourConfuses(string holder, bool confused)
    {
        Battle b = Singles(holder, "Blissey:A");
        ref Mon mon = ref b.At(0);
        mon.Item = (ushort)Golden.Tables.ItemId("Wiki Berry")!.Value;
        mon.Hp = (ushort)(mon.MaxHp / 4);
        Turn turn = Turn.None;
        turn.Acts[1] = MoveSlot(ref b, 1, "Seismic Toss");
        turn.Tgts[1] = 0;
        Mechanics.RunTurn(ref b, Golden.Sim, in turn, new EvalChooser(new EvalWeights()));
        Assert.That(b.At(0).ItemConsumed, Is.EqualTo(1), "the berry was eaten");
        Assert.That((b.At(0).Volatile & Vol.Confused) != 0, Is.EqualTo(confused));
    }

    [Test]
    public void MoldBreakerIgnoresWeatherEvasion()
    {
        Battle b = Singles("Tauros:A", "Garchomp:A");
        MoveRec stoneEdge = Golden.Sim.Moves[Golden.Tables.MoveIndex("Stone Edge")!.Value];
        Assert.That(Golden.Sim.Ability(b.At(1).Ability).Effect, Is.EqualTo(AbilityEffect.WeatherEvasion));
        uint clear = Damage.HitChance(ref b, Golden.Sim, 0, 1, in stoneEdge);
        b.Weather = WeatherCode.Sand;
        Assert.That(Damage.HitChance(ref b, Golden.Sim, 0, 1, in stoneEdge), Is.LessThan(clear));
        b.At(0).Ability = (ushort)Golden.Tables.AbilityId("Mold Breaker")!.Value;
        Assert.That(Damage.HitChance(ref b, Golden.Sim, 0, 1, in stoneEdge), Is.EqualTo(clear));
    }

    [Test]
    public void RapidSpinFreesItsUserInDoubles()
    {
        Side blue = Team("Snorlax:A", "Blastoise:A"), red = Team("Machamp:A", "Skarmory:A");
        Battle b = Battle.New(in blue, in red, 1, 0).Doubles();
        // Blue's Pokémon are at positions 0 and 2.
        b.At(0).Volatile |= Vol.LeechSeed;
        b.At(2).Volatile |= Vol.LeechSeed;
        Turn turn = Turn.None;
        turn.Acts[2] = MoveSlot(ref b, 2, "Rapid Spin");
        turn.Tgts[2] = 1;
        Mechanics.RunTurn(ref b, Golden.Sim, in turn, new EvalChooser(new EvalWeights()));
        Assert.That(b.At(2).Volatile & Vol.LeechSeed, Is.EqualTo(0u), "the user is freed");
        Assert.That(b.At(0).Volatile & Vol.LeechSeed, Is.Not.EqualTo(0u), "its partner isn't");
    }

    /// <summary>Metal Sound: Sp. Def down two stages at 85% accuracy, and a sound move.</summary>
    [TestCase(false)]
    [TestCase(true)]
    public void MetalSoundHarshlyLowersSpecialDefenceUnlessSoundproof(bool soundproof)
    {
        Side blue = Team("Snorlax:A"), red = Team("Blissey:A");
        int id = Golden.Tables.MoveIndex("Metal Sound")!.Value;
        int lowered = 0;
        for (ulong i = 0; i < 40; i++)
        {
            Battle b = Battle.New(in blue, in red, 1, i);
            b.At(0).Moves[0] = (ushort)id;
            if (soundproof) b.At(1).Ability = (ushort)Golden.Tables.AbilityId("Soundproof")!.Value;
            int before = b.At(1).Stages[Stage.SpD];
            Turn turn = Turn.None;
            turn.Acts[0] = 0;
            turn.Tgts[0] = 1;
            Mechanics.RunTurn(ref b, Golden.Sim, in turn, new EvalChooser(new EvalWeights()));
            int change = b.At(1).Stages[Stage.SpD] - before;
            Assert.That(change, Is.EqualTo(0).Or.EqualTo(-2));
            if (change != 0) lowered++;
        }
        if (soundproof) Assert.That(lowered, Is.EqualTo(0));
        else Assert.That(lowered, Is.InRange(28, 39), "85% accurate");
    }

    /// <summary>
    /// The first Pokémon uses an item-taking move on the second. Returns whether the target still holds
    /// its item, and what the user holds afterwards (0: nothing).
    /// </summary>
    private static (bool Kept, ushort UserHolds) Take(
        string move, string user, string target, bool substitute = false, byte userItemUsed = 0,
        byte userItemLost = 0)
    {
        Battle b = Singles(user, target);
        int id = Golden.Tables.MoveIndex(move)!.Value;
        ref Mon u = ref b.At(0);
        u.Moves[0] = (ushort)id;
        u.MovePower[0] = Golden.Sim.Moves[id].Power;
        u.MoveType[0] = Golden.Sim.Moves[id].Type;
        u.ItemConsumed = userItemUsed;
        u.ItemLost = userItemLost;
        if (substitute)
        {
            b.At(1).Volatile |= Vol.Substitute;
            b.At(1).SubHp = 200;
        }
        Turn turn = Turn.None;
        turn.Acts[0] = 0;
        turn.Tgts[0] = 1;
        Mechanics.RunTurn(ref b, Golden.Sim, in turn, new EvalChooser(new EvalWeights()));
        return (b.At(1).HasItem(), b.At(0).HasItem() ? b.At(0).Item : (ushort)0);
    }

    private static ushort ItemOf(string key) => Team(key).Mons[0].Item;

    [Test]
    public void KnockOffRemovesAnItemButNotThroughASubstitute()
    {
        Assert.That(Take("Knock Off", "Snorlax:B", "Blissey:A").Kept, Is.False);
        Assert.That(Take("Knock Off", "Snorlax:B", "Blissey:A", substitute: true).Kept, Is.True);
    }

    [TestCase("Thief")]
    [TestCase("Covet")]
    public void StealingTakesAnItemButNotThroughASubstitute(string move)
    {
        Assert.That(Take(move, "Snorlax:B", "Blissey:A"), Is.EqualTo((false, ItemOf("Blissey:A"))));
        Assert.That(Take(move, "Snorlax:B", "Blissey:A", substitute: true), Is.EqualTo((true, (ushort)0)));
    }

    [Test]
    public void AUsedUpItemLeavesRoomToStealButAKnockedOffOneDoesNot()
    {
        Assert.That(Take("Thief", "Machamp:A", "Blissey:A").Kept, Is.True, "the user still holds its own item");
        Assert.That(Take("Thief", "Machamp:A", "Blissey:A", userItemUsed: 1),
            Is.EqualTo((false, ItemOf("Blissey:A"))));
        Assert.That(Take("Thief", "Machamp:A", "Blissey:A", userItemUsed: 1, userItemLost: 2).Kept, Is.True);
    }

    [TestCase("Knock Off")]
    [TestCase("Thief")]
    public void MultitypeKeepsItsPlate(string move) =>
        Assert.That(Take(move, "Snorlax:B", "Arceus:Plates").Kept, Is.True);

    [Test]
    public void DefeatistReversesWhatASideWants()
    {
        Side b = Team("Tyranitar:A"), r = Team("Eevee:Shiny");
        Battle normal = Battle.New(in b, in r, 1, 0);
        normal.At(1).Hp /= 2;
        Battle defeatist = normal.WithRules(new Rules { Defeatist = true });
        var weights = new EvalWeights();
        int value = Policy.Eval(ref normal, Golden.Sim, weights);
        Assert.That(value, Is.GreaterThan(0), "blue is ahead");
        Assert.That(Policy.Eval(ref defeatist, Golden.Sim, weights), Is.EqualTo(-value));
        Assert.That(defeatist.IsRandom(0) || defeatist.IsRandom(1) || defeatist.AnyRandom(), Is.False);
    }

    /// <summary>Against a foe that can only Splash, a side attacks to win and holds back to lose.</summary>
    [TestCase(false)]
    [TestCase(true)]
    public void ADefeatistSideHoldsBack(bool defeatist)
    {
        Side b = Team("Tyranitar:A"), r = Team("Magikarp:Never");
        Battle battle = Battle.New(in b, in r, 1, 0)
            .WithRules(new Rules { Switching = Switching.Off, Defeatist = defeatist });
        byte action = Policy.ChooseActions(ref battle, Golden.Sim, new EvalWeights(), new PolicyConfig())[0];
        MoveRec move = Golden.Sim.Moves[battle.At(0).Moves[action]];
        Assert.That(move.IsDamaging(), Is.EqualTo(!defeatist));
    }

    [Test]
    public void ADefeatistRequestIsSearchedAndReported()
    {
        (Draft draft, MatchConfig config) = MatchRequest.Parse("""
            {"pools": {"all": {}}, "blue": [{"pool": "all", "count": 3}], "red": [{"pool": "all", "count": 3}],
             "rules": {"defeatist": true, "switching": "off"}, "changes": {"pp": 2}, "search": {"seed": 7}}
            """).Resolve(MatchCasesTest.Pool, Golden.Tables);
        Assert.That(config.Rules.Defeatist, Is.True);
        MatchResult result = new MatchSearch(MatchCasesTest.Pool, Golden.Tables, Golden.Sim).Search(config, draft);
        var output = MatchOutput.Match(result, MatchCasesTest.Pool, Golden.Tables, config, draft);
        TestContext.Out.WriteLine($"PLAY search p_blue {result.PBlue:F3} converged {result.Stats.Converged}");
        Assert.That(output["defeatist"]!.GetValue<bool>(), Is.True);
        Assert.That(result.Stats.Converged, Is.True);
    }
}
