// windows/CollimationBuddy.Core/CircleFit.cs
// Purpose:
//   Least-squares circle fitting: algebraic (Kasa), geometric refinement and a robust fit
//   with outlier rejection (port of CircleFit.swift).
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

namespace CollimationBuddy.Core;

/// <summary>Result of a robust circle fit.</summary>
/// <param name="Circle">The fitted circle.</param>
/// <param name="RmsResidual">RMS of geometric residuals of the inlier points, in pixels; never negative.</param>
/// <param name="InlierCount">Number of points used in the final fit; at least 3.</param>
public readonly record struct CircleFitResult(Circle Circle, double RmsResidual, int InlierCount);

/// <summary>Circle fitting routines.</summary>
public static class CircleFit
{
    /// <summary>Minimum absolute determinant (or pivot) below which a system is treated as singular.</summary>
    private const double SingularTolerance = 1e-12;

    /// <summary>Algebraic (Kasa) least-squares circle fit. Needs at least 3 non-collinear points.</summary>
    /// <param name="points">The points to fit.</param>
    /// <returns>The fitted circle, or null when there are fewer than 3 points, they are collinear
    /// (singular system), or the result would not be finite.</returns>
    public static Circle? Kasa(IReadOnlyList<Point2> points)
    {
        if (points.Count < 3) return null;
        // Center the data for numerical stability.
        double n = points.Count;
        double sx = 0, sy = 0;
        foreach (var p in points) { sx += p.X; sy += p.Y; }
        double mx = sx / n;
        double my = sy / n;
        double suu = 0, svv = 0, suv = 0, suuu = 0, svvv = 0, suvv = 0, svuu = 0;
        foreach (var p in points)
        {
            double u = p.X - mx, v = p.Y - my;
            double uu = u * u, vv = v * v;
            suu += uu; svv += vv; suv += u * v;
            suuu += uu * u; svvv += vv * v; suvv += u * vv; svuu += v * uu;
        }
        // Solve [suu suv; suv svv] [uc; vc] = 0.5 [suuu + suvv; svvv + svuu]
        double det = suu * svv - suv * suv;
        if (!(Math.Abs(det) > SingularTolerance)) return null;
        double r1 = 0.5 * (suuu + suvv), r2 = 0.5 * (svvv + svuu);
        double uc = (r1 * svv - r2 * suv) / det;
        double vc = (suu * r2 - suv * r1) / det;
        double r = Math.Sqrt(uc * uc + vc * vc + (suu + svv) / n);
        if (!double.IsFinite(uc) || !double.IsFinite(vc) || !double.IsFinite(r)) return null;
        return new Circle(new Point2(uc + mx, vc + my), r);
    }

    /// <summary>Geometric least-squares refinement (Gauss-Newton on distance residuals).</summary>
    /// <param name="initial">The starting circle.</param>
    /// <param name="points">The points to fit.</param>
    /// <param name="iterations">Maximum Gauss-Newton iterations; 0 or more (default 5).</param>
    /// <returns>The refined circle; the initial circle if no step could be solved.</returns>
    public static Circle Refine(Circle initial, IReadOnlyList<Point2> points, int iterations = 5)
    {
        double a = initial.Center.X, b = initial.Center.Y, r = initial.Radius;
        for (int iter = 0; iter < iterations; iter++)
        {
            // Normal equations JtJ delta = -Jt res, J rows = [-(x-a)/d, -(y-b)/d, -1]
            var m = new[] { new double[3], new double[3], new double[3] };
            var g = new double[3];
            foreach (var p in points)
            {
                double dx = p.X - a, dy = p.Y - b;
                double d = Math.Max(Math.Sqrt(dx * dx + dy * dy), 1e-9);
                double[] j = { -dx / d, -dy / d, -1.0 };
                double res = d - r;
                for (int i = 0; i < 3; i++)
                {
                    g[i] += j[i] * res;
                    for (int k = 0; k < 3; k++) m[i][k] += j[i] * j[k];
                }
            }
            var delta = Solve3(m, new[] { -g[0], -g[1], -g[2] });
            if (delta is null) break;
            a += delta[0]; b += delta[1]; r += delta[2];
            if (Math.Abs(delta[0]) + Math.Abs(delta[1]) + Math.Abs(delta[2]) < 1e-6) break;
        }
        return new Circle(new Point2(a, b), r);
    }

    /// <summary>Kasa fit + geometric refinement with MAD-based outlier rejection.</summary>
    /// <param name="points">The points to fit.</param>
    /// <param name="rejectSigma">Residuals further than this many robust sigmas from the median are rejected; positive (default 3).</param>
    /// <param name="passes">Number of reject-and-refit passes; 0 or more (default 2).</param>
    /// <returns>The fit, or null when the initial Kasa fit fails (fewer than 3 or collinear points).</returns>
    public static CircleFitResult? Robust(IReadOnlyList<Point2> points, double rejectSigma = 3.0, int passes = 2)
    {
        var first = Kasa(points);
        if (first is null) return null;
        var circle = Refine(first.Value, points);
        IReadOnlyList<Point2> inliers = points;
        for (int pass = 0; pass < passes; pass++)
        {
            var res = points.Select(p => p.DistanceTo(circle.Center) - circle.Radius).ToArray();
            double med = Stats.Median(res);
            double sigma = Math.Max(1.4826 * Stats.Mad(res, med), 0.05);
            var kept = new List<Point2>();
            for (int i = 0; i < points.Count; i++)
                if (Math.Abs(res[i] - med) <= rejectSigma * sigma) kept.Add(points[i]);
            if (kept.Count < Math.Max(3, points.Count / 3)) break;
            inliers = kept;
            var k = Kasa(inliers);
            if (k is null) break;
            circle = Refine(k.Value, inliers);
        }
        double sq = 0;
        foreach (var p in inliers)
        {
            double d = p.DistanceTo(circle.Center) - circle.Radius;
            sq += d * d;
        }
        return new CircleFitResult(circle, Math.Sqrt(sq / inliers.Count), inliers.Count);
    }

    /// <summary>Solves a 3x3 linear system by Gaussian elimination with partial pivoting.</summary>
    /// <param name="a">The 3x3 coefficient matrix (rows of 3); not modified.</param>
    /// <param name="b">The right-hand side, 3 values; not modified.</param>
    /// <returns>The solution, or null when a pivot is smaller than 1e-12 (singular system).</returns>
    internal static double[]? Solve3(double[][] a, double[] b)
    {
        var m = a.Select(row => (double[])row.Clone()).ToArray();
        var v = (double[])b.Clone();
        for (int col = 0; col < 3; col++)
        {
            int pivot = col;
            for (int row = col + 1; row < 3; row++)
                if (Math.Abs(m[row][col]) > Math.Abs(m[pivot][col])) pivot = row;
            if (!(Math.Abs(m[pivot][col]) > SingularTolerance)) return null;
            (m[col], m[pivot]) = (m[pivot], m[col]);
            (v[col], v[pivot]) = (v[pivot], v[col]);
            for (int row = col + 1; row < 3; row++)
            {
                double f = m[row][col] / m[col][col];
                for (int k = col; k < 3; k++) m[row][k] -= f * m[col][k];
                v[row] -= f * v[col];
            }
        }
        var x = new double[3];
        for (int row = 2; row >= 0; row--)
        {
            double s = v[row];
            for (int k = row + 1; k < 3; k++) s -= m[row][k] * x[k];
            x[row] = s / m[row][row];
        }
        return x;
    }
}
