using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using TPP.Matchmaker.Data;
using TPP.Matchmaker.Sets;

namespace TPP.Matchmaker.Sim;

[InlineArray(5)]
public struct U16X5
{
    private ushort _e0;
}

[InlineArray(4)]
public struct U16X4
{
    private ushort _e0;
}

[InlineArray(4)]
public struct U8X4
{
    private byte _e0;
}

[InlineArray(2)]
public struct U16X2
{
    private ushort _e0;
}

[InlineArray(2)]
public struct U8X2
{
    private byte _e0;
}

/// <summary>
/// One Pokémon in a battle. A plain value with no references, so a battle can be copied cheaply; the
/// field order and sizes (128 bytes, no padding) matter to the tests, whose recorded state hashes
/// run over these bytes.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 1)]
public struct Mon
{
    public ushort SetId;
    public ushort Species;
    public ushort Hp;
    public ushort MaxHp;
    /// <summary>atk, def, spA, spD, spe</summary>
    public U16X5 Stats;
    /// <summary>Indices into <see cref="SimTables.Moves"/>.</summary>
    public U16X4 Moves;
    public U16X4 MovePower;
    public ushort SubHp;
    public ushort Item;
    public ushort Ability;
    public uint Volatile;
    public U8X4 MoveType;
    public U8X4 Pp;
    public U8X2 Types;
    public byte NMoves;
    public byte Status;
    /// <summary>Sleep turns remaining.</summary>
    public byte StatusCtr;
    public byte ToxicCtr;
    /// <summary>atk def spA spD spe acc eva, each −6..=6</summary>
    public Stages7 Stages;
    public byte ConfuseCtr;
    public byte LastMove;
    public byte ChoiceLock;
    public byte TauntCtr;
    public byte EncoreCtr;
    public byte EncoreMove;
    public byte DisableCtr;
    public byte DisableMove;
    public byte ProtectCtr;
    public byte BindCtr;
    public byte PerishCtr;
    public byte YawnCtr;
    public byte MagnetCtr;
    /// <summary>Turns that Rollout, Uproar or Outrage still hold it (0xFF: its faint has been counted).</summary>
    public byte LockCtr;
    public byte LockMove;
    public byte Level;
    /// <summary>0 = none, 1 = m, 2 = f</summary>
    public byte Gender;
    public byte ItemConsumed;
    public byte CritBonus;
    /// <summary>Turns since it came in that Slow Start still counts, whatever its ability is now.</summary>
    public byte SlowStartCtr;
    public byte Dflags;
    public uint Vol2;
    /// <summary>The Pokémon's own ability while it is changed (restored on switching out).</summary>
    public ushort BaseAbility;
    /// <summary>Last move this Pokémon used since coming in (move index + 1).</summary>
    public ushort LastMoveId;
    /// <summary>Damage stored by Bide.</summary>
    public ushort BideDmg;
    /// <summary>The move Mimic replaced (Mimic itself).</summary>
    public ushort MimicMove;
    /// <summary>The Pokémon's own types while they are changed (restored on switching out).</summary>
    public U8X2 BaseTypes;
    public byte Stockpile;
    /// <summary>Bide turns left (2 = just started).</summary>
    public byte BideCtr;
    public byte HealBlockCtr;
    /// <summary>Embargo turns left; while it lasts the item is set aside.</summary>
    public byte EmbargoCtr;
    public byte LockOnCtr;
    /// <summary>Slot Mimic replaced.</summary>
    public byte MimicSlot;
    public byte MimicPp;
    /// <summary>
    /// The item was stolen or eaten by a foe (1) or knocked off (2): Recycle can't bring it back, and a
    /// Pokémon whose item was knocked off can't steal another.
    /// </summary>
    public byte ItemLost;
    /// <summary>The stat the nature lowers, as stage index + 1 (0: neutral nature).</summary>
    public byte NatureMinus;
    /// <summary>Metronome (item): uses in a row of the same move, up to 10.</summary>
    public byte MetronomeCtr;
    /// <summary>
    /// The move it is held to (move index + 1; 0: none), perhaps one that another move called: a two-turn
    /// move, Bide, Rollout, Uproar or Outrage. <see cref="LockMove"/> is the slot it was used from.
    /// </summary>
    public ushort LockId;
    /// <summary>The move that the Metronome item counts (move index + 1).</summary>
    public ushort MetronomeMove;
    /// <summary>Species base Attack and Defense (of the Pokémon's own form), for Beat Up.</summary>
    public byte BaseAtk;
    public byte BaseDef;
    /// <summary>
    /// Moves used since coming in (bit = slot), for Last Resort; kept only for a Pokémon that knows it.
    /// </summary>
    public byte UsedMoves;
    /// <summary>Charge turns left (2 = just used): Electric moves have double power.</summary>
    public byte ChargedCtr;
    /// <summary><see cref="Sim.Vol3"/> flags.</summary>
    public uint Vol3;
    /// <summary>For Return and Frustration called by another move.</summary>
    public byte Happiness;
    /// <summary>Hidden Power's type and power, for when another move calls it.</summary>
    public byte HiddenType;
    public byte HiddenPower;
    /// <summary>Defense and Special Defense stages that Stockpile really gave.</summary>
    public byte StockDef;
    public byte StockSpD;
    /// <summary>Fury Cutter: uses that hit, up to 5.</summary>
    public byte FuryCutterCtr;

    public readonly bool Alive() => Hp > 0;
    public readonly bool HasType(byte type) => Types[0] == type || Types[1] == type;
    public readonly bool HasItem() => Item != 0 && ItemConsumed == 0;
    public readonly uint HpFracPermille() => MaxHp == 0 ? 0u : (uint)Hp * 1000 / MaxHp;

    /// <summary>Builds a battle-ready Pokémon from an instantiated set.</summary>
    public static Mon Build(PopulatedSet set, InstantiatedSet inst, ushort setId, GameTables tables, SimTables sim)
    {
        var m = new Mon
        {
            ChoiceLock = 0xFF,
            SetId = setId,
            Species = (ushort)set.Species.Id,
            MaxHp = set.Stats[0],
            // A set may start below full HP.
            Hp = Math.Clamp(set.CurrHp, (ushort)1, Math.Max(set.Stats[0], (ushort)1)),
            Ability = (ushort)inst.Ability,
            Item = (ushort)inst.Item,
            BaseAtk = (byte)Math.Min(set.Species.BaseStats.Atk, (ushort)255),
            BaseDef = (byte)Math.Min(set.Species.BaseStats.Def, (ushort)255),
            NMoves = (byte)inst.Moves.Count,
            Level = set.Level,
            Gender = inst.Gender switch
            {
                "m" => 1,
                "f" => 2,
                _ => 0,
            },
        };
        for (int i = 0; i < 5; i++) m.Stats[i] = set.Stats[i + 1];
        m.Types[0] = m.Types[1] = TypeId.None;
        for (int i = 0; i < Math.Min(set.Species.Types.Count, 2); i++)
            m.Types[i] = (byte)(tables.TypeId(set.Species.Types[i]) ?? TypeId.Normal);
        if (m.Types[1] == m.Types[0]) m.Types[1] = TypeId.None;
        if (set.Nature.Increased != set.Nature.Decreased)
            m.NatureMinus = set.Nature.Decreased switch
            {
                "atk" => Stage.Atk + 1,
                "def" => Stage.Def + 1,
                "spA" => Stage.SpA + 1,
                "spD" => Stage.SpD + 1,
                "spe" => Stage.Spe + 1,
                _ => 0,
            };
        for (int i = 0; i < Math.Min(inst.Moves.Count, 4); i++)
        {
            MoveInstance mv = inst.Moves[i];
            m.Moves[i] = (ushort)mv.Move;
            m.MoveType[i] = (byte)(tables.TypeId(mv.Type) ?? TypeId.Normal);
            m.MovePower[i] = (ushort)mv.Power;
            m.Pp[i] = mv.Pp;
        }
        m.SlowStartCtr = 5;
        m.Happiness = (byte)Math.Clamp(set.Happiness, 0, 255);
        (string hiddenType, int hiddenPower) = Instantiation.HiddenPower(set.Ivs);
        m.HiddenType = (byte)(tables.TypeId(hiddenType) ?? TypeId.Normal);
        m.HiddenPower = (byte)hiddenPower;
        return m;
    }
}
