using System;
using System.Collections.Generic;
using Operations_Control.Models;
using Operations_Control.Motion;

internal static class CausalHermiteTests
{
    private static int checks;
    private static void Check(bool value, string message)
    { checks++; if (!value) throw new Exception(message); }
    private static void Near(double a, double b, double tolerance, string message)
    { Check(Math.Abs(a - b) <= tolerance, message + ": " + a + " != " + b); }
    private static void Near(MotionPoint a, MotionPoint b, double tolerance, string message)
    { Near(a.X, b.X, tolerance, message + " X"); Near(a.Y, b.Y, tolerance, message + " Y"); }
    private static void Reject(Action action, string message)
    {
        try { action(); } catch (ArgumentException) { checks++; return; }
        throw new Exception(message);
    }

    private static void Geometry()
    {
        CausalHermiteSpline spline = new CausalHermiteSpline();
        MotionPoint a = new MotionPoint(0, 0), b = new MotionPoint(2, 0), c = new MotionPoint(2, 5);
        Check(spline.AddPoint(a) == null, "First input only caches");
        CausalHermiteSegment first = spline.AddPoint(b);
        Near(first.D0, first.D1, 0, "First segment uses D0=D1");
        for (int i = 0; i <= 20; i++) Near(first.At(i / 20.0), new MotionPoint(i / 10.0, 0), 1e-14, "First segment is straight");
        CausalHermiteSegment second = spline.AddPoint(c);
        Near(second.U0, 2, 0, "U accumulates chord length");
        Near(second.U1, 7, 0, "U is neither X nor sample index");
        Near(second.H, 5, 0, "Segment ending at Pi uses hi");
        Near(second.D0, new MotionPoint(1, 0), 0, "History tangent retained");
        Near(second.D1, new MotionPoint(0, 1), 0, "Backward difference tangent");
        Near(first.DerivativeU(1), second.DerivativeU(0), 0, "Unequal-length segments are C1 in U");
        Check(PathGeometry.Distance(first.DerivativeS(1), second.DerivativeS(0)) > 1, "Local S derivatives have different h factors");
        Check(second.At(0.5).X > 2, "Specified one-sided tangents can overshoot a corner");
        Check(!first.HasStationaryPoint && !second.HasStationaryPoint, "Straight/orthogonal segments have no interior stationary point");

        // Independent Hermite basis oracle, arbitrary non-unit tangents and h.
        CausalHermiteSegment arbitrary = new CausalHermiteSegment(new MotionPoint(-3, 7), new MotionPoint(4, -2),
            new MotionPoint(0.3, -0.2), new MotionPoint(-0.8, 0.4), 3.7);
        foreach (CausalHermiteSegment segment in new CausalHermiteSegment[] { first, second, arbitrary })
        {
            Near(segment.At(0), segment.P0, 0, "S(0)=P0");
            Near(segment.At(1), segment.P1, 0, "S(1)=P1");
            Near(segment.DerivativeU(0), segment.D0, 0, "dS/du(0)=D0");
            Near(segment.DerivativeU(1), segment.D1, 0, "dS/du(1)=D1");
            const double delta = 0.0000001;
            MotionPoint left = segment.At(delta), right = segment.At(1 - delta);
            Near(new MotionPoint((left.X - segment.P0.X) / (delta * segment.H), (left.Y - segment.P0.Y) / (delta * segment.H)),
                segment.D0, 0.000003, "Numerical start derivative in U");
            Near(new MotionPoint((segment.P1.X - right.X) / (delta * segment.H), (segment.P1.Y - right.Y) / (delta * segment.H)),
                segment.D1, 0.000003, "Numerical end derivative in U");
            MotionPoint before = segment.DerivativeS(0.5 - delta), after = segment.DerivativeS(0.5 + delta);
            Near(segment.SecondDerivativeS(0.5), new MotionPoint((after.X - before.X) / (2 * delta),
                (after.Y - before.Y) / (2 * delta)), 0.000001, "Independent numerical second derivative for curvature planning");
            for (int i = 0; i <= 17; i++)
            {
                double s = i / 17.0, s2 = s * s, s3 = s2 * s;
                double h00 = 2 * s3 - 3 * s2 + 1, h10 = s3 - 2 * s2 + s;
                double h01 = -2 * s3 + 3 * s2, h11 = s3 - s2;
                Near(segment.At(s), new MotionPoint(h00 * segment.P0.X + h10 * segment.H * segment.D0.X + h01 * segment.P1.X + h11 * segment.H * segment.D1.X,
                    h00 * segment.P0.Y + h10 * segment.H * segment.D0.Y + h01 * segment.P1.Y + h11 * segment.H * segment.D1.Y), 1e-13, "Hermite basis oracle");
            }
        }
        IList<MotionPoint> samples = CausalHermiteSpline.HermiteSegment(a, b, first.D0, first.D1, first.H, 7);
        Check(samples.Count == 7, "sampleCount includes both endpoints");
        Near(samples[0], a, 0, "Sample start"); Near(samples[6], b, 0, "Sample end");
    }

    private static void CausalityAndDuplicates()
    {
        CausalHermiteSpline spline = new CausalHermiteSpline(0.001);
        MotionPoint a = new MotionPoint(8, 3), b = new MotionPoint(10, 3);
        spline.AddPoint(a);
        Check(spline.AddPoint(a) == null && spline.AddPoint(new MotionPoint(8.0005, 3)) == null, "Repeated and near points skipped");
        Near(spline.U, 0, 0, "Skipped point leaves U unchanged");
        CausalHermiteSegment first = spline.AddPoint(b);
        Near(first.P0, a, 0, "Skipped point does not replace accepted point");
        IList<MotionPoint> frozen = first.Sample(19);
        Check(spline.AddPoint(b) == null, "Duplicate after a segment skips safely");
        CausalHermiteSegment second = spline.AddPoint(new MotionPoint(10, 6));
        Near(second.D0, first.D1, 0, "Duplicate preserves history tangent");
        spline.AddPoint(new MotionPoint(-20, -40)); spline.Reset();
        for (int i = 0; i < frozen.Count; i++) Near(first.At(i / 18.0), frozen[i], 0, "Later input/reset never revises published segments");
        Check(spline.AddPoint(new MotionPoint(-1, -1)) == null, "Reset starts a fresh stroke");
        Near(spline.U, 0, 0, "Reset clears U");
        CausalHermiteSegment fresh = spline.AddPoint(new MotionPoint(-1, 2));
        Near(fresh.D0, new MotionPoint(0, 1), 0, "No tangent leaks across strokes");
        // Same prefix, different future: first two curves must be identical.
        CausalHermiteSpline other = new CausalHermiteSpline();
        other.AddPoint(a); other.AddPoint(b);
        CausalHermiteSegment same = other.AddPoint(new MotionPoint(10, 6));
        other.AddPoint(new MotionPoint(100, 100));
        for (int i = 0; i <= 20; i++) Near(same.At(i / 20.0), second.At(i / 20.0), 0, "Causal prefix invariance");
    }

    private static void ArcLength()
    {
        CausalHermiteSpline spline = new CausalHermiteSpline();
        spline.AddPoint(new MotionPoint(0, 0)); spline.AddPoint(new MotionPoint(2, 0));
        CausalHermiteSegment curve = spline.AddPoint(new MotionPoint(2, 5));
        HermiteArcLengthTable table = new HermiteArcLengthTable(curve, 1024);
        Check(table.Length > curve.H, "Actual curve length exceeds its chord");
        // Dense independent reference to assess inverse length, not merely chord
        // distances between output samples (which underestimate curved travel).
        const int count = 100000;
        double[] reference = new double[count + 1];
        MotionPoint previous = curve.P0;
        for (int i = 1; i <= count; i++)
        {
            MotionPoint point = curve.At(i / (double)count);
            reference[i] = reference[i - 1] + PathGeometry.Distance(previous, point); previous = point;
        }
        Near(table.Length, reference[count], 0.00001, "Dense reference arc length");
        for (int i = 0; i <= 100; i++)
        {
            double q = table.Length * i / 100, s = table.ParameterAtLength(q), index = s * count;
            int lo = Math.Min(count - 1, (int)index);
            double actual = reference[lo] + (reference[lo + 1] - reference[lo]) * (index - lo);
            Near(actual, q, 0.00001, "Inverse table tracks requested arc distance");
        }
        Near(table.AtLength(-1), curve.P0, 0, "Length query clamps at start");
        Near(table.AtLength(1e6), curve.P1, 0, "Length query clamps at end");

        CausalHermiteFollower follower = new CausalHermiteFollower();
        follower.AddPoint(new MotionPoint(0, 0)); follower.AddPoint(new MotionPoint(2, 0));
        follower.AddPoint(new MotionPoint(5, 0));
        Near(follower.Advance(3, 1), new MotionPoint(3, 0), 1e-12, "vf*dt crosses segments without losing residual distance");
        Near(follower.Advance(0, 1), new MotionPoint(3, 0), 0, "Zero speed holds");
        Near(follower.Advance(100, 1), new MotionPoint(5, 0), 0, "Starvation holds final received endpoint");
        Check(follower.PendingSegmentCount == 0, "Completed tables released");
        follower.AddPoint(new MotionPoint(6, 0));
        Near(follower.Advance(1, 0.2), new MotionPoint(5.2, 0), 1e-12, "No unused travel accumulates during starvation");
        follower.Reset(); Check(follower.PendingSegmentCount == 0, "Follower reset releases buffer");

        // A 180 degree reversal can have a stationary interior derivative.
        CausalHermiteSegment reversal = spline.AddPoint(new MotionPoint(2, 4));
        Check(reversal.HasStationaryPoint, "Analytic derivative detects an interior reversal cusp");
        Check(reversal.StationaryParameter.HasValue, "Stationary point parameter is available to braking planner");
        Near(reversal.DerivativeS(reversal.StationaryParameter.Value), new MotionPoint(0, 0), 1e-12, "Exact cusp has zero derivative");
        HermiteArcLengthTable reverseTable = new HermiteArcLengthTable(reversal);
        for (int i = 0; i <= 100; i++)
            Check(PlanningOptions.Finite(reverseTable.ParameterAtLength(reverseTable.Length * i / 100)), "Reversal/cusp does not divide by zero");
        for (int i = 0; i <= 100; i++)
        {
            double s = i / 100.0;
            Near(table.ParameterAtLength(table.LengthAtParameter(s)), s, 1e-12, "Arc table supports forward and inverse lookup");
        }
    }

    private static void InvalidInputs()
    {
        MotionPoint p = new MotionPoint(0, 0), d = new MotionPoint(1, 0);
        Reject(delegate { new CausalHermiteSpline(0); }, "Zero epsilon");
        Reject(delegate { new CausalHermiteSpline().AddPoint(new MotionPoint(Double.NaN, 0)); }, "NaN point");
        Reject(delegate { new CausalHermiteSegment(p, p, d, d, 0); }, "Zero h");
        Reject(delegate { CausalHermiteSpline.HermiteSegment(p, d, d, d, 1, 1); }, "Too few samples");
        CausalHermiteSegment curve = new CausalHermiteSegment(p, d, d, d, 1);
        Reject(delegate { curve.At(Double.NaN); }, "NaN parameter");
        Reject(delegate { curve.DerivativeU(1.1); }, "Parameter out of range");
        Reject(delegate { new HermiteArcLengthTable(curve, 1); }, "Too few intervals");
        Reject(delegate { new HermiteArcLengthTable(curve).ParameterAtLength(Double.NaN); }, "NaN arc distance");
        Reject(delegate { new CausalHermiteFollower().Advance(-1, 1); }, "Negative speed");
        Reject(delegate { new CausalHermiteFollower().Advance(1, Double.PositiveInfinity); }, "Invalid dt");
    }

    private static int Main()
    {
        try { Geometry(); CausalityAndDuplicates(); ArcLength(); InvalidInputs(); Console.WriteLine("PASS: " + checks + " causal Hermite assertions; no UI or hardware accessed."); return 0; }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }
}
