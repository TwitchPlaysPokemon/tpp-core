using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;

namespace TPP.Matchmaker.Sim;

public sealed record SimConfig
{
    public EvalWeights Weights { get; init; } = new();
    public PolicyConfig Policy { get; init; } = new();
}

/// <summary>
/// Called by <see cref="BattleRunner.RunBattleTraced"/> after every turn with the battle as it stood when
/// the actions were chosen (after replacements), the actions, and the battle after the turn.
/// </summary>
public delegate void TurnCallback(ref Battle before, in Turn turn, ref Battle after);

public sealed record BattleStats
{
    public int Battles { get; init; }
    public int BlueWins { get; init; }
    public int RedWins { get; init; }
    public int Draws { get; init; }
    public double AvgTurns { get; init; }

    /// <summary>9 in 10 battles took at most this many turns.</summary>
    public int P90Turns { get; init; }

    /// <summary>Battles that ran to the simulator's turn cap without a winner.</summary>
    public int Capped { get; init; }

    /// <summary>Blue win probability (draws count half).</summary>
    public double PBlue { get; init; }

    /// <summary>Standard error of <see cref="PBlue"/>.</summary>
    public double Se { get; init; }
}

/// <summary>
/// Results of battles, added up as they are played, so a large estimate doesn't have to hold all its
/// battles at once.
/// </summary>
public sealed class BattleTally
{
    private int _blueWins, _redWins, _draws;
    /// <summary>Battles by how many turns they took.</summary>
    private readonly int[] _lengths = new int[byte.MaxValue + 1];

    public int Battles { get; private set; }

    public void Add(ReadOnlySpan<Battle> battles)
    {
        foreach (ref readonly Battle b in battles)
        {
            _lengths[b.Turn] += 1;
            switch (b.Outcome)
            {
                case Outcome.Blue:
                    _blueWins += 1;
                    break;
                case Outcome.Red:
                    _redWins += 1;
                    break;
                default:
                    _draws += 1;
                    break;
            }
        }
        Battles += battles.Length;
    }

    public BattleStats Stats()
    {
        if (Battles == 0) return new BattleStats();
        long turns = 0;
        int capped = 0, p90Turns = -1, within = 0;
        // 9 in 10 battles, rounded up.
        long most = ((long)Battles * 9 + 9) / 10;
        for (int length = 0; length < _lengths.Length; length++)
        {
            turns += (long)length * _lengths[length];
            if (length >= BattleConst.TurnCap) capped += _lengths[length];
            within += _lengths[length];
            if (p90Turns < 0 && within >= most) p90Turns = length;
        }
        double pBlue = (_blueWins + 0.5 * _draws) / Battles;
        return new BattleStats
        {
            Battles = Battles,
            BlueWins = _blueWins,
            RedWins = _redWins,
            Draws = _draws,
            AvgTurns = (double)turns / Battles,
            P90Turns = p90Turns,
            Capped = capped,
            PBlue = pBlue,
            Se = Math.Sqrt(pBlue * (1.0 - pBlue) / Battles),
        };
    }
}

/// <summary>Battle loop and batch simulation.</summary>
public static class BattleRunner
{
    /// <summary>Entry effects for the leads.</summary>
    private static void StartBattle(ref Battle b, SimTables t)
    {
        ReadOnlySpan<int> positions = [0, 1, 2, 3];
        Mechanics.EnterTogether(ref b, t, positions[..b.NPos()]);
    }

    /// <summary>
    /// Replace fainted actives (every position) using the evaluation chooser. Both sides choose without
    /// seeing the other's choice, then all replacements come in together. Repeats while hazards knock
    /// replacements out.
    /// </summary>
    public static void ReplaceFainted(ref Battle b, SimTables t, EvalWeights w)
    {
        Span<int> positions = stackalloc int[BattleConst.MaxPos];
        Span<byte> picks = stackalloc byte[BattleConst.MaxPos];
        while (true)
        {
            int n = PickReplacements(ref b, t, w, 0, positions, picks, 0);
            n = PickReplacements(ref b, t, w, 1, positions, picks, n);
            if (n == 0) break;
            for (int i = 0; i < n; i++) Mechanics.SwitchIn(ref b, t, positions[i], picks[i]);
            Mechanics.EnterTogether(ref b, t, positions[..n]);
            Mechanics.CheckFaints(ref b);
        }
        Mechanics.UpdateOutcome(ref b);
    }

    /// <summary>
    /// One side's picks for its fainted actives, added to <paramref name="positions"/> and
    /// <paramref name="picks"/> after the first <paramref name="n"/>. Returns the new count.
    /// </summary>
    private static int PickReplacements(ref Battle b, SimTables t, EvalWeights w, int side,
        Span<int> positions, Span<byte> picks, int n)
    {
        int nPos = b.NPos();
        bool any = false;
        for (int p = side; p < nPos; p += 2) any |= Mechanics.NeedsReplacement(ref b, p);
        return any ? PickInto(ref b, t, w, side, positions, picks, n) : n;
    }

    /// <summary><see cref="PickReplacements"/> for a side that needs one (it copies the battle).</summary>
    private static int PickInto(ref Battle b, SimTables t, EvalWeights w, int side,
        Span<int> positions, Span<byte> picks, int n)
    {
        int nPos = b.NPos();
        // The second pick in doubles is made with the first in place.
        Battle view = b;
        view.Mode = Mode.Expected;
        for (int p = side; p < nPos; p += 2)
        {
            if (!Mechanics.NeedsReplacement(ref view, p)) continue;
            byte k = Policy.ChooseReplacement(ref view, t, w, p);
            positions[n] = p;
            picks[n] = k;
            n += 1;
            Mechanics.DoSwitch(ref view, t, p, k);
        }
        return n;
    }

    /// <summary>Play one full battle.</summary>
    public static void RunBattle(ref Battle b, SimTables t, SimConfig cfg)
    {
        var chooser = new EvalChooser(cfg.Weights);
        Mechanics.UpdateOutcome(ref b);
        if (b.Turn == 0) StartBattle(ref b, t);
        while (b.Outcome == Outcome.Ongoing)
        {
            ReplaceFainted(ref b, t, cfg.Weights);
            if (b.Outcome != Outcome.Ongoing)
                break;
            Turn turn = Policy.ChooseTurn(ref b, t, cfg.Weights, cfg.Policy);
            Mechanics.RunTurn(ref b, t, in turn, chooser);
        }
    }

    /// <summary>
    /// <see cref="RunBattle"/>, calling <paramref name="onTurn"/> after every turn with the battle as it
    /// stood when the actions were chosen (after replacements), the actions, and the battle after the
    /// turn. For reference traces: a traced battle ends in the same state as <see cref="RunBattle"/>.
    /// </summary>
    public static void RunBattleTraced(ref Battle b, SimTables t, SimConfig cfg, TurnCallback onTurn)
    {
        var chooser = new EvalChooser(cfg.Weights);
        Mechanics.UpdateOutcome(ref b);
        if (b.Turn == 0) StartBattle(ref b, t);
        while (b.Outcome == Outcome.Ongoing)
        {
            ReplaceFainted(ref b, t, cfg.Weights);
            if (b.Outcome != Outcome.Ongoing)
                break;
            Battle before = b;
            Turn turn = Policy.ChooseTurn(ref b, t, cfg.Weights, cfg.Policy);
            Mechanics.RunTurn(ref b, t, in turn, chooser);
            onTurn(ref before, in turn, ref b);
        }
    }

    /// <summary>
    /// Advance one turn (for tracing); returns the chosen actions, or <see cref="Turn.None"/> once the
    /// battle is over.
    /// </summary>
    public static Turn StepBattle(ref Battle b, SimTables t, SimConfig cfg)
    {
        var chooser = new EvalChooser(cfg.Weights);
        if (b.Turn == 0 && b.Outcome == Outcome.Ongoing && b.Sides[0].ActiveMon().Volatile == 0)
            StartBattle(ref b, t);
        ReplaceFainted(ref b, t, cfg.Weights);
        if (b.Outcome != Outcome.Ongoing)
            return Turn.None;
        Turn turn = Policy.ChooseTurn(ref b, t, cfg.Weights, cfg.Policy);
        Mechanics.RunTurn(ref b, t, in turn, chooser);
        return turn;
    }

    /// <summary>Run every battle to completion (or the turn cap), in parallel.</summary>
    public static void RunBatch(Battle[] battles, SimTables t, SimConfig cfg) =>
        RunBatch(battles, battles.Length, t, cfg);

    /// <summary>
    /// Run the first <paramref name="count"/> battles of a (possibly larger, rented) array, in parallel.
    /// Every battle has its own generator, so how they are split between threads changes no result.
    /// </summary>
    /// <exception cref="OperationCanceledException">If <paramref name="cancel"/> is cancelled first.</exception>
    public static void RunBatch(Battle[] battles, int count, SimTables t, SimConfig cfg,
        CancellationToken cancel = default)
    {
        if (count <= 0) return;
        // A few chunks per core, so a small batch (a search's screening estimate) still uses every core
        // and a large one doesn't pay for a task per battle.
        int chunkSize = Math.Clamp(count / (Environment.ProcessorCount * 4), 1, 64);
        Parallel.ForEach(Partitioner.Create(0, count, chunkSize), new ParallelOptions { CancellationToken = cancel }, range =>
        {
            for (int i = range.Item1; i < range.Item2; i++)
                RunBattle(ref battles[i], t, cfg);
        });
    }
}
