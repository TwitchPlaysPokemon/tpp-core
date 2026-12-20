using System;
using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace TPP.Matchmaker.Sim;

[InlineArray(2)]
public struct I32X2
{
    private int _e0;
}

[InlineArray(4)]
public struct I32X4
{
    private int _e0;
}

[InlineArray(4)]
public struct U32X4
{
    private uint _e0;
}

[InlineArray(BattleConst.MaxTeam)]
public struct U8X6
{
    private byte _e0;
}

[InlineArray(BattleConst.MaxActions)]
public struct U8X9
{
    private byte _e0;
}

[InlineArray(BattleConst.MaxTeam)]
public struct Mons6
{
    private Mon _e0;
}

[InlineArray(2)]
public struct Backups2
{
    private Backup _e0;
}

[InlineArray(4)]
public struct Spots4
{
    private Spot _e0;
}

[InlineArray(2)]
public struct Sides2
{
    private Side _e0;
}

/// <summary>
/// How a battle is played: its format, switching setting and which sides have no inputs.
/// </summary>
public struct Rules
{
    /// <summary>tpp's Defiance gimmick: nobody can input.</summary>
    public const byte Defiance = 0b11;
    /// <summary>tpp's Man vs Machine gimmick: only blue can input.</summary>
    public const byte ManVsMachine = 0b10;

    public bool Doubles;
    /// <summary><see cref="Sim.Switching.On"/> (default), <c>Off</c> or <c>Special</c>.</summary>
    public byte Switching;
    /// <summary>Bit 0 = blue, bit 1 = red: sides that play without inputs.</summary>
    public byte RandomSides;
    /// <summary>Ally-hit chance in percent for random sides in doubles.</summary>
    public byte AllyHit;
    /// <summary>
    /// Weather at the start, lasting until something replaces it (<see cref="WeatherCode"/>; tpp's Hail
    /// and Fog gimmicks).
    /// </summary>
    public byte Weather;
    /// <summary>Index of the type chart in <see cref="SimTables.Charts"/> (0: the normal one).</summary>
    public byte Chart;
    /// <summary>
    /// End the battle after this many turns and judge it as PBR's battle timer does (0: no limit).
    /// </summary>
    public byte TurnLimit;
    /// <summary>tpp's Defeatist: the loser gets the payout, so each side with inputs plays to lose.</summary>
    public bool Defeatist;
}

/// <summary>One turn's choices: an action and a target position for every position.</summary>
public struct Turn
{
    public U8X4 Acts;
    public U8X4 Tgts;

    public static Turn None
    {
        get
        {
            var turn = new Turn();
            for (int i = 0; i < BattleConst.MaxPos; i++)
            {
                turn.Acts[i] = Act.None;
                turn.Tgts[i] = BattleConst.NoPos;
            }
            return turn;
        }
    }

    /// <summary>A singles turn: each side targets the other.</summary>
    public static Turn Singles(byte blue, byte red)
    {
        Turn turn = None;
        turn.Acts[0] = blue;
        turn.Acts[1] = red;
        turn.Tgts[0] = 1;
        turn.Tgts[1] = 0;
        return turn;
    }

    public readonly bool Same(in Turn other)
    {
        for (int i = 0; i < BattleConst.MaxPos; i++)
            if (Acts[i] != other.Acts[i] || Tgts[i] != other.Tgts[i])
                return false;
        return true;
    }
}

/// <summary>A transformed Pokémon's own data, restored when it switches out.</summary>
[StructLayout(LayoutKind.Sequential, Pack = 1)]
public struct Backup
{
    public ushort Species;
    public ushort Ability;
    public U16X5 Stats;
    public U16X4 Moves;
    public U16X4 MovePower;
    public U8X4 MoveType;
    public U8X4 Pp;
    public U8X2 Types;
    public byte NMoves;
    public byte HiddenType;
    public byte HiddenPower;
}

/// <summary>One team in a battle, with the conditions on its side of the field.</summary>
[StructLayout(LayoutKind.Sequential, Pack = 1)]
public struct Side
{
    public Mons6 Mons;
    /// <summary>Per active slot: the transformed Pokémon's own data.</summary>
    public Backups2 Transform;
    public byte N;
    /// <summary>
    /// Team index of the Pokémon in each slot. Singles leaves slot 1 at <see cref="BattleConst.NoPos"/>;
    /// doubles with a one-Pokémon team points it at an empty (fainted) entry past <see cref="N"/>.
    /// </summary>
    public U8X2 Active;
    public byte Reflect;
    public byte LightScreen;
    public byte Safeguard;
    public byte Mist;
    public byte Tailwind;
    public byte Spikes;
    public byte ToxicSpikes;
    public byte StealthRock;
    public byte LuckyChant;
    /// <summary>Number of opposing Pokémon this side has KO'd (for stats).</summary>
    public byte Kos;
    /// <summary>Per active slot: turns until a Wish comes true there.</summary>
    public U8X2 WishCtr;
    /// <summary>
    /// Healing Wish (bit = slot) / Lunar Dance (bit = 2 + slot) waiting for the next Pokémon in that slot.
    /// </summary>
    public byte HealingWish;
    /// <summary>
    /// Per active slot: turns until a foe's Future Sight or Doom Desire lands (0: none), its damage, and
    /// its accuracy, which is checked as it lands.
    /// </summary>
    public U8X2 FutureCtr;
    public U16X2 FutureDmg;
    public U8X2 FutureAcc;
    /// <summary>Per active slot: the position that used it.</summary>
    public U8X2 FutureBy;
    public U16X2 FutureMove;
    /// <summary>Per active slot: the last item used up or lost there, for Recycle.</summary>
    public U16X2 Recycled;
    /// <summary>Who draws the foes' moves with Follow Me this turn (slot + 1; 0: nobody).</summary>
    public byte FollowMe;

    /// <summary>The Pokémon in slot 0.</summary>
    [UnscopedRef]
    public ref Mon ActiveMon() => ref Mons[Active[0]];

    /// <summary>Whether team index <paramref name="idx"/> is in either active slot.</summary>
    public readonly bool IsActive(int idx) => Active[0] == idx || Active[1] == idx;

    public readonly byte AliveCount()
    {
        byte count = 0;
        for (int i = 0; i < N; i++)
            if (Mons[i].Alive())
                count++;
        return count;
    }

    public readonly bool HasBench()
    {
        for (int i = 0; i < N; i++)
            if (!IsActive(i) && Mons[i].Alive())
                return true;
        return false;
    }

    public static Side Build(ReadOnlySpan<Mon> mons)
    {
        var side = new Side { N = (byte)Math.Min(mons.Length, BattleConst.MaxTeam) };
        for (int i = 0; i < side.N; i++) side.Mons[i] = mons[i];
        return side;
    }
}

/// <summary>
/// What a battle position remembers of the moves used there. It is cleared when the Pokémon there leaves or
/// faints; the damage fields also as a turn starts. "By" fields hold a position + 1 (0: nobody).
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 1)]
public struct Spot
{
    /// <summary>Physical damage taken this turn from each position, for Counter.</summary>
    public U16X4 PhysFrom;
    /// <summary>Special damage taken this turn from each position, for Mirror Coat.</summary>
    public U16X4 SpecFrom;
    /// <summary>The last damage taken this turn, for Metal Burst.</summary>
    public ushort LastDmg;
    public byte LastDmgBy;
    public byte LastPhysBy;
    public byte LastSpecBy;
    /// <summary>Who last hit it, its Substitute too: the target of Bide.</summary>
    public byte BideBy;
    /// <summary>The last move that Mirror Move can copy from here (move index + 1), and that of each position.</summary>
    public ushort Copied;
    public U16X4 CopiedFrom;
    /// <summary>The last move Conversion 2 can answer (move index + 1) and the type it had.</summary>
    public ushort Conv2Move;
    public byte Conv2Type;
    /// <summary>The last move it was seen using (move index + 1), for Sketch.</summary>
    public ushort Sketched;
    /// <summary>The target of its last move, which a move that lasts several turns keeps.</summary>
    public byte Target;
    /// <summary>Whom its Lock-On or Mind Reader is aimed at.</summary>
    public byte LockOnTarget;
}

/// <summary>
/// A whole battle: a fixed-size value of 1,968 bytes with no references, so the policy can copy it to
/// look ahead. The tests' recorded state hashes run over these bytes, so a change to the fields changes them.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 1)]
public struct Battle
{
    public Sides2 Sides;
    public U32X4 Rng;
    public byte Weather;
    public byte WeatherCtr;
    public byte TrickRoom;
    public byte Gravity;
    public byte Turn;
    public byte Outcome;
    public byte Mode;
    /// <summary>Which side wins speed ties in expected mode (0 or 1).</summary>
    public byte TieBreak;
    /// <summary><see cref="Sim.Format.Singles"/> or <see cref="Sim.Format.Doubles"/>.</summary>
    public byte Format;
    /// <summary>
    /// Bit <c>s</c> set: side <c>s</c> has no inputs (Defiance / Man vs Machine) and plays random moves,
    /// never switches by choice, and replaces fainted Pokémon in starting order. Bit 2
    /// (<see cref="DefeatistBit"/>): the sides play to lose.
    /// </summary>
    public byte Random;
    /// <summary>
    /// Doubles, random sides: chance in percent that a single-target move is aimed at the ally (tpp's
    /// <c>ally_hit</c>).
    /// </summary>
    public byte AllyHit;
    /// <summary><see cref="Sim.Switching"/> (tpp's per-match setting).</summary>
    public byte Switching;
    /// <summary>The last move used in the battle (move index + 1), for Copycat.</summary>
    public ushort LastMove;
    /// <summary>Type chart (<see cref="SimTables.Charts"/> index).</summary>
    public byte Chart;
    /// <summary>Judge the battle after this many turns (0: no limit).</summary>
    public byte TurnLimit;
    /// <summary>A turn is being played, so a Pokémon that comes in now misses it.</summary>
    public bool InTurn;
    /// <summary>Positions (bits) that have had their action this turn, or won't get one.</summary>
    public byte Acted;
    public Spots4 Spots;

    /// <summary>Whether the action of <paramref name="pos"/> this turn is over.</summary>
    public readonly bool Done(int pos) => (Acted & (1 << pos)) != 0;

    public static Battle New(in Side blue, in Side red, ulong seed, ulong index)
    {
        var b = new Battle { Mode = Sim.Mode.Sampled, Format = Sim.Format.Singles, Switching = Sim.Switching.On };
        b.Sides[0] = blue;
        b.Sides[1] = red;
        b.Sides[0].Active[1] = BattleConst.NoPos;
        b.Sides[1].Active[1] = BattleConst.NoPos;
        (b.Rng[0], b.Rng[1], b.Rng[2], b.Rng[3]) = Matchmaker.Rng.ForIndex(seed, index).State;
        return b;
    }

    /// <summary>Applies <paramref name="rules"/> to a freshly built battle.</summary>
    public readonly Battle WithRules(in Rules rules)
    {
        Battle b = rules.Doubles ? Doubles() : this;
        b.Random = (byte)((rules.RandomSides & 0b11) | (rules.Defeatist ? DefeatistBit : 0));
        b.AllyHit = Math.Min(rules.AllyHit, (byte)100);
        b.Switching = rules.Switching;
        if (rules.Weather != WeatherCode.None)
        {
            b.Weather = rules.Weather;
            b.WeatherCtr = 255;
        }
        b.Chart = rules.Chart;
        b.TurnLimit = rules.TurnLimit;
        return b;
    }

    /// <summary>Whether the Pokémon at <paramref name="pos"/> may switch out by choice.</summary>
    public readonly bool MaySwitchByChoice(int pos) => Switching == Sim.Switching.On && !IsRandom(pos & 1);

    /// <summary>
    /// Whether <paramref name="pos"/>'s side picks the replacement for a fainted Pokémon
    /// (<paramref name="faint"/>) or after U-turn / Baton Pass; otherwise the first living benched Pokémon
    /// in starting order comes in.
    /// </summary>
    public readonly bool PicksReplacement(int pos, bool faint)
    {
        if (IsRandom(pos & 1)) return false;
        return Switching switch
        {
            Sim.Switching.On => true,
            Sim.Switching.Special => !faint,
            _ => false,
        };
    }

    /// <summary>Whether <paramref name="side"/> plays without inputs.</summary>
    public readonly bool IsRandom(int side) => (Random & (1 << side)) != 0;

    /// <summary>Bit of <see cref="Random"/> set under tpp's Defeatist.</summary>
    public const byte DefeatistBit = 0b100;

    /// <summary>Whether any side plays without inputs.</summary>
    public readonly bool AnyRandom() => (Random & 0b11) != 0;

    /// <summary>Whether the sides play to lose (tpp's Defeatist).</summary>
    public readonly bool IsDefeatist() => (Random & DefeatistBit) != 0;

    /// <summary>
    /// A freshly built battle as a doubles battle: each side leads with its first two Pokémon.
    /// </summary>
    public readonly Battle Doubles()
    {
        Battle b = this;
        b.Format = Sim.Format.Doubles;
        for (int s = 0; s < 2; s++)
        {
            // With a one-Pokémon team, slot 1 points at an empty (fainted) entry.
            b.Sides[s].Active[0] = 0;
            b.Sides[s].Active[1] = 1;
        }
        return b;
    }

    public readonly bool IsDoubles() => Format == Sim.Format.Doubles;

    /// <summary>Number of battle positions in use (2 or 4).</summary>
    public readonly int NPos() => IsDoubles() ? 4 : 2;

    /// <summary>The Pokémon at battle position <paramref name="pos"/>.</summary>
    [UnscopedRef]
    public ref Mon At(int pos)
    {
        ref Side s = ref Sides[pos & 1];
        return ref s.Mons[s.Active[pos >> 1]];
    }

    /// <summary>The ally's position in doubles.</summary>
    public readonly int? Ally(int pos) => IsDoubles() ? pos ^ 2 : null;

    /// <summary>
    /// Opposing positions: in singles always the single foe (alive or not), in doubles the living foes.
    /// </summary>
    public (I32X2 Foes, int N) Foes(int pos)
    {
        int f = pos ^ 1;
        var foes = new I32X2();
        foes[0] = f;
        foes[1] = f;
        if (!IsDoubles()) return (foes, 1);
        int n = 0;
        if (At(f).Alive()) foes[n++] = f;
        if (At(f ^ 2).Alive()) foes[n++] = f ^ 2;
        return (foes, n);
    }

    /// <summary>xoshiro128** step (identical to <see cref="Matchmaker.Rng"/>).</summary>
    public uint NextU32()
    {
        uint result = BitOperations.RotateLeft(Rng[1] * 5, 7) * 9;
        uint t = Rng[1] << 9;
        Rng[2] ^= Rng[0];
        Rng[3] ^= Rng[1];
        Rng[1] ^= Rng[2];
        Rng[0] ^= Rng[3];
        Rng[2] ^= t;
        Rng[3] = BitOperations.RotateLeft(Rng[3], 11);
        return result;
    }

    public uint Below(uint n) => (uint)(((ulong)NextU32() * n) >> 32);

    /// <summary>Percent chance; in expected mode, true iff pct >= 50.</summary>
    public bool Chance(uint pct) => Mode == Sim.Mode.Expected ? pct >= 50 : Below(100) < pct;
}
