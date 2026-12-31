using ACS.Geometry;
using ACS.Simulator.API.Core.Models;
using System.Collections.Generic;

namespace ACS.Simulator.API.Core.Utils;

public static class CurveUtils
{
    public static List<(double X, double Y)> GenerateCurvePoints(
        double startX, double startY,
        double endX, double endY,
        List<ControlPoint> controlPoints,
        int segments = 30)
    {
        // Read at most the first two controls, exactly like the sampler's own branches, so
        // non-positive segments and controls after index 1 are never dereferenced (historical behavior).
        List<(double X, double Y)>? coordinates = null;
        if (segments > 0 && controlPoints != null && controlPoints.Count > 0)
        {
            coordinates = new List<(double X, double Y)>
            {
                (controlPoints[0].X, controlPoints[0].Y)
            };
            if (controlPoints.Count > 1)
            {
                coordinates.Add((controlPoints[1].X, controlPoints[1].Y));
            }
        }

        return BezierSampler.Sample(startX, startY, endX, endY, coordinates, segments);
    }

    /// <summary>Sample NURBS (degree/knotVector/weight) của VDA5050 trajectory; fallback Bezier nếu thiếu dữ liệu.</summary>
    public static List<(double X, double Y)> GenerateTrajectoryPoints(
        Trajectory? trajectory,
        double startX, double startY,
        double endX, double endY,
        int segments = 50)
    {
        if (trajectory?.ControlPoints is not { Count: >= 2 } points || segments <= 0)
            return GenerateCurvePoints(startX, startY, endX, endY, trajectory?.ControlPoints ?? new List<ControlPoint>(), segments);

        var degree = trajectory.Degree;
        if (degree <= 0 || degree >= points.Count) degree = Math.Min(2, points.Count - 1);

        var knots = trajectory.KnotVector;
        if (knots == null || knots.Count != points.Count + degree + 1 || !knots.Zip(knots.Skip(1), (a, b) => b >= a).All(x => x))
        {
            knots = BuildClampedUniformKnotVector(points.Count, degree);
        }

        var uStart = knots[degree];
        var uEnd = knots[points.Count];
        if (uEnd <= uStart) return GenerateCurvePoints(startX, startY, endX, endY, points, segments);

        var result = new List<(double X, double Y)>(segments + 1);
        for (int s = 0; s <= segments; s++)
        {
            var u = uStart + (uEnd - uStart) * s / segments;
            result.Add(EvaluateNurbs(points, knots, degree, u, s == segments));
        }

        // Đảm bảo hai đầu khớp node start/end dù knotVector không clamped.
        result[0] = (startX, startY);
        result[^1] = (endX, endY);
        return result;
    }

    private static List<double> BuildClampedUniformKnotVector(int pointCount, int degree)
    {
        var knots = new List<double>(pointCount + degree + 1);
        knots.AddRange(Enumerable.Repeat(0.0, degree + 1));
        int inner = pointCount - degree - 1;
        for (int i = 1; i <= inner; i++)
            knots.Add((double)i / (inner + 1));
        knots.AddRange(Enumerable.Repeat(1.0, degree + 1));
        return knots;
    }

    private static (double X, double Y) EvaluateNurbs(
        IReadOnlyList<ControlPoint> points,
        IReadOnlyList<double> knots,
        int degree,
        double u,
        bool clampAtEnd)
    {
        if (clampAtEnd) u = knots[points.Count];
        if (u < knots[degree]) u = knots[degree];

        int n = points.Count;
        int span = n - 1;
        if (!clampAtEnd)
        {
            for (int i = degree; i < n; i++)
            {
                if (u >= knots[i] && u < knots[i + 1]) { span = i; break; }
            }
        }

        var basis = new double[n + 1];
        if (clampAtEnd || u >= knots[n])
        {
            basis[span] = 1.0;
        }
        else
        {
            for (int i = 0; i < n; i++)
                basis[i] = knots[i] <= u && u < knots[i + 1] ? 1.0 : 0.0;
        }

        // Cox-de Boor: dựng N_{i,d} tăng dần i để không ghi đè giá trị bậc trước.
        for (int d = 1; d <= degree; d++)
        {
            for (int i = Math.Max(0, span - degree); i <= span; i++)
            {
                double value = 0;
                double den1 = knots[i + d] - knots[i];
                if (den1 > 0) value += (u - knots[i]) / den1 * basis[i];
                double den2 = knots[i + d + 1] - knots[i + 1];
                if (den2 > 0) value += (knots[i + d + 1] - u) / den2 * basis[i + 1];
                basis[i] = value;
            }
        }

        double wx = 0, wy = 0, wsum = 0;
        for (int i = 0; i < n; i++)
        {
            double b = basis[i];
            if (b == 0) continue;
            double w = points[i].Weight > 0 ? points[i].Weight : 1.0;
            double bw = b * w;
            wx += points[i].X * bw;
            wy += points[i].Y * bw;
            wsum += bw;
        }
        if (wsum <= 0) return (points[^1].X, points[^1].Y);
        return (wx / wsum, wy / wsum);
    }
}
