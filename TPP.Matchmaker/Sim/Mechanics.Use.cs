using System;
using static TPP.Matchmaker.Sim.BattleConst;

namespace TPP.Matchmaker.Sim;

// One use of a move, from choosing its target to what the battle remembers of it.
public static partial class Mechanics
{
    /// <summary>One use of a move, as it is carried out.</summary>
    private struct Use
    {
        /// <summary>Who uses it: the Pokémon whose action it is, or the one that stole or bounced the move.</summary>
        public int User;
        /// <summary>The move it chose and its slot (−1: Struggle), and the move it carries out now.</summary>
        public int Chosen, Slot, Cur;
        /// <summary>The target (−1: there is none).</summary>
        public int Target;
        /// <summary>It is held to the move (a later turn of one that lasts several).</summary>
        public bool Locked;
        /// <summary>It only gets ready for the move this turn.</summary>
        public bool Charging;
        /// <summary>It got as far as "X used Y", and as carrying the move out.</summary>
        public bool Shown, Succeeded;
        public bool Called, Stolen, FirstTurn;
        /// <summary>The move did nothing to the current target; it did something to one of them.</summary>
        public bool NoEffect, Landed;
        /// <summary>It took HP from a Pokémon (not only from a Substitute).</summary>
        public bool TookHp;
        /// <summary>The user already left by U-turn, or handed over by Baton Pass.</summary>
        public bool Pivoted, Passed;
        /// <summary>Damage done, for the Shell Bell.</summary>
        public uint BellDmg;
        /// <summary>Damage of the last hit, to a Substitute too: what draining and recoil count.</summary>
        public uint HitDmg;
        /// <summary>Positions (bits) whose Substitute took a hit of this move.</summary>
        public int SubHit;
        /// <summary>The item that Fling or Natural Gift used up, and the power and type it gave the move.</summary>
        public ushort Spent;
        public uint SpentPower;
        public byte SpentType;
    }

    private static void UseMove(
        ref Battle b, SimTables t, int pos, byte a, byte tgt, in U8X4 acts, ISwitchChooser chooser)
    {
        var u = new Use { User = pos, Slot = -1, Chosen = t.Struggle };
        bool randomTarget = false;
        {
            ref Mon m = ref b.At(pos);
            // Destiny Bond and Grudge last until their user acts again, even if it can't move.
            m.Volatile &= ~Vol.DestinyBond;
            m.Vol2 &= ~Vol2.Grudge;
            u.FirstTurn = (m.Volatile & Vol.FirstTurn) != 0;
            m.Volatile &= ~Vol.FirstTurn;
            if (a != Act.Recharge && m.LockId != 0)
            {
                u.Locked = true;
                u.Slot = m.LockMove;
                u.Chosen = LockedMove(in m);
                tgt = b.Spots[pos].Target;
            }
            else if (a is not (Act.Recharge or Act.Struggle))
            {
                // Encored this turn, after it chose another move: it uses the encored one, on any foe.
                if ((m.Volatile & Vol.Encore) != 0 && a != m.EncoreMove && m.Pp[m.EncoreMove] > 0)
                {
                    a = m.EncoreMove;
                    randomTarget = true;
                }
                u.Slot = a;
                u.Chosen = m.Moves[a];
            }
            u.Cur = u.Chosen;
        }
        ref readonly MoveRec chosen = ref t.Moves[u.Chosen];
        u.Target = Defender(ref b, t, pos, ScopeOf(in chosen, in b.At(pos)), tgt, randomTarget);
        int? own = u.Slot >= 0 && b.At(pos).Moves[u.Slot] == u.Chosen ? u.Slot : null;
        if (!CanAct(ref b, t, pos, u.Chosen, own, a == Act.Recharge))
        {
            b.LastMove = 0;
            ref Mon m = ref b.At(pos);
            m.LastMoveId = 0;
            m.ProtectCtr = 0;
            if (u.Target >= 0) b.Spots[u.Target].Conv2Move = 0;
            return;
        }
        bool pays = !u.Locked && u.Slot >= 0;
        if (u.Slot >= 0) b.At(pos).LastMove = (byte)u.Slot;
        if (pays && b.At(pos).Pp[u.Slot] == 0)
        {
            u.Shown = true;
        }
        else
        {
            if (pays)
            {
                int cost = 1 + PressureCost(ref b, t, pos, u.Target, in chosen);
                ref Mon m = ref b.At(pos);
                m.Pp[u.Slot] = (byte)Math.Max(m.Pp[u.Slot] - cost, 0);
            }
            if (!u.Locked) b.Spots[pos].Target = u.Target < 0 ? NoPos : (byte)u.Target;
            Carry(ref b, t, ref u, in acts, chooser);
        }
        Finish(ref b, t, pos, ref u);
    }

    /// <summary>Who a move can be aimed at, where it depends on more than the move's data.</summary>
    private static byte ScopeOf(in MoveRec rec, in Mon user) => rec.Effect switch
    {
        MoveEffect.Curse => user.HasType(TypeId.Ghost) ? Scope.Single : Scope.User,
        MoveEffect.Conversion2
            or MoveEffect.Metronome
            or MoveEffect.Assist
            or MoveEffect.Copycat
            or MoveEffect.MirrorMove
            or MoveEffect.NaturePower
            or MoveEffect.SleepTalk
            or MoveEffect.MagicCoat
            or MoveEffect.Snatch
            or MoveEffect.Bide => Scope.User,
        MoveEffect.Counter or MoveEffect.MirrorCoat or MoveEffect.MetalBurst => Scope.Scripted,
        _ => rec.Scope,
    };

    /// <summary>Whether a move with this scope is aimed at other Pokémon, one or several.</summary>
    private static bool IsAimed(byte scope) =>
        scope is Scope.Single or Scope.Foes or Scope.Adjacent or Scope.RandomFoe or Scope.Scripted;

    /// <summary>The living Pokémon of <paramref name="side"/> that draws moves with Follow Me; −1: none.</summary>
    private static int Drawing(ref Battle b, int side)
    {
        int slot = b.Sides[side].FollowMe - 1;
        return slot >= 0 && b.At(PosOf(side, slot)).Alive() ? PosOf(side, slot) : -1;
    }

    /// <summary>A random living foe of <paramref name="pos"/>; −1: none.</summary>
    private static int RandomFoe(ref Battle b, int pos)
    {
        int one = pos ^ 1;
        if (!b.IsDoubles()) return b.At(one).Alive() ? one : -1;
        int two = pos ^ 3;
        if (b.At(one).Alive() && b.At(two).Alive()) return RandBelow(ref b, 2) == 0 ? one : two;
        return b.At(one).Alive() ? one : b.At(two).Alive() ? two : -1;
    }

    /// <summary>
    /// The target of a move with this <paramref name="scope"/> that <paramref name="pos"/> aims at
    /// <paramref name="tgt"/>, or at random: Follow Me draws it, even from the user's ally, and a fainted
    /// target is replaced by a random foe. The user itself for a move that isn't aimed; −1: nobody is left.
    /// </summary>
    private static int Defender(ref Battle b, SimTables t, int pos, byte scope, byte tgt, bool random)
    {
        int ally = pos ^ 2;
        bool allied = b.IsDoubles() && b.At(ally).Alive();
        switch (scope)
        {
            case Scope.Single:
            case Scope.RandomFoe:
            case Scope.Foes:
            case Scope.Adjacent:
                break;
            case Scope.FoeSide:
                return RandomFoe(ref b, pos);
            case Scope.Ally:
                return allied ? ally : pos;
            case Scope.AllyOrSelf:
                return allied && (random ? RandBelow(ref b, 2) == 1 : tgt == ally) ? ally : pos;
            default:
                return pos;
        }
        if (!b.IsDoubles()) return RandomFoe(ref b, pos);
        bool valid = tgt < MaxPos && tgt != pos && b.At(tgt).Alive();
        // Pursuit on a leaving Pokémon isn't drawn away.
        if (valid && (b.At(tgt).Vol2 & Vol2.Leaving) != 0) return tgt;
        if (scope is Scope.Foes or Scope.Adjacent)
        {
            // It goes through its targets, the fastest first. Which one comes first only matters to Magic Coat.
            bool coat = false;
            for (int q = 0; q < MaxPos; q++) coat |= (b.At(q).Vol2 & Vol2.MagicCoat) != 0;
            Span<int> order = stackalloc int[] { pos ^ 1, pos ^ 3, ally, pos };
            if (coat) SpeedOrder(ref b, t, order);
            foreach (int q in order)
                if (q != pos && b.At(q).Alive() && (scope == Scope.Adjacent || (q & 1) != (pos & 1)))
                    return q;
            return -1;
        }
        int drawn = Drawing(ref b, (pos & 1) ^ 1);
        if (drawn >= 0) return drawn;
        return scope == Scope.Single && !random && valid ? tgt : RandomFoe(ref b, pos);
    }

    /// <summary>
    /// Lightning Rod and Storm Drain draw a move aimed at one Pokémon, the user's ally's too; not from a
    /// user with Mold Breaker or Normalize, nor from one that Follow Me draws.
    /// </summary>
    private static int Redirected(ref Battle b, SimTables t, int pos, int target, byte scope, in MoveRec rec)
    {
        if (!b.IsDoubles() || target < 0 || target == pos || scope is not (Scope.Single or Scope.RandomFoe))
            return target;
        if ((b.At(target).Vol2 & Vol2.Leaving) != 0 || Drawing(ref b, (pos & 1) ^ 1) >= 0) return target;
        if (Ability(t, in b.At(pos)) is AbilityEffect.MoldBreaker or AbilityEffect.Normalize) return target;
        bool any = false;
        for (int p = 0; p < MaxPos; p++)
            any |= p != pos && b.At(p).Alive() && Ability(t, in b.At(p)) == AbilityEffect.Redirect;
        if (!any) return target;
        (_, byte ty) = PowerOf(ref b, t, pos, target, in rec, rec.Power, rec.Type);
        Span<int> order = stackalloc int[MaxPos];
        int n = SpeedOrder(ref b, t, order);
        for (int i = 0; i < n; i++)
        {
            int p = order[i];
            if (p == pos || !b.At(p).Alive()) continue;
            AbilityRec ab = t.AbilityOf(in b.At(p));
            if (ab.Effect == AbilityEffect.Redirect && ab.Arg == ty) return p;
        }
        return target;
    }

    /// <summary>
    /// The PP that Pressure costs on top: 1 for each Pokémon with it that a move for several or for the whole
    /// field reaches, 1 if the target of a move aimed at one Pokémon has it.
    /// </summary>
    private static int PressureCost(ref Battle b, SimTables t, int pos, int target, in MoveRec rec)
    {
        byte scope = rec.Effect == MoveEffect.Imprison ? Scope.FoeSide : ScopeOf(in rec, in b.At(pos));
        if (scope is Scope.Single or Scope.RandomFoe)
            return target >= 0 && target != pos && Ability(t, in b.At(target)) == AbilityEffect.Pressure ? 1 : 0;
        bool foesOnly = scope is Scope.Foes or Scope.FoeSide;
        if (!foesOnly && scope is not (Scope.Adjacent or Scope.Everywhere)) return 0;
        int n = 0;
        for (int q = 0; q < b.NPos(); q++)
        {
            if (q == pos || (foesOnly && (q & 1) == (pos & 1)) || !b.At(q).Alive()) continue;
            if (Ability(t, in b.At(q)) == AbilityEffect.Pressure) n += 1;
        }
        return n;
    }

    /// <summary>
    /// Another Pokémon uses the move instead: the target bounces it back with Magic Coat, or one using Snatch
    /// takes it for itself.
    /// </summary>
    private static void CheckStolen(ref Battle b, SimTables t, ref Use u, in MoveRec rec)
    {
        if (rec.Has(MoveFlag.Reflectable)
            && u.Target >= 0
            && u.Target != u.User
            && (b.At(u.Target).Vol2 & Vol2.MagicCoat) != 0)
        {
            int from = u.User;
            int coat = u.Target;
            b.At(coat).Vol2 &= ~Vol2.MagicCoat;
            Steal(ref b, t, ref u, coat);
            int drawn = Drawing(ref b, from & 1);
            u.Target = drawn >= 0
                ? drawn
                : Redirected(ref b, t, coat, from, ScopeOf(in rec, in b.At(coat)), in rec);
        }
        if (!rec.Has(MoveFlag.Snatchable)) return;
        bool any = false;
        for (int q = 0; q < b.NPos(); q++)
            any |= q != u.User && b.At(q).Alive() && (b.At(q).Vol2 & Vol2.Snatch) != 0;
        if (!any) return;
        Span<int> order = stackalloc int[MaxPos];
        int n = SpeedOrder(ref b, t, order);
        for (int i = 0; i < n; i++)
        {
            int q = order[i];
            if (q == u.User || !b.At(q).Alive() || (b.At(q).Vol2 & Vol2.Snatch) == 0) continue;
            b.At(q).Vol2 &= ~Vol2.Snatch;
            int from = u.User;
            Steal(ref b, t, ref u, q);
            u.Target = ScopeOf(in rec, in b.At(q)) == Scope.Single ? from : q;
        }
    }

    /// <summary>
    /// <paramref name="thief"/> goes on with the move. Its first user's part is over: from here on the battle
    /// doesn't remember the use.
    /// </summary>
    private static void Steal(ref Battle b, SimTables t, ref Use u, int thief)
    {
        if (!u.Stolen)
        {
            ref Mon m = ref b.At(u.User);
            m.LastMoveId = (ushort)(u.Chosen + 1);
            m.ProtectCtr = 0;
            b.LastMove = m.LastMoveId;
        }
        if (Ability(t, in b.At(u.User)) == AbilityEffect.Pressure)
        {
            ref Mon m = ref b.At(thief);
            if (m.LastMove < m.NMoves && m.Pp[m.LastMove] > 0) m.Pp[m.LastMove] -= 1;
        }
        u.Stolen = true;
        u.User = thief;
    }

    /// <summary>Carry out the move, and the one it calls if it calls one.</summary>
    private static void Carry(
        ref Battle b, SimTables t, ref Use u, in U8X4 acts, ISwitchChooser chooser)
    {
        for (int depth = 0; depth < 4; depth++)
        {
            ref readonly MoveRec rec = ref t.Moves[u.Cur];
            bool starts = false;
            if (rec.Effect == MoveEffect.TwoTurn)
            {
                ref Mon m = ref b.At(u.User);
                starts = (m.Volatile & Vol.Charging) == 0;
                // The second turn: it is no longer held to the move, nor out of reach.
                if (!starts)
                {
                    m.Volatile &= ~(Vol.Charging | Vol.SemiInvuln);
                    m.LockId = 0;
                }
            }
            if (u.Target < 0 && !starts)
            {
                NoTarget(ref b, t, ref u, in rec);
                return;
            }
            if (depth == 0) CheckStolen(ref b, t, ref u, in rec);
            byte scope = ScopeOf(in rec, in b.At(u.User));
            if (!starts && !u.Stolen) u.Target = Redirected(ref b, t, u.User, u.Target, scope, in rec);
            u.Succeeded = true;
            if (depth == 0 && !u.Stolen && u.Slot >= 0) MarkUsed(t, ref b.At(u.User), u.Slot);
            CountMetronome(ref b, t, ref u, in rec);
            if (starts)
            {
                if (StartCharge(ref b, t, u.User, u.Cur, u.Slot))
                {
                    u.Charging = true;
                    return;
                }
                if (u.Target < 0)
                {
                    NoTarget(ref b, t, ref u, in rec);
                    return;
                }
                u.Target = Redirected(ref b, t, u.User, u.Target, scope, in rec);
            }
            u.Shown = true;
            if (ScriptFails(ref b, t, ref u, in rec, in acts))
            {
                Missed(ref b, t, ref u, u.Target, in rec);
                return;
            }
            int called;
            switch (rec.Effect)
            {
                case MoveEffect.Metronome:
                case MoveEffect.Assist:
                case MoveEffect.Copycat:
                case MoveEffect.MirrorMove:
                case MoveEffect.MeFirst:
                case MoveEffect.NaturePower:
                case MoveEffect.SleepTalk:
                    called = CalledMove(ref b, t, u.User, u.Target, in rec, in acts);
                    break;
                case MoveEffect.Bide:
                    Bide(ref b, t, ref u, in rec);
                    return;
                case MoveEffect.FutureSight:
                    if (!StartFutureSight(ref b, t, u.User, u.Target, u.Cur))
                        Missed(ref b, t, ref u, u.Target, in rec);
                    NoteTarget(ref b, t, ref u, u.Target, in rec);
                    return;
                default:
                    Perform(ref b, t, ref u, in rec, scope, in acts, chooser);
                    return;
            }
            if (called < 0)
            {
                Missed(ref b, t, ref u, u.Target, in rec);
                return;
            }
            if (rec.Effect == MoveEffect.MeFirst) b.At(u.User).Dflags |= Dflag.MeFirst;
            u.Cur = called;
            u.Called = true;
            u.Target = Defender(ref b, t, u.User, ScopeOf(in t.Moves[called], in b.At(u.User)), NoPos, true);
            b.Spots[u.User].Target = u.Target < 0 ? NoPos : (byte)u.Target;
        }
    }

    /// <summary>Nobody is left to use the move on. It costs its PP, but the user of Explosion doesn't faint.</summary>
    private static void NoTarget(ref Battle b, SimTables t, ref Use u, in MoveRec rec)
    {
        u.Shown = true;
        ref Mon m = ref b.At(u.User);
        Unlock(t, ref m);
        if (rec.Effect != MoveEffect.Rage) m.Vol3 &= ~Vol3.Raging;
    }

    private static void MarkUsed(SimTables t, ref Mon m, int slot)
    {
        for (int k = 0; k < m.NMoves; k++)
        {
            if (t.Moves[m.Moves[k]].Effect != MoveEffect.LastResort) continue;
            m.UsedMoves |= (byte)(1 << slot);
            break;
        }
    }

    /// <summary>
    /// The Metronome item counts uses in a row of the same move; a spread move counts once for each target.
    /// The turns on which a Pokémon is held to its move don't count.
    /// </summary>
    private static void CountMetronome(ref Battle b, SimTables t, ref Use u, in MoveRec rec)
    {
        ref Mon m = ref b.At(u.User);
        if (Item(t, in m) != ItemEffect.Metronome)
        {
            m.MetronomeCtr = 0;
            return;
        }
        if (u.Locked || rec.Effect == MoveEffect.Uproar) return;
        ushort id = (ushort)(u.Chosen + 1);
        m.MetronomeCtr = m.MetronomeMove == id ? (byte)Math.Min(m.MetronomeCtr + 1, 10) : (byte)0;
        m.MetronomeMove = id;
    }

    /// <summary>
    /// Start the charging turn of a two-turn move: the Pokémon is held to it. Returns false when the move
    /// skips the charge (Solar Beam in sun, Power Herb) and attacks at once.
    /// </summary>
    private static bool StartCharge(ref Battle b, SimTables t, int pos, int move, int slot)
    {
        byte kind = (byte)t.Moves[move].Arg;
        if (kind == Charge.SkullBash)
            ApplyStages(ref b, t, pos, EffectsStages(0, 1, 0, 0, 0, 0, 0), false);
        if (kind == Charge.Solar && WeatherNow(ref b, t) == WeatherCode.Sun) return false;
        if (Item(t, in b.At(pos)) == ItemEffect.PowerHerb)
        {
            UseUp(ref b, pos);
            return false;
        }
        ref Mon m = ref b.At(pos);
        SetChargeFlags(ref m, kind);
        LockTo(ref m, move, slot);
        return true;
    }

    /// <summary>The Pokémon is held to a move, which it used from <paramref name="slot"/>.</summary>
    private static void LockTo(ref Mon m, int move, int slot)
    {
        m.LockId = (ushort)(move + 1);
        m.LockMove = (byte)Math.Max(slot, 0);
    }

    /// <summary>
    /// The item held at <paramref name="pos"/> is used up: Recycle can bring it back there.
    /// </summary>
    private static void UseUp(ref Battle b, int pos)
    {
        ref Mon m = ref b.At(pos);
        m.ItemConsumed = 1;
        b.Sides[pos & 1].Recycled[pos >> 1] = m.Item;
    }

    /// <summary>Reasons for which the move fails before it gets to its target.</summary>
    private static bool ScriptFails(ref Battle b, SimTables t, ref Use u, in MoveRec rec, in U8X4 acts)
    {
        ref Mon m = ref b.At(u.User);
        if (rec.Has(MoveFlag.FirstTurnOnly) && !u.FirstTurn) return true;
        if (rec.Has(MoveFlag.AsleepOnly) && m.Status != StatusCode.Slp) return true;
        switch (rec.Effect)
        {
            // It was hit before it could attack.
            case MoveEffect.FocusPunch:
                return (m.Volatile & Vol.HitThisTurn) != 0;
            case MoveEffect.SuckerPunch:
                // It works on a Pokémon that has to Struggle.
                return b.Done(u.Target)
                       || (acts[u.Target] != Act.Struggle
                           && (Selected(ref b, t, u.Target, in acts) is not { } i || !t.Moves[i].IsDamaging()));
            case MoveEffect.SpitUp:
                return m.Stockpile == 0;
            // Arceus and Giratina keep what makes them what they are.
            case MoveEffect.Fling:
                return t.Usable(in m).Fling == 0 || m.Ability == t.Ids.Multitype || HoldsGriseousOrb(t, in m);
            case MoveEffect.Counter:
            case MoveEffect.MirrorCoat:
            case MoveEffect.MetalBurst:
            {
                ref Spot spot = ref b.Spots[u.User];
                int by = (rec.Effect switch
                {
                    MoveEffect.Counter => spot.LastPhysBy,
                    MoveEffect.MirrorCoat => spot.LastSpecBy,
                    _ => spot.LastDmgBy,
                }) - 1;
                if (by < 0 || (by & 1) == (u.User & 1)) return true;
                int drawn = Drawing(ref b, by & 1);
                u.Target = drawn >= 0 ? drawn : b.At(by).Alive() ? by : RandomFoe(ref b, u.User);
                if (u.Target < 0) return true;
                if (u.Slot >= 0 && Ability(t, in b.At(u.Target)) == AbilityEffect.Pressure)
                    m.Pp[u.Slot] = (byte)Math.Max(m.Pp[u.Slot] - 1, 0);
                return false;
            }
            default:
                return u.Target >= 0 && MoveFails(ref b, t, u.User, u.Target, in rec);
        }
    }

    /// <summary>It holds the Griseous Orb, which can't be taken from anyone.</summary>
    private static bool HoldsGriseousOrb(SimTables t, in Mon m)
    {
        if (!m.HasItem()) return false;
        ItemRec it = t.Item(m.Item);
        return it.Effect == ItemEffect.OrbBoost && it.Arg == TypeId.Ghost;
    }

    /// <summary>
    /// The move (index) that <paramref name="pos"/> is going to use this turn; null for a switch, Struggle or
    /// nothing.
    /// </summary>
    private static int? Selected(ref Battle b, SimTables t, int pos, in U8X4 acts)
    {
        ref Mon m = ref b.At(pos);
        byte a = acts[pos];
        if (!m.Alive() || (m.Dflags & Dflag.DraggedIn) != 0 || !Act.IsMove(a)) return null;
        if (m.LockId != 0) return LockedMove(in m);
        if ((m.Volatile & Vol.Encore) != 0 && m.Pp[m.EncoreMove] > 0) a = m.EncoreMove;
        return a < m.NMoves ? m.Moves[a] : null;
    }

    /// <summary>
    /// The move (index) that Metronome, Assist, Copycat, Mirror Move, Me First, Nature Power or Sleep Talk
    /// calls; −1: it fails.
    /// </summary>
    private static int CalledMove(
        ref Battle b, SimTables t, int pos, int target, in MoveRec rec, in U8X4 acts)
    {
        ref Mon me = ref b.At(pos);
        switch (rec.Effect)
        {
            case MoveEffect.Metronome:
            {
                // Any move but the no_call ones and (gen 4) the user's own.
                for (int attempt = 0; attempt < 32; attempt++)
                {
                    int i = t.Metronome[b.Below((uint)t.Metronome.Length)];
                    bool known = false;
                    for (int k = 0; k < me.NMoves; k++) known |= me.Moves[k] == i;
                    if (!known && Callable(ref b, t, pos, i)) return i;
                }
                return -1;
            }
            case MoveEffect.Assist:
            {
                ref Side s = ref b.Sides[pos & 1];
                int meIdx = s.Active[pos >> 1];
                Span<ushort> cands = stackalloc ushort[4 * MaxTeam];
                int n = 0;
                for (int k = 0; k < s.N; k++)
                {
                    if (k == meIdx) continue;
                    ref Mon m = ref s.Mons[k];
                    for (int j = 0; j < m.NMoves; j++)
                        if (Callable(ref b, t, pos, m.Moves[j]))
                            cands[n++] = m.Moves[j];
                }
                return n == 0 ? -1 : cands[(int)b.Below((uint)n)];
            }
            case MoveEffect.Copycat:
                return b.LastMove != 0 && Callable(ref b, t, pos, b.LastMove - 1) ? b.LastMove - 1 : -1;
            case MoveEffect.MirrorMove:
            {
                ref Spot spot = ref b.Spots[pos];
                int i = spot.Copied - 1;
                if (i < 0 && b.IsDoubles())
                {
                    Span<int> cands = stackalloc int[MaxPos];
                    int n = 0;
                    for (int q = 0; q < MaxPos; q++)
                        if (q != pos && spot.CopiedFrom[q] != 0)
                            cands[n++] = spot.CopiedFrom[q] - 1;
                    if (n > 0) i = cands[(int)RandBelow(ref b, (uint)n)];
                }
                if (i < 0) return -1;
                return t.Moves[i].Effect is MoveEffect.Transform
                    or MoveEffect.Mimic
                    or MoveEffect.Sketch
                    or MoveEffect.MirrorMove
                    or MoveEffect.Encore
                    or MoveEffect.Struggle
                    ? -1
                    : i;
            }
            case MoveEffect.MeFirst:
                // The target's move, if it hasn't moved and it's an attack.
                return !b.Done(target)
                       && Selected(ref b, t, target, in acts) is { } sel
                       && t.Moves[sel].IsDamaging()
                       && !t.Moves[sel].Has(MoveFlag.NoMeFirst)
                    ? sel
                    : -1;
            // Gen 4 link battles: Tri Attack.
            case MoveEffect.NaturePower:
                return t.Ids.TriAttack;
            case MoveEffect.SleepTalk:
                return SleepTalkPick(ref b, t, pos);
            default:
                return -1;
        }
    }

    /// <summary>
    /// The move Sleep Talk uses: a random one it may call (expected mode: the first damaging one). One the
    /// Pokémon couldn't choose now doesn't count, unless all it lacks is PP. −1: none.
    /// </summary>
    private static int SleepTalkPick(ref Battle b, SimTables t, int pos)
    {
        ref Mon m = ref b.At(pos);
        Span<int> cands = stackalloc int[4];
        int n = 0;
        for (int s = 0; s < m.NMoves; s++)
        {
            ref readonly MoveRec r = ref t.Moves[m.Moves[s]];
            if (r.Effect is MoveEffect.TwoTurn or MoveEffect.SleepTalk
                || r.Has(MoveFlag.NoSleepTalk)
                || r.Has(MoveFlag.Unimplemented)
                || (m.DisableCtr > 0 && m.DisableMove == s)
                || (m.TauntCtr > 0 && r.Category == Category.Status)
                || ((m.Volatile & Vol.Encore) != 0 && m.EncoreMove != s)
                || ChoiceLocked(t, in m, s)
                || MoveBlocked(ref b, t, pos, s))
            {
                continue;
            }
            if (Expected(ref b) && r.IsDamaging()) return m.Moves[s];
            cands[n++] = m.Moves[s];
        }
        if (n == 0) return -1;
        return Expected(ref b) ? cands[0] : cands[(int)b.Below((uint)n)];
    }

    /// <summary>
    /// The move didn't work on <paramref name="foe"/> (it missed, the target is protected or immune, or it
    /// failed): that ends a Rollout or Fury Cutter, and Jump Kick's user crashes.
    /// </summary>
    private static void Missed(ref Battle b, SimTables t, ref Use u, int foe, in MoveRec rec)
    {
        u.NoEffect = true;
        u.Shown = true;
        Unlock(t, ref b.At(u.User));
        if (foe >= 0 && rec.Has(MoveFlag.RecoilCrash)) Crash(ref b, t, u.User, foe, in rec);
    }

    /// <summary>
    /// Jump Kick or High Jump Kick failed (gen 4): its user takes half the damage the kick would have done,
    /// at most half the target's HP, and that much if the target is immune.
    /// </summary>
    private static void Crash(ref Battle b, SimTables t, int pos, int foe, in MoveRec rec)
    {
        bool isExpected = Expected(ref b);
        (uint power, byte ty) = PowerOf(ref b, t, pos, foe, in rec, rec.Power, rec.Type);
        ref Mon attacker = ref b.At(pos);
        ref Mon defender = ref b.At(foe);
        bool canCrit = !Damage.CritBlocked(t, in attacker, in defender) && b.Sides[foe & 1].LuckyChant == 0;
        var hit = new Hit
        {
            Power = power,
            Type = ty,
            Category = rec.Category,
            Crit = !isExpected && canCrit && b.Below(48) < Damage.CritRate48(Damage.CritStage(t, in attacker, in rec)),
            Roll = isExpected ? 0 : 85 + b.Below(16),
        };
        uint most = Damage.Divide(defender.MaxHp, 2);
        uint dmg = Damage.CalcDamage(ref b, t, pos, foe, in rec, in hit);
        IndirectDamage(ref b, t, pos, dmg == 0 ? most : Math.Clamp(dmg / 2, 1u, most));
    }

    /// <summary>Nothing can keep the move from reaching the target: No Guard, or Lock-On aimed at it.</summary>
    private static bool SureHit(ref Battle b, SimTables t, int pos, int foe) =>
        Ability(t, in b.At(pos)) == AbilityEffect.NoGuard
        || Ability(t, in b.At(foe)) == AbilityEffect.NoGuard
        || ((b.At(pos).Vol2 & Vol2.LockOn) != 0 && b.Spots[pos].LockOnTarget == foe);

    /// <summary>The target is underground, underwater or in the air, where the move doesn't reach it.</summary>
    private static bool OutOfReach(in Mon foe, in MoveRec rec)
    {
        uint reached = (rec.Has(MoveFlag.HitsUnderground) ? Vol.Underground : 0u)
                       | (rec.Has(MoveFlag.HitsFlying) ? Vol.InAir : 0u)
                       | (rec.Has(MoveFlag.HitsUnderwater) ? Vol.Underwater : 0u);
        return (foe.Volatile & Vol.SemiInvuln & ~reached) != 0;
    }

    /// <summary>
    /// Whether the move gets to <paramref name="foe"/> at all: Protect, being out of reach, and accuracy,
    /// which <paramref name="chance"/> returns in expected mode.
    /// </summary>
    private static bool Reaches(ref Battle b, SimTables t, int pos, int foe, in MoveRec rec, out uint chance)
    {
        chance = 100;
        uint acc = Damage.HitChance(ref b, t, pos, foe, in rec);
        b.At(pos).Vol2 &= ~Vol2.Micle;
        // Of the moves Protect doesn't stop, it does stop a Ghost's Curse.
        if ((b.At(foe).Volatile & Vol.Protect) != 0
            && (!rec.Has(MoveFlag.BypassProtect) || rec.Effect == MoveEffect.Curse))
        {
            return false;
        }
        if (OutOfReach(in b.At(foe), in rec) && !SureHit(ref b, t, pos, foe) && !ReachesAnyone(in rec)) return false;
        if (Expected(ref b))
        {
            chance = acc;
            return true;
        }
        return acc >= 100 || b.Below(100) < acc;
    }

    /// <summary>Status moves that work on a Pokémon that is out of reach.</summary>
    private static bool ReachesAnyone(in MoveRec rec) => rec.Effect is MoveEffect.Memento or MoveEffect.PsychUp;

    /// <summary>The move itself: a status move's effect, or an attack on each of its targets.</summary>
    private static void Perform(
        ref Battle b, SimTables t, ref Use u, in MoveRec rec, byte scope, in U8X4 acts, ISwitchChooser chooser)
    {
        int pos = u.User;
        bool explodes = rec.Effect == MoveEffect.Explode;
        // Explosion / Self-Destruct (gen 4): Damp on any active Pokémon stops the move outright; otherwise
        // the user faints whether or not it hits.
        if (explodes && Ability(t, in b.At(pos)) != AbilityEffect.MoldBreaker && DampIn(ref b, t))
        {
            Missed(ref b, t, ref u, -1, in rec);
            return;
        }
        // The item is gone before the move hits or misses.
        if (rec.Effect is MoveEffect.Fling or MoveEffect.NaturalGift)
        {
            (u.SpentPower, u.SpentType) = PowerOf(ref b, t, pos, u.Target, in rec, rec.Power, rec.Type);
            u.Spent = b.At(pos).Item;
            UseUp(ref b, pos);
        }
        switch (scope)
        {
            case Scope.Single:
            case Scope.RandomFoe:
            case Scope.Scripted:
                OnTarget(ref b, t, ref u, u.Target, in rec, in acts, chooser);
                break;
            case Scope.Foes:
            case Scope.Adjacent:
            {
                Span<int> order = stackalloc int[MaxPos];
                int n = 1;
                if (b.IsDoubles())
                    n = SpeedOrder(ref b, t, order);
                else
                    order[0] = u.Target;
                bool first = true;
                // It goes on even if the user faints on the way.
                for (int i = 0; i < n; i++)
                {
                    int q = order[i];
                    if (q == pos || !b.At(q).Alive() || (scope == Scope.Foes && (q & 1) == (pos & 1))) continue;
                    if (!first) CountMetronome(ref b, t, ref u, in rec);
                    first = false;
                    OnTarget(ref b, t, ref u, q, in rec, in acts, chooser);
                }
                break;
            }
            default:
            {
                int foe = scope is Scope.FoeSide or Scope.AllyOrSelf or Scope.Ally ? u.Target : pos ^ 1;
                if (rec.IsDamaging() || !DoStatusMove(ref b, t, pos, foe, in rec, u.Called ? null : u.Slot, chooser))
                {
                    Missed(ref b, t, ref u, -1, in rec);
                }
                else
                {
                    u.Landed = true;
                    u.Passed = rec.Effect is MoveEffect.BatonPass or MoveEffect.HealingWish;
                }
                NoteTarget(ref b, t, ref u, scope == Scope.FoeSide ? u.Target : pos, in rec);
                break;
            }
        }
        // Memento's user faints too, even if the move fails.
        if (explodes || rec.Effect == MoveEffect.Memento) b.At(pos).Hp = 0;
        if (rec.Effect == MoveEffect.SpitUp) ReleaseStockpile(ref b.At(pos));
    }

    private static bool DampIn(ref Battle b, SimTables t)
    {
        for (int p = 0; p < b.NPos(); p++)
            if (b.At(p).Alive() && Ability(t, in b.At(p)) == AbilityEffect.Damp)
                return true;
        return false;
    }

    /// <summary>The move on one of the Pokémon it is aimed at.</summary>
    private static void OnTarget(
        ref Battle b, SimTables t, ref Use u, int foe, in MoveRec rec, in U8X4 acts, ISwitchChooser chooser)
    {
        int pos = u.User;
        u.NoEffect = false;
        bool bonded = (b.At(foe).Volatile & Vol.DestinyBond) != 0;
        bool works = Reaches(ref b, t, pos, foe, in rec, out uint chance)
                     && (rec.IsDamaging()
                         ? Attack(ref b, t, ref u, foe, in rec, chance)
                         : DoStatusMove(ref b, t, pos, foe, in rec, u.Called ? null : u.Slot, chooser));
        if (works)
            u.Landed = true;
        else
            Missed(ref b, t, ref u, foe, in rec);
        bool leaves = works
                      && rec.Effect == MoveEffect.Pivot
                      && b.Sides[pos & 1].HasBench()
                      && b.Sides[(pos & 1) ^ 1].AliveCount() > 0;
        // U-turn: the held items that act after a move do so before the user leaves.
        if (leaves) AfterMoveItems(ref b, t, ref u);
        if (rec.IsDamaging() && !b.At(foe).Alive() && (foe & 1) != (pos & 1) && b.At(pos).Alive())
        {
            if (bonded) b.At(pos).Hp = 0;
            // The move that the user chose loses all its PP.
            if ((b.At(foe).Vol2 & Vol2.Grudge) != 0 && u.Slot >= 0) b.At(pos).Pp[u.Slot] = 0;
        }
        NoteTarget(ref b, t, ref u, foe, in rec);
        if (!leaves) return;
        u.Pivoted = true;
        if (!b.At(pos).Alive()) return;
        PursueLeaving(ref b, t, pos, in acts);
        if (!b.At(pos).Alive()) return;
        int k = chooser.Choose(ref b, t, pos);
        ref Side s = ref b.Sides[pos & 1];
        if (!s.IsActive(k) && s.Mons[k].Alive()) DoSwitch(ref b, t, pos, k);
    }

    /// <summary>
    /// What Mirror Move and Conversion 2 will know of the move that <paramref name="foe"/> was the target of.
    /// </summary>
    private static void NoteTarget(ref Battle b, SimTables t, ref Use u, int foe, in MoveRec rec)
    {
        if (foe < 0 || u.Stolen) return;
        ref Spot spot = ref b.Spots[foe];
        if (u.Shown && !t.Moves[u.Chosen].Has(MoveFlag.NoMirror))
        {
            spot.Copied = (ushort)(u.Chosen + 1);
            spot.CopiedFrom[u.User] = spot.Copied;
        }
        if (u.Succeeded && !u.NoEffect && IsAimed(ScopeOf(in rec, in b.At(u.User))))
        {
            spot.Conv2Move = (ushort)(u.Cur + 1);
            spot.Conv2Type = u.Spent != 0
                ? u.SpentType
                : PowerOf(ref b, t, u.User, foe, in rec, rec.Power, rec.Type).Item2;
        }
        else
        {
            spot.Conv2Move = 0;
        }
        ref Mon m = ref b.At(foe);
        if (Item(t, in m) != ItemEffect.Choice) m.ChoiceLock = 0xFF;
    }

    /// <summary>The Shell Bell heals its holder by the damage it did; the Life Orb takes its toll.</summary>
    private static void AfterMoveItems(ref Battle b, SimTables t, ref Use u)
    {
        int pos = u.User;
        if (!u.TookHp || !b.At(pos).Alive()) return;
        switch (Item(t, in b.At(pos)))
        {
            case ItemEffect.ShellBell:
                Heal(ref b, pos, Damage.Divide(u.BellDmg, 8));
                break;
            case ItemEffect.LifeOrb:
                IndirectDamage(ref b, t, pos, Damage.Divide(b.At(pos).MaxHp, 10));
                break;
        }
    }

    /// <summary>
    /// After a move: the items of its user, what it is held to now, and what the battle remembers of it.
    /// <paramref name="pos"/> is the Pokémon whose action it was (after U-turn or Baton Pass the one that
    /// came in: it counts as having used the move).
    /// </summary>
    private static void Finish(ref Battle b, SimTables t, int pos, ref Use u)
    {
        ref readonly MoveRec cur = ref t.Moves[u.Cur];
        if (!u.Pivoted && !u.Charging)
        {
            AfterMoveItems(ref b, t, ref u);
            ref Mon user = ref b.At(u.User);
            if (cur.Effect != MoveEffect.Rage)
                user.Vol3 &= ~Vol3.Raging;
            else if (u.Landed)
                user.Vol3 |= Vol3.Raging;
            if (user.Alive()) HoldTo(ref b, ref u, ref user, in cur);
        }
        // All hits of a move count as one attack for the Focus Sash and Focus Band.
        for (int q = 0; q < b.NPos(); q++) b.At(q).Vol3 &= ~Vol3.HangsOn;
        ref Mon m = ref b.At(pos);
        if (m.MetronomeCtr > 0 && u.NoEffect) m.MetronomeCtr -= 1;
        if (!u.Stolen)
        {
            if (u.Charging || u.Shown)
            {
                if (Item(t, in m) != ItemEffect.Choice)
                    m.ChoiceLock = 0xFF;
                // Not after Transform or Mimic replaced the move.
                else if (u.Slot >= 0 && !u.Pivoted && !u.Passed && (u.Locked || m.Moves[u.Slot] == u.Chosen))
                    m.ChoiceLock = (byte)u.Slot;
            }
            b.LastMove = u.Shown ? (ushort)(u.Chosen + 1) : (ushort)0;
            m.LastMoveId = u.Succeeded ? (ushort)(u.Chosen + 1) : (ushort)0;
            if (u.Shown) b.Spots[pos].Sketched = (ushort)(u.Chosen + 1);
            // Only Protect and Endure used turn after turn get less likely to work.
            if (t.Moves[u.Chosen].Effect is not (MoveEffect.Protect or MoveEffect.Endure)) m.ProtectCtr = 0;
        }
        CheckAbilities(ref b, t);
    }

    /// <summary>
    /// A hit with Outrage / Thrash / Petal Dance holds the user to it for 2-3 turns, one with Uproar for 3-6:
    /// only the first use costs PP, and <see cref="RampageTick"/> counts them down. Rollout / Ice Ball hold it
    /// for 5 uses, and a use that doesn't hit ends them.
    /// </summary>
    private static void HoldTo(ref Battle b, ref Use u, ref Mon m, in MoveRec cur)
    {
        if (!u.Landed) return;
        if (m.LockId != 0)
        {
            if (cur.Effect != MoveEffect.Rollout) return;
            m.LockCtr -= 1;
            if (m.LockCtr == 0) m.LockId = 0;
            return;
        }
        byte turns = cur.Effect switch
        {
            MoveEffect.Rollout => 4,
            MoveEffect.Uproar => (byte)(3 + RandBelow(ref b, 4)),
            MoveEffect.Rampage => (byte)(2 + RandBelow(ref b, 2)),
            _ => 0,
        };
        if (turns == 0) return;
        LockTo(ref m, u.Cur, u.Slot);
        m.LockCtr = turns;
    }
}
