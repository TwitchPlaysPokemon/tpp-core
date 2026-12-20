using System;
using System.Runtime.CompilerServices;
using static TPP.Matchmaker.Sim.BattleConst;

namespace TPP.Matchmaker.Sim;

/// <summary>Weights of the position evaluation (<see cref="Policy.Eval"/>).</summary>
public sealed record EvalWeights
{
    /// <summary>Bonus per living Pokémon.</summary>
    public int Alive { get; init; } = 250;
    /// <summary>Weight per 1/1000 of HP (1 = 1000 points for a full-health mon).</summary>
    public int Hp { get; init; } = 1;
    /// <summary>Penalty by status code (NONE, BRN, PAR, PSN, TOX, SLP, FRZ).</summary>
    public int[] Status { get; init; } = [0, 120, 150, 80, 150, 200, 250];
    public int OffStage { get; init; } = 40;
    public int DefStage { get; init; } = 25;
    public int SpeStage { get; init; } = 30;
    public int AccEvaStage { get; init; } = 20;
    public int Confused { get; init; } = 60;
    public int LeechSeed { get; init; } = 60;
    public int Substitute { get; init; } = 80;
    public int Screen { get; init; } = 40;
    public int StealthRock { get; init; } = 40;
    public int Spikes { get; init; } = 25;
    public int ToxicSpikes { get; init; } = 20;
    public int SpeedControl { get; init; } = 60;
    /// <summary>
    /// Scale for the best expected damage fraction (per 1000) the active can deal to the foe's active.
    /// </summary>
    public int Threat { get; init; } = 300;
    public int Perish { get; init; } = 150;
    public int Trapped { get; init; } = 40;
    public int Win { get; init; } = 100_000;
}

public sealed record PolicyConfig
{
    public uint Iters { get; init; } = 64;
    /// <summary>
    /// Doubles: candidate actions kept per Pokémon (at most <see cref="Policy.MaxKeep"/>) before the
    /// joint actions of each side are paired up.
    /// </summary>
    public int DoublesKeep { get; init; } = 4;
}

/// <summary>
/// Expected-value based switch-in chooser (used for forced replacements, U-turn and Baton Pass).
/// </summary>
public sealed class EvalChooser(EvalWeights weights) : ISwitchChooser
{
    public EvalWeights Weights { get; } = weights;

    /// <summary>Switch-in after U-turn / Baton Pass.</summary>
    public byte Choose(ref Battle b, SimTables t, int pos) =>
        b.PicksReplacement(pos, false)
            ? Policy.BestSwitchIn(ref b, t, Weights, pos)
            : Policy.FirstInOrder(ref b, pos);
}

/// <summary>Candidate (action, target) pairs of one Pokémon in doubles.</summary>
[InlineArray(2 * MaxActions)]
public struct PolicyCandX18
{
    private (byte, byte) _e0;
}

/// <summary>
/// The kept (action, target) candidates of every position: <c>[pos * Policy.MaxKeep + i]</c>.
/// </summary>
[InlineArray(MaxPos * Policy.MaxKeep)]
public struct PolicyCandX16
{
    private (byte, byte) _e0;
}

/// <summary>Joint actions of a side in doubles: an index into each slot's kept candidates.</summary>
[InlineArray(Policy.MaxKeep * Policy.MaxKeep)]
public struct PolicyJointX16
{
    private (int, int) _e0;
}

/// <summary>
/// Per-turn matrix-game policy: enumerate legal actions, evaluate every (blue action × red action) pair
/// with a deterministic expected-outcome simulation of the turn, solve the resulting zero-sum matrix with
/// RM+ regret matching (fixed point), and sample both players' actions.
/// </summary>
public static class Policy
{
    /// <summary>
    /// The chooser for the weights last used on this thread, kept so that the lookahead doesn't allocate
    /// one for every turn it tries.
    /// </summary>
    [ThreadStatic]
    private static EvalChooser? _chooser;

    private static EvalChooser ChooserFor(EvalWeights w)
    {
        EvalChooser? chooser = _chooser;
        if (chooser == null || !ReferenceEquals(chooser.Weights, w)) _chooser = chooser = new EvalChooser(w);
        return chooser;
    }

    /// <summary>Tie-break orders the lookahead averages over when speeds tie (else only the first).</summary>
    private static ReadOnlySpan<byte> BothOrders => new byte[] { 0, 1 };

    /// <summary>
    /// Best expected damage (per 1000 of the target's max HP, capped at 1000) the Pokémon at
    /// <paramref name="pos"/> can deal to an opposing active.
    /// </summary>
    private static int ThreatPermille(ref Battle b, SimTables t, int pos)
    {
        ref Mon mon = ref b.At(pos);
        if (!mon.Alive()) return 0;
        (I32X2 foes, int nf) = b.Foes(pos);
        uint best = 0;
        for (int fi = 0; fi < nf; fi++)
        {
            int f = foes[fi];
            ref Mon foe = ref b.At(f);
            if (!foe.Alive() || foe.MaxHp == 0) continue;
            for (int slot = 0; slot < mon.NMoves; slot++)
            {
                if (mon.Pp[slot] == 0) continue;
                ref readonly MoveRec rec = ref t.Moves[mon.Moves[slot]];
                // Future Sight counts once it is on its way (see SideValue).
                if (!rec.IsDamaging()
                    || rec.Effect == MoveEffect.FutureSight
                    || Mechanics.MoveFails(ref b, t, pos, f, in rec))
                {
                    continue;
                }
                (uint power, byte ty) = Mechanics.EffectivePower(ref b, t, pos, f, slot);
                if (Mechanics.AbilityStops(ref b, t, pos, f, in rec, ty)) continue;
                uint dmg = Damage.ExpectedDamage(ref b, t, pos, f, in rec, power, ty);
                uint frac = Math.Min(dmg * 1000 / (uint)foe.MaxHp, 1000u);
                best = Math.Max(best, frac);
            }
        }
        return (int)best;
    }

    private static int SideValue(ref Battle b, SimTables t, EvalWeights w, int s)
    {
        ref Side side = ref b.Sides[s];
        int v = 0;
        int benchedAlive = 0;
        for (int i = 0; i < side.N; i++)
        {
            ref Mon m = ref side.Mons[i];
            if (!m.Alive()) continue;
            v += w.Alive + (int)m.HpFracPermille() * w.Hp;
            v -= w.Status[Math.Min(m.Status, (byte)6)];
            if (!side.IsActive(i)) benchedAlive += 1;
        }
        int slots = b.IsDoubles() ? 2 : 1;
        for (int slot = 0; slot < slots; slot++)
        {
            int p = s | (slot << 1);
            ref Mon a = ref b.At(p);
            if (!a.Alive()) continue;
            v += (St(in a, Stage.Atk) + St(in a, Stage.SpA)) * w.OffStage;
            v += (St(in a, Stage.Def) + St(in a, Stage.SpD)) * w.DefStage;
            v += St(in a, Stage.Spe) * w.SpeStage;
            v += (St(in a, Stage.Acc) + St(in a, Stage.Eva)) * w.AccEvaStage;
            if ((a.Volatile & Vol.Confused) != 0) v -= w.Confused;
            if ((a.Volatile & Vol.LeechSeed) != 0) v -= w.LeechSeed;
            if ((a.Volatile & Vol.Substitute) != 0) v += w.Substitute;
            if ((a.Volatile & Vol.Trapped) != 0 || a.BindCtr > 0) v -= w.Trapped;
            if (a.PerishCtr > 0) v -= w.Perish;
            // Damage on its way is worth what it will take off, if it hits.
            if (side.FutureCtr[slot] > 0)
            {
                uint coming = (uint)side.FutureDmg[slot] * side.FutureAcc[slot] / 100;
                v -= (int)Math.Min(coming * 1000 / Math.Max(a.MaxHp, (ushort)1), a.HpFracPermille()) * w.Hp;
            }
            // Speed control is shared out over the living foes.
            (I32X2 foes, int nf) = b.Foes(p);
            int living = 0, outsped = 0;
            uint mySpe = Mechanics.EffectiveSpeed(ref b, t, p);
            for (int fi = 0; fi < nf; fi++)
            {
                int f = foes[fi];
                if (!b.At(f).Alive()) continue;
                living += 1;
                uint foeSpe = Mechanics.EffectiveSpeed(ref b, t, f);
                bool faster = b.TrickRoom > 0 ? mySpe < foeSpe : mySpe > foeSpe;
                if (faster) outsped += 1;
            }
            if (living > 0)
            {
                v += w.SpeedControl * outsped / living;
                v += ThreatPermille(ref b, t, p) * w.Threat / 1000;
            }
        }
        if (side.Reflect > 0) v += w.Screen;
        if (side.LightScreen > 0) v += w.Screen;
        int hazards = side.StealthRock * w.StealthRock
                      + side.Spikes * w.Spikes
                      + side.ToxicSpikes * w.ToxicSpikes;
        v -= hazards * benchedAlive;
        return v;

        static int St(in Mon a, int i) => Math.Clamp(a.Stages[i], (sbyte)-3, (sbyte)3);
    }

    /// <summary>
    /// Position evaluation from blue's perspective: how good the position is for what blue is trying to
    /// do. Under Defeatist that is losing, so the value is reversed.
    /// </summary>
    public static int Eval(ref Battle b, SimTables t, EvalWeights w)
    {
        int v = EvalToWin(ref b, t, w);
        return b.IsDefeatist() ? -v : v;
    }

    /// <summary>How good the position is for blue winning the battle.</summary>
    private static int EvalToWin(ref Battle b, SimTables t, EvalWeights w)
    {
        switch (b.Outcome)
        {
            case Outcome.Blue: return w.Win;
            case Outcome.Red: return -w.Win;
            case Outcome.Draw: return 0;
        }
        byte blueAlive = b.Sides[0].AliveCount();
        byte redAlive = b.Sides[1].AliveCount();
        if (blueAlive == 0 && redAlive == 0) return 0;
        if (redAlive == 0) return w.Win;
        if (blueAlive == 0) return -w.Win;
        return SideValue(ref b, t, w, 0) - SideValue(ref b, t, w, 1);
    }

    /// <summary>
    /// Legal actions for the Pokémon at <paramref name="pos"/>. Returns the action codes and their count.
    /// </summary>
    public static (U8X9, int) LegalActions(ref Battle b, SimTables t, int pos)
    {
        var @out = new U8X9();
        for (int i = 0; i < MaxActions; i++) @out[i] = Act.None;
        int n = 0;
        ref Side s = ref b.Sides[pos & 1];
        ref Mon mon = ref b.At(pos);
        if (mon.Alive())
        {
            if ((mon.Volatile & Vol.Recharge) != 0)
            {
                @out[0] = Act.Recharge;
                return (@out, 1);
            }
            if (mon.LockId != 0)
            {
                @out[0] = mon.LockMove;
                return (@out, 1);
            }
            byte pointless = Act.Struggle;
            for (int slot = 0; slot < mon.NMoves; slot++)
            {
                if (mon.Pp[slot] == 0 || Mechanics.MoveBlocked(ref b, t, pos, slot)) continue;
                if ((mon.Volatile & Vol.Encore) != 0 && mon.EncoreMove != (byte)slot) continue;
                if (mon.DisableCtr > 0 && mon.DisableMove == (byte)slot) continue;
                if (Mechanics.ChoiceLocked(t, in mon, slot)) continue;
                ref readonly MoveRec rec = ref t.Moves[mon.Moves[slot]];
                if (mon.TauntCtr > 0 && rec.Category == Category.Status) continue;
                // Moves that would do nothing are chosen only when no other move can be (Struggle needs every
                // move to be out of PP or barred): unmodelled status moves, Fake Out after the first turn,
                // and partner moves in singles or without a living ally.
                if (rec.Has(MoveFlag.Unimplemented)
                    || (rec.Has(MoveFlag.FirstTurnOnly) && (mon.Volatile & Vol.FirstTurn) == 0)
                    || (rec.Effect is MoveEffect.FollowMe or MoveEffect.HelpingHand
                        && !(b.Ally(pos) is int al && b.At(al).Alive())))
                {
                    if (pointless == Act.Struggle) pointless = (byte)slot;
                    continue;
                }
                @out[n] = (byte)slot;
                n += 1;
            }
            if (n == 0)
            {
                @out[0] = pointless;
                n = 1;
            }
        }
        if ((b.MaySwitchByChoice(pos) && Mechanics.CanSwitch(ref b, t, pos)) || !mon.Alive())
        {
            for (int k = 0; k < s.N; k++)
            {
                if (!s.IsActive(k) && s.Mons[k].Alive() && n < MaxActions)
                {
                    @out[n] = (byte)(Act.SwitchBase + k);
                    n += 1;
                }
            }
        }
        return (@out, n);
    }

    /// <summary>
    /// RM+ regret matching on an m×n zero-sum matrix (row maximises). Strategies are returned in Q16 fixed
    /// point (sum ≈ 65536). <paramref name="p"/> is a <paramref name="size"/>×<paramref name="size"/> matrix
    /// in row-major order; <paramref name="row"/> and <paramref name="col"/> have <paramref name="size"/>
    /// entries.
    /// </summary>
    public static void SolveMatrix(
        ReadOnlySpan<int> p, int size, int m, int n, uint iters, Span<uint> row, Span<uint> col)
    {
        Span<long> buffers = stackalloc long[8 * size];
        buffers.Clear();
        Span<long> regR = buffers.Slice(0, size);
        Span<long> regC = buffers.Slice(size, size);
        Span<long> sumR = buffers.Slice(2 * size, size);
        Span<long> sumC = buffers.Slice(3 * size, size);
        Span<long> sr = buffers.Slice(4 * size, size);
        Span<long> sc = buffers.Slice(5 * size, size);
        Span<long> uR = buffers.Slice(6 * size, size);
        Span<long> uC = buffers.Slice(7 * size, size);
        iters = Math.Max(iters, 1u);
        for (uint iter = 0; iter < iters; iter++)
        {
            Normalize(regR, m, sr);
            Normalize(regC, n, sc);
            // Row utilities (Q16).
            long v = 0;
            for (int i = 0; i < m; i++)
            {
                long u = 0;
                for (int j = 0; j < n; j++) u += sc[j] * p[i * size + j];
                uR[i] = u;
                v += sr[i] * u;
            }
            v >>= 16;
            for (int i = 0; i < m; i++) regR[i] = Math.Max(regR[i] + uR[i] - v, 0L);
            long wv = 0;
            for (int j = 0; j < n; j++)
            {
                long u = 0;
                for (int i = 0; i < m; i++) u -= sr[i] * p[i * size + j];
                uC[j] = u;
                wv += sc[j] * u;
            }
            wv >>= 16;
            for (int j = 0; j < n; j++) regC[j] = Math.Max(regC[j] + uC[j] - wv, 0L);
            for (int i = 0; i < m; i++) sumR[i] += sr[i];
            for (int j = 0; j < n; j++) sumC[j] += sc[j];
        }
        for (int i = 0; i < size; i++)
        {
            row[i] = i < m ? (uint)(sumR[i] / iters) : 0u;
            col[i] = i < n ? (uint)(sumC[i] / iters) : 0u;
        }
    }

    private static void Normalize(ReadOnlySpan<long> reg, int n, Span<long> @out)
    {
        long total = 0;
        for (int i = 0; i < n; i++) total += reg[i];
        if (total <= 0)
        {
            long each = 65536 / (long)n;
            for (int i = 0; i < n; i++) @out[i] = each;
        }
        else
        {
            for (int i = 0; i < n; i++) @out[i] = reg[i] * 65536 / total;
        }
    }

    /// <summary>Sample an index from a Q16 strategy.</summary>
    public static int Sample(ref Battle b, ReadOnlySpan<uint> strat, int n)
    {
        ulong total = 0;
        for (int i = 0; i < n; i++) total += strat[i];
        if (total == 0) return 0;
        ulong r = (b.NextU32() * total) >> 32;
        ulong acc = 0;
        for (int i = 0; i < n; i++)
        {
            acc += strat[i];
            if (r < acc) return i;
        }
        return n - 1;
    }

    /// <summary>
    /// The first living benched Pokémon in starting order (the Pokémon itself if there is none).
    /// </summary>
    public static byte FirstInOrder(ref Battle b, int pos)
    {
        ref Side s = ref b.Sides[pos & 1];
        for (int k = 0; k < s.N; k++)
            if (!s.IsActive(k) && s.Mons[k].Alive())
                return (byte)k;
        return s.Active[pos >> 1];
    }

    /// <summary>
    /// Replacement for the fainted Pokémon at <paramref name="pos"/>: the side's pick, or starting order
    /// when the rules (switching off / special, no inputs) take the choice away.
    /// </summary>
    public static byte ChooseReplacement(ref Battle b, SimTables t, EvalWeights w, int pos)
    {
        if (!b.PicksReplacement(pos, true)) return FirstInOrder(ref b, pos);
        int foe = pos ^ 1;
        if (b.IsDoubles() && !Mechanics.NeedsReplacement(ref b, foe)) foe ^= 2;
        return BestSwitchIn(ref b, t, w, pos, Mechanics.NeedsReplacement(ref b, foe) ? foe : null);
    }

    /// <summary>
    /// Evaluation with team index <paramref name="k"/> in at <paramref name="pos"/>, averaged over the
    /// replacements the foe at <paramref name="foePos"/> may bring in at the same time.
    /// </summary>
    private static int AverageAgainst(ref Battle b, SimTables t, EvalWeights w, int pos, int k, int foePos)
    {
        ref Side foes = ref b.Sides[foePos & 1];
        bool picks = b.PicksReplacement(foePos, true);
        int first = FirstInOrder(ref b, foePos);
        long total = 0;
        int n = 0;
        ReadOnlySpan<int> entering = [pos, foePos];
        for (int j = 0; j < foes.N; j++)
        {
            if (foes.IsActive(j) || !foes.Mons[j].Alive() || (!picks && j != first)) continue;
            Battle copy = b;
            Mechanics.SwitchIn(ref copy, t, pos, k);
            Mechanics.SwitchIn(ref copy, t, foePos, j);
            Mechanics.EnterTogether(ref copy, t, entering);
            total += Eval(ref copy, t, w);
            n += 1;
        }
        return (int)(total / n);
    }

    /// <summary>
    /// Best switch-in for <paramref name="pos"/> by evaluating each candidate after switching in. If a foe
    /// is being replaced at the same time (<paramref name="against"/>: its position), neither side sees the
    /// other's choice, so a candidate is worth its average against everyone who could come in there.
    /// </summary>
    public static byte BestSwitchIn(ref Battle b, SimTables t, EvalWeights w, int pos, int? against = null)
    {
        ref Side s = ref b.Sides[pos & 1];
        bool found = false;
        int bestV = 0;
        byte bestK = 0;
        for (int k = 0; k < s.N; k++)
        {
            if (s.IsActive(k) || !s.Mons[k].Alive()) continue;
            Battle copy = b;
            copy.Mode = Mode.Expected;
            int v;
            if (against is { } f)
            {
                v = AverageAgainst(ref copy, t, w, pos, k, f);
            }
            else
            {
                Mechanics.DoSwitch(ref copy, t, pos, k);
                v = Eval(ref copy, t, w);
            }
            if ((pos & 1) == 1) v = -v;
            if (!found || v > bestV)
            {
                found = true;
                bestV = v;
                bestK = (byte)k;
            }
        }
        return found ? bestK : s.Active[pos >> 1];
    }

    /// <summary>Choose this turn's actions for both sides.</summary>
    public static U8X2 ChooseActions(ref Battle b, SimTables t, EvalWeights w, PolicyConfig cfg)
    {
        if (b.AnyRandom()) return ChooseSinglesVsRandom(ref b, t, w, cfg);
        (U8X9 ra, int rn) = LegalActions(ref b, t, 0);
        (U8X9 ca, int cn) = LegalActions(ref b, t, 1);
        var result = new U8X2();
        if (rn == 1 && cn == 1)
        {
            result[0] = ra[0];
            result[1] = ca[0];
            return result;
        }
        EvalChooser chooser = ChooserFor(w);
        // When the actives' speeds tie, the lookahead would otherwise always let one
        // side move first; average both orders so the model stays symmetric.
        bool tie = Mechanics.EffectiveSpeed(ref b, t, 0) == Mechanics.EffectiveSpeed(ref b, t, 1);
        ReadOnlySpan<byte> orders = tie ? BothOrders : BothOrders.Slice(0, 1);
        Span<int> payoff = stackalloc int[MaxActions * MaxActions];
        payoff.Clear();
        for (int i = 0; i < rn; i++)
        {
            for (int j = 0; j < cn; j++)
            {
                long total = 0;
                foreach (byte tb in orders)
                {
                    Battle copy = b;
                    copy.Mode = Mode.Expected;
                    copy.TieBreak = tb;
                    var acts = new U8X2();
                    acts[0] = ra[i];
                    acts[1] = ca[j];
                    Mechanics.ExecuteTurn(ref copy, t, acts, chooser);
                    total += Eval(ref copy, t, w);
                }
                payoff[i * MaxActions + j] = (int)(total / orders.Length);
            }
        }
        if (rn == 1)
        {
            // Column player picks its pure best response.
            int bj = 0;
            for (int j = 1; j < cn; j++)
                if (payoff[j] < payoff[bj])
                    bj = j;
            result[0] = ra[0];
            result[1] = ca[bj];
            return result;
        }
        if (cn == 1)
        {
            int bi = 0;
            for (int i = 1; i < rn; i++)
                if (payoff[i * MaxActions] > payoff[bi * MaxActions])
                    bi = i;
            result[0] = ra[bi];
            result[1] = ca[0];
            return result;
        }
        Span<uint> row = stackalloc uint[MaxActions];
        Span<uint> col = stackalloc uint[MaxActions];
        SolveMatrix(payoff, MaxActions, rn, cn, cfg.Iters, row, col);
        int si = Sample(ref b, row, rn);
        int sj = Sample(ref b, col, cn);
        result[0] = ra[si];
        result[1] = ca[sj];
        return result;
    }

    /// <summary>Choose this turn's actions for every position, in either format.</summary>
    public static Turn ChooseTurn(ref Battle b, SimTables t, EvalWeights w, PolicyConfig cfg)
    {
        if (b.IsDoubles()) return ChooseDoubles(ref b, t, w, cfg);
        U8X2 acts = ChooseActions(ref b, t, w, cfg);
        return Turn.Singles(acts[0], acts[1]);
    }

    /// <summary>Most candidate actions kept per Pokémon in doubles.</summary>
    public const int MaxKeep = 4;
    /// <summary>Joint actions per side in doubles.</summary>
    private const int MaxJoint = MaxKeep * MaxKeep;
    /// <summary>Candidate (action, target) pairs per Pokémon: every move at both foes, plus switches.</summary>
    private const int MaxCands = 2 * MaxActions;

    /// <summary>
    /// Every legal (action, target) pair for the Pokémon at <paramref name="pos"/> in doubles.
    /// Single-target moves are offered at each living foe; ally targets are not considered. A Pokémon with
    /// nothing to do gets one <c>NONE</c> action.
    /// </summary>
    private static (PolicyCandX18, int) DoublesCandidates(ref Battle b, SimTables t, int pos)
    {
        var @out = new PolicyCandX18();
        for (int i = 0; i < MaxCands; i++) @out[i] = (Act.None, NoPos);
        (U8X9 acts, int n) = LegalActions(ref b, t, pos);
        if (n == 0 || !b.At(pos).Alive() && !AnySwitch(in acts, n)) return (@out, 1);
        ref Mon mon = ref b.At(pos);
        (I32X2 foes, int nf) = b.Foes(pos);
        byte defaultTgt = (byte)(nf > 0 ? foes[0] : pos ^ 1);
        int k = 0;
        for (int ai = 0; ai < n; ai++)
        {
            byte a = acts[ai];
            bool pickTarget = false;
            if (Act.IsMove(a))
            {
                ref readonly MoveRec rec = ref t.Moves[mon.Moves[a]];
                pickTarget = Scope.NeedsTarget(rec.Scope) && !rec.Has(MoveFlag.SelfTarget);
            }
            if (pickTarget && nf > 1)
            {
                for (int fi = 0; fi < nf; fi++)
                {
                    @out[k] = (a, (byte)foes[fi]);
                    k += 1;
                }
            }
            else
            {
                @out[k] = (a, defaultTgt);
                k += 1;
            }
            if (pickTarget && AllyTargetUseful(ref b, t, pos, a) && k < MaxCands)
            {
                @out[k] = (a, (byte)(pos ^ 2));
                k += 1;
            }
        }
        return (@out, k);

        static bool AnySwitch(in U8X9 acts, int n)
        {
            for (int i = 0; i < n; i++)
                if (Act.IsSwitch(acts[i]))
                    return true;
            return false;
        }
    }

    /// <summary>
    /// Whether aiming move slot <paramref name="a"/> of <paramref name="pos"/> at its ally can help, so the
    /// ally is worth offering as a target (the evaluation then decides): attacking an ally whose ability
    /// absorbs the move's type (Water / Volt Absorb, Dry Skin, Motor Drive, Flash Fire), or Swagger /
    /// Flatter, Pain Split and Psych Up. Other moves would only hurt the ally, so they aren't offered.
    /// </summary>
    private static bool AllyTargetUseful(ref Battle b, SimTables t, int pos, byte a)
    {
        ref Mon ally = ref b.At(pos ^ 2);
        if (!ally.Alive() || !Act.IsMove(a)) return false;
        ref Mon mon = ref b.At(pos);
        ref readonly MoveRec rec = ref t.Moves[mon.Moves[a]];
        // Playing to lose, hurting the ally is the point.
        if (b.IsDefeatist() && rec.IsDamaging()) return true;
        switch (rec.Effect)
        {
            case MoveEffect.PainSplit or MoveEffect.PsychUp:
                return true;
            case MoveEffect.Confuse when rec.Category == Category.Status:
                return true;
        }
        if (!rec.IsDamaging() || t.AbilityOf(in mon).Effect == AbilityEffect.MoldBreaker) return false;
        return Mechanics.AbsorbsMove(t, in ally, in rec, mon.MoveType[a]);
    }

    /// <summary>
    /// Value for <paramref name="pos"/>'s side of playing <paramref name="turn"/> from
    /// <paramref name="b"/>, by expected-mode lookahead.
    /// </summary>
    private static int TurnValue(ref Battle b, SimTables t, EvalWeights w, in Turn turn, int pos)
    {
        EvalChooser chooser = ChooserFor(w);
        Battle copy = b;
        copy.Mode = Mode.Expected;
        copy.TieBreak = (byte)(pos & 1);
        Mechanics.RunTurn(ref copy, t, in turn, chooser);
        int v = Eval(ref copy, t, w);
        return (pos & 1) == 1 ? -v : v;
    }

    /// <summary>
    /// Prune the candidates of each position in <paramref name="positions"/> to the best
    /// <paramref name="keep"/>. <paramref name="base"/> holds the actions of every other position (idle, or
    /// a random side's sampled choice). Each candidate is scored twice: once with the other pruned positions
    /// idle, then against the profile where each of them plays its best first-round candidate (so Protect,
    /// Helping Hand and target choice get credit). The best by the second score survive.
    /// </summary>
    private static (PolicyCandX16, I32X4) PruneCandidates(
        ref Battle b, SimTables t, EvalWeights w, int keep, ReadOnlySpan<int> positions, in Turn @base)
    {
        // cands[p * MaxCands + i]
        Span<(byte, byte)> cands = stackalloc (byte, byte)[MaxPos * MaxCands];
        cands.Fill((Act.None, NoPos));
        Span<int> ncand = stackalloc int[MaxPos];
        ncand.Clear();
        Span<(int, int)> scored = stackalloc (int, int)[MaxCands];
        foreach (int p in positions)
        {
            (PolicyCandX18 c, int n) = DoublesCandidates(ref b, t, p);
            for (int i = 0; i < MaxCands; i++) cands[p * MaxCands + i] = c[i];
            ncand[p] = n;
        }
        // Stage 1: the other pruned positions idle.
        Turn greedy = @base;
        foreach (int p in positions)
        {
            (int, int) best = (int.MinValue, 0);
            if (ncand[p] > 1)
            {
                for (int i = 0; i < ncand[p]; i++)
                {
                    Turn turn = @base;
                    turn.Acts[p] = cands[p * MaxCands + i].Item1;
                    turn.Tgts[p] = cands[p * MaxCands + i].Item2;
                    int v = TurnValue(ref b, t, w, in turn, p);
                    if (v > best.Item1) best = (v, i);
                }
            }
            greedy.Acts[p] = cands[p * MaxCands + best.Item2].Item1;
            greedy.Tgts[p] = cands[p * MaxCands + best.Item2].Item2;
        }
        // Stage 2: against everyone's greedy choice; keep the best few.
        var kept = new PolicyCandX16();
        for (int i = 0; i < MaxPos * MaxKeep; i++) kept[i] = (Act.None, NoPos);
        var nkept = new I32X4();
        foreach (int p in positions)
        {
            int n = ncand[p];
            if (n <= 1)
            {
                kept[p * MaxKeep] = cands[p * MaxCands];
                nkept[p] = 1;
                continue;
            }
            for (int i = 0; i < n; i++)
            {
                Turn turn = greedy;
                turn.Acts[p] = cands[p * MaxCands + i].Item1;
                turn.Tgts[p] = cands[p * MaxCands + i].Item2;
                scored[i] = (TurnValue(ref b, t, w, in turn, p), i);
            }
            // Highest score first; ties keep the candidate order.
            for (int i = 1; i < n; i++)
            {
                (int, int) x = scored[i];
                int j = i - 1;
                while (j >= 0 && (scored[j].Item1 < x.Item1
                                  || (scored[j].Item1 == x.Item1 && scored[j].Item2 > x.Item2)))
                {
                    scored[j + 1] = scored[j];
                    j -= 1;
                }
                scored[j + 1] = x;
            }
            int k = Math.Min(keep, n);
            for (int j = 0; j < k; j++) kept[p * MaxKeep + j] = cands[p * MaxCands + scored[j].Item2];
            nkept[p] = k;
        }
        return (kept, nkept);
    }

    /// <summary>
    /// Joint (slot 0, slot 1) actions of <paramref name="side"/> from the kept candidates, never both
    /// switching to the same Pokémon.
    /// </summary>
    private static (PolicyJointX16, int) JointActions(in PolicyCandX16 kept, in I32X4 nkept, int side)
    {
        var joint = new PolicyJointX16();
        int n = 0;
        int p0 = side, p1 = side | 2;
        for (int i = 0; i < nkept[p0]; i++)
        {
            for (int j = 0; j < nkept[p1]; j++)
            {
                byte a0 = kept[p0 * MaxKeep + i].Item1, a1 = kept[p1 * MaxKeep + j].Item1;
                if (Act.IsSwitch(a0) && a0 == a1) continue;
                joint[n] = (i, j);
                n += 1;
            }
        }
        if (n == 0)
        {
            joint[0] = (0, 0);
            n = 1;
        }
        return (joint, n);
    }

    /// <summary>Write <paramref name="side"/>'s joint action <c>(i, j)</c> into <paramref name="turn"/>.</summary>
    private static void SetJoint(ref Turn turn, in PolicyCandX16 kept, int side, (int, int) ij)
    {
        int p0 = side, p1 = side | 2;
        turn.Acts[p0] = kept[p0 * MaxKeep + ij.Item1].Item1;
        turn.Tgts[p0] = kept[p0 * MaxKeep + ij.Item1].Item2;
        turn.Acts[p1] = kept[p1 * MaxKeep + ij.Item2].Item1;
        turn.Tgts[p1] = kept[p1 * MaxKeep + ij.Item2].Item2;
    }

    /// <summary>
    /// Whether a blue and a red active tie on speed (the lookahead then averages both tie-break orders).
    /// </summary>
    private static bool DoublesSpeedTie(ref Battle b, SimTables t)
    {
        for (int x = 0; x <= 2; x += 2)
        {
            if (!(Speed(ref b, t, x) > 0)) continue;
            for (int y = 1; y <= 3; y += 2)
                if (Speed(ref b, t, x) == Speed(ref b, t, y))
                    return true;
        }
        return false;

        static uint Speed(ref Battle b, SimTables t, int p) =>
            b.At(p).Alive() ? Mechanics.EffectiveSpeed(ref b, t, p) : 0u;
    }

    /// <summary>
    /// Blue's evaluation after <paramref name="turn"/>, averaged over the given tie-break orders.
    /// </summary>
    private static long Lookahead(
        ref Battle b, SimTables t, EvalWeights w, in Turn turn, ReadOnlySpan<byte> orders)
    {
        EvalChooser chooser = ChooserFor(w);
        long total = 0;
        foreach (byte tb in orders)
        {
            Battle copy = b;
            copy.Mode = Mode.Expected;
            copy.TieBreak = tb;
            Mechanics.RunTurn(ref copy, t, in turn, chooser);
            total += Eval(ref copy, t, w);
        }
        return total / orders.Length;
    }

    /// <summary>
    /// The turn in which blue plays its joint action <paramref name="bi"/> and red its joint action
    /// <paramref name="rj"/>.
    /// </summary>
    private static Turn MakeJointTurn(
        in PolicyCandX16 kept, in PolicyJointX16 blue, in PolicyJointX16 red, int bi, int rj)
    {
        Turn turn = Turn.None;
        SetJoint(ref turn, in kept, 0, blue[bi]);
        SetJoint(ref turn, in kept, 1, red[rj]);
        return turn;
    }

    /// <summary>
    /// Doubles: prune each Pokémon's candidates, pair them up into joint actions per side, then solve the
    /// side-vs-side matrix game like singles. Sides without inputs play random moves instead (see
    /// <see cref="SampleRandom"/>).
    /// </summary>
    private static Turn ChooseDoubles(ref Battle b, SimTables t, EvalWeights w, PolicyConfig cfg)
    {
        if (b.AnyRandom()) return ChooseDoublesVsRandom(ref b, t, w, cfg);
        int keep = Math.Clamp(cfg.DoublesKeep, 1, MaxKeep);
        Span<int> positions = stackalloc int[4] { 0, 1, 2, 3 };
        Turn none = Turn.None;
        (PolicyCandX16 kept, I32X4 nkept) = PruneCandidates(ref b, t, w, keep, positions, in none);
        (PolicyJointX16 blue, int rn) = JointActions(in kept, in nkept, 0);
        (PolicyJointX16 red, int cn) = JointActions(in kept, in nkept, 1);
        if (rn == 1 && cn == 1) return MakeJointTurn(in kept, in blue, in red, 0, 0);
        ReadOnlySpan<byte> orders = DoublesSpeedTie(ref b, t) ? BothOrders : BothOrders.Slice(0, 1);
        Span<int> payoff = stackalloc int[MaxJoint * MaxJoint];
        payoff.Clear();
        for (int i = 0; i < rn; i++)
        {
            for (int j = 0; j < cn; j++)
            {
                Turn turn = MakeJointTurn(in kept, in blue, in red, i, j);
                payoff[i * MaxJoint + j] = (int)Lookahead(ref b, t, w, in turn, orders);
            }
        }
        if (rn == 1)
        {
            // The first of the lowest payoffs.
            int bj = 0;
            for (int j = 1; j < cn; j++)
                if (payoff[j] < payoff[bj])
                    bj = j;
            return MakeJointTurn(in kept, in blue, in red, 0, bj);
        }
        if (cn == 1)
        {
            // The first of the highest payoffs.
            int bi = 0;
            for (int i = 1; i < rn; i++)
                if (payoff[i * MaxJoint] > payoff[bi * MaxJoint])
                    bi = i;
            return MakeJointTurn(in kept, in blue, in red, bi, 0);
        }
        Span<uint> row = stackalloc uint[MaxJoint];
        Span<uint> col = stackalloc uint[MaxJoint];
        SolveMatrix(payoff, MaxJoint, rn, cn, cfg.Iters, row, col);
        int si = Sample(ref b, row, rn);
        int sj = Sample(ref b, col, cn);
        return MakeJointTurn(in kept, in blue, in red, si, sj);
    }

    /// <summary>Random-side samples the expert side's joint actions are scored against.</summary>
    private const int RandomSamples = 8;

    /// <summary>
    /// Doubles with at least one side without inputs. A random side samples its moves; an expert side plays
    /// its best response to the random side's move distribution, estimated from
    /// <see cref="RandomSamples"/> sampled turns.
    /// </summary>
    private static Turn ChooseDoublesVsRandom(ref Battle b, SimTables t, EvalWeights w, PolicyConfig cfg)
    {
        int e = -1;
        for (int s = 0; s < 2; s++)
        {
            if (!b.IsRandom(s))
            {
                e = s;
                break;
            }
        }
        if (e < 0)
        {
            Turn all = Turn.None;
            for (int p = 0; p < MaxPos; p++)
            {
                (byte a, byte tg) = SampleRandom(ref b, t, p);
                all.Acts[p] = a;
                all.Tgts[p] = tg;
            }
            return all;
        }
        int r = 1 - e;
        Span<Turn> samples = stackalloc Turn[RandomSamples];
        samples.Fill(Turn.None);
        Span<int> randomPositions = stackalloc int[2] { r, r | 2 };
        Span<int> expertPositions = stackalloc int[2] { e, e | 2 };
        for (int si = 0; si < RandomSamples; si++)
        {
            foreach (int p in randomPositions)
            {
                (byte a, byte tg) = SampleRandom(ref b, t, p);
                samples[si].Acts[p] = a;
                samples[si].Tgts[p] = tg;
            }
        }
        int keep = Math.Clamp(cfg.DoublesKeep, 1, MaxKeep);
        (PolicyCandX16 kept, I32X4 nkept) = PruneCandidates(ref b, t, w, keep, expertPositions, in samples[0]);
        (PolicyJointX16 joint, int nj) = JointActions(in kept, in nkept, e);
        int best = 0;
        if (nj > 1)
        {
            ReadOnlySpan<byte> orders = DoublesSpeedTie(ref b, t) ? BothOrders : BothOrders.Slice(0, 1);
            long bestV = long.MinValue;
            for (int i = 0; i < nj; i++)
            {
                long v = 0;
                for (int si = 0; si < RandomSamples; si++)
                {
                    Turn sampled = samples[si];
                    SetJoint(ref sampled, in kept, e, joint[i]);
                    v += Lookahead(ref b, t, w, in sampled, orders);
                }
                if (e == 1) v = -v;
                if (v > bestV)
                {
                    bestV = v;
                    best = i;
                }
            }
        }
        // The random side's actual choice is a fresh draw.
        Turn turn = Turn.None;
        foreach (int p in randomPositions)
        {
            (byte a, byte tg) = SampleRandom(ref b, t, p);
            turn.Acts[p] = a;
            turn.Tgts[p] = tg;
        }
        SetJoint(ref turn, in kept, e, joint[best]);
        return turn;
    }

    /// <summary>
    /// The moves a Pokémon without inputs picks from, each equally likely: every move with PP that the game
    /// accepts (tpp re-rolls rejected moves), including moves that will just fail. No voluntary switches.
    /// </summary>
    public static (U8X4, int) RandomActions(ref Battle b, SimTables t, int pos)
    {
        var @out = new U8X4();
        for (int i = 0; i < 4; i++) @out[i] = Act.None;
        ref Mon mon = ref b.At(pos);
        if (!mon.Alive()) return (@out, 0);
        if ((mon.Volatile & Vol.Recharge) != 0)
        {
            @out[0] = Act.Recharge;
            return (@out, 1);
        }
        if (mon.LockId != 0)
        {
            @out[0] = mon.LockMove;
            return (@out, 1);
        }
        int n = 0;
        for (int slot = 0; slot < mon.NMoves; slot++)
        {
            if (mon.Pp[slot] == 0 || Mechanics.MoveBlocked(ref b, t, pos, slot)) continue;
            if ((mon.Volatile & Vol.Encore) != 0 && mon.EncoreMove != (byte)slot) continue;
            if (mon.DisableCtr > 0 && mon.DisableMove == (byte)slot) continue;
            if (Mechanics.ChoiceLocked(t, in mon, slot)) continue;
            ref readonly MoveRec rec = ref t.Moves[mon.Moves[slot]];
            if (mon.TauntCtr > 0 && rec.Category == Category.Status) continue;
            @out[n] = (byte)slot;
            n += 1;
        }
        if (n == 0)
        {
            @out[0] = Act.Struggle;
            n = 1;
        }
        return (@out, n);
    }

    /// <summary>
    /// Target of a random side's single-target move in doubles, by tpp's inputless weights: ally 2a (if
    /// alive), each foe slot 100 − a, where a is the match's <c>ally_hit</c>. A fainted foe is redirected to
    /// its partner by the engine.
    /// </summary>
    private static byte RandomTarget(ref Battle b, int pos)
    {
        uint a = Math.Min(b.AllyHit, (byte)100);
        uint allyW = b.At(pos ^ 2).Alive() ? 2 * a : 0u;
        uint foeW = 100 - a;
        uint total = allyW + 2 * foeW;
        if (total == 0) return (byte)(pos ^ 1);
        uint r = b.Below(total);
        int tg;
        if (r < allyW) tg = pos ^ 2;
        else if (r < allyW + foeW) tg = pos ^ 1;
        else tg = pos ^ 3;
        return (byte)tg;
    }

    /// <summary>Draw the action (and target) of a Pokémon without inputs.</summary>
    public static (byte, byte) SampleRandom(ref Battle b, SimTables t, int pos)
    {
        (U8X4 opts, int n) = RandomActions(ref b, t, pos);
        if (n == 0) return (Act.None, NoPos);
        byte a = n == 1 ? opts[0] : opts[(int)b.Below((uint)n)];
        bool single = b.IsDoubles()
                      && Act.IsMove(a)
                      && Scope.NeedsTarget(t.Moves[b.At(pos).Moves[a]].Scope);
        byte tgt = single ? RandomTarget(ref b, pos) : (byte)(pos ^ 1);
        return (a, tgt);
    }

    /// <summary>
    /// Singles with at least one side without inputs: random sides sample their move; an expert side plays
    /// its best response to the uniform move choice.
    /// </summary>
    private static U8X2 ChooseSinglesVsRandom(ref Battle b, SimTables t, EvalWeights w, PolicyConfig cfg)
    {
        var @out = new U8X2();
        @out[0] = Act.None;
        @out[1] = Act.None;
        int e = -1;
        for (int s = 0; s < 2; s++)
        {
            if (!b.IsRandom(s))
            {
                e = s;
                break;
            }
        }
        if (e >= 0)
        {
            int r = 1 - e;
            (U8X9 ea, int en) = LegalActions(ref b, t, e);
            (U8X4 ra, int rn) = RandomActions(ref b, t, r);
            @out[e] = ea[0];
            if (en > 1 && rn > 0)
            {
                bool tie = Mechanics.EffectiveSpeed(ref b, t, 0) == Mechanics.EffectiveSpeed(ref b, t, 1);
                ReadOnlySpan<byte> orders = tie ? BothOrders : BothOrders.Slice(0, 1);
                long bestV = long.MinValue;
                for (int ai = 0; ai < en; ai++)
                {
                    byte a = ea[ai];
                    long v = 0;
                    for (int xi = 0; xi < rn; xi++)
                    {
                        byte x = ra[xi];
                        var acts = new U8X2();
                        acts[0] = a;
                        acts[1] = a;
                        acts[r] = x;
                        Turn turn = Turn.Singles(acts[0], acts[1]);
                        v += Lookahead(ref b, t, w, in turn, orders);
                    }
                    if (e == 1) v = -v;
                    if (v > bestV)
                    {
                        bestV = v;
                        @out[e] = a;
                    }
                }
            }
        }
        for (int s = 0; s < 2; s++)
            if (b.IsRandom(s))
                @out[s] = SampleRandom(ref b, t, s).Item1;
        return @out;
    }
}
