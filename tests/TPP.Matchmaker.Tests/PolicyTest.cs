using System;
using NUnit.Framework;
using TPP.Matchmaker.Sim;

namespace TPP.Matchmaker.Tests;

public class PolicyTest
{
    private const int N = BattleConst.MaxActions;

    /// <summary>Value of the row strategy against the best column response.</summary>
    private static double Value(int[] p, int m, int n, uint[] row)
    {
        double worst = double.PositiveInfinity;
        for (int j = 0; j < n; j++)
        {
            double v = 0.0;
            for (int i = 0; i < m; i++) v += row[i] / 65536.0 * p[i * N + j];
            worst = Math.Min(worst, v);
        }
        return worst;
    }

    private static (int[] P, int Rows, int Cols) Mat(params int[][] rows)
    {
        int[] p = new int[N * N];
        for (int i = 0; i < rows.Length; i++)
            for (int j = 0; j < rows[i].Length; j++)
                p[i * N + j] = rows[i][j];
        return (p, rows.Length, rows[0].Length);
    }

    [Test]
    public void MatchingPenniesMixesEvenly()
    {
        (int[] p, int m, int n) = Mat([1000, -1000], [-1000, 1000]);
        uint[] row = new uint[N], col = new uint[N];
        Policy.SolveMatrix(p, N, m, n, 2000, row, col);
        double r0 = row[0] / 65536.0;
        Assert.That(Math.Abs(r0 - 0.5), Is.LessThan(0.05), $"row strategy [{string.Join(", ", row)}]");
        Assert.That(Math.Abs(Value(p, m, n, row)), Is.LessThan(100.0));
    }

    [Test]
    public void RockPaperScissors()
    {
        (int[] p, int m, int n) = Mat([0, -1000, 1000], [1000, 0, -1000], [-1000, 1000, 0]);
        uint[] row = new uint[N], col = new uint[N];
        Policy.SolveMatrix(p, N, m, n, 3000, row, col);
        for (int i = 0; i < 3; i++)
            Assert.That(Math.Abs(row[i] / 65536.0 - 1.0 / 3.0), Is.LessThan(0.06), $"[{string.Join(", ", row)}]");
    }

    [Test]
    public void DominantPureStrategy()
    {
        (int[] p, int m, int n) = Mat([500, 300], [100, 200]);
        uint[] row = new uint[N], col = new uint[N];
        Policy.SolveMatrix(p, N, m, n, 500, row, col);
        Assert.That(row[0] / 65536.0, Is.GreaterThan(0.95), $"[{string.Join(", ", row)}]");
        Assert.That(col[1] / 65536.0, Is.GreaterThan(0.95), $"[{string.Join(", ", col)}]");
    }

    [Test]
    public void SaddlePointRandomMatrixValueMatchesBestResponse()
    {
        // 6x6 matrix: row i, col j payoff = (i - j) * 100. Row wants large i, col wants large j: a saddle at
        // (5, 5) with value 0.
        int[][] rows = new int[6][];
        for (int i = 0; i < 6; i++)
        {
            rows[i] = new int[6];
            for (int j = 0; j < 6; j++) rows[i][j] = (i - j) * 100;
        }
        (int[] p, int m, int n) = Mat(rows);
        uint[] row = new uint[N], col = new uint[N];
        Policy.SolveMatrix(p, N, m, n, 500, row, col);
        Assert.That(Value(p, m, n, row), Is.GreaterThan(-30.0), $"value {Value(p, m, n, row)}");
    }
}
