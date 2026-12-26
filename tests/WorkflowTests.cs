using Application = System.Windows.Forms.Application;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;
using Operations_Control;
using Operations_Control.Models;
using Operations_Control.Communication;
using Operations_Control.Motion;
using Operations_Control.Files;
using Operations_Control.Application;
using Operations_Control.Views;

internal static class WorkflowTests
{
    private static int checks;
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); checks++; }
    private static void Near(double a, double b, double tolerance, string message) { Check(Math.Abs(a - b) <= tolerance, message + ": " + a + " != " + b); }
    private static int Count(string text, string value)
    {
        int count = 0, index = 0;
        while ((index = text.IndexOf(value, index, StringComparison.Ordinal)) >= 0) { count++; index += value.Length; }
        return count;
    }
    private static void Reject(Action action, string message) { bool rejected = false; try { action(); } catch (ArgumentException) { rejected = true; } catch (FormatException) { rejected = true; } catch (InvalidOperationException) { rejected = true; } Check(rejected, message); }
    private static void Pump(int milliseconds) { Stopwatch time = Stopwatch.StartNew(); while (time.ElapsedMilliseconds < milliseconds) { Application.DoEvents(); Thread.Sleep(5); } }
    private static void Until(Func<bool> condition, int timeout, string message) { Stopwatch time = Stopwatch.StartNew(); while (!condition() && time.ElapsedMilliseconds < timeout) Pump(10); Check(condition(), message); }
    private static string Dxf(string entities, int units) { return "0\nSECTION\n2\nHEADER\n9\n$INSUNITS\n70\n" + units + "\n0\nENDSEC\n0\nSECTION\n2\nENTITIES\n" + entities + "0\nENDSEC\n0\nEOF\n"; }
    private static T Field<T>(object target, string name) { return (T)target.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance).GetValue(target); }
    private static void Call(ControllerSession session, Control owner, Action action)
    {
        bool done = false; Exception failure = null;
        session.Execute(action, delegate(Exception error) { failure = error; done = true; });
        Until(delegate { return done; }, 5000, "Controller operation completes"); if (failure != null) throw failure;
    }
    private static void SaveImage(Form form, string directory, string name)
    {
        Pump(80); form.Refresh();
        using (Bitmap bitmap = new Bitmap(form.Width, form.Height)) { form.DrawToBitmap(bitmap, new Rectangle(0, 0, bitmap.Width, bitmap.Height)); bitmap.Save(Path.Combine(directory, name)); }
    }
    private static void Geometry()
    {
        DrawingPath arc = PathGeometry.Arc(0, 0, 5, 0, 90, 0.01);
        Near(arc.Strokes[0][0].X, 5, 1e-9, "Arc starts at radius"); Near(arc.Strokes[0][arc.PointCount - 1].Y, 5, 1e-9, "Arc ends at 90 degrees");
        DrawingPath star = PathGeometry.Star(0, 0, 5); Check(star.PointCount == 11, "Star has ten edges");
        Near(PathGeometry.Distance(star.Strokes[0][0], star.Strokes[0][10]), 0, 1e-9, "Star closes");
        DrawingPath line = DxfReader.ReadText(Dxf("0\nLINE\n10\n0\n20\n0\n11\n1\n21\n2\n", 1), 0.01, 1);
        Near(line.Strokes[0][1].X, 25.4, 1e-8, "Inches convert to mm");
        line = DxfReader.ReadText(Dxf("0\nLINE\n10\n0\n20\n0\n11\n1\n21\n2\n", 0), 0.01, 10);
        Near(line.Strokes[0][1].Y, 20, 1e-8, "Unitless scale is explicit");
        DrawingPath bulge = DxfReader.ReadText(Dxf("0\nLWPOLYLINE\n90\n2\n70\n0\n10\n-1\n20\n0\n42\n1\n10\n1\n20\n0\n", 4), 0.001, 1);
        double min = 0; foreach (MotionPoint p in bulge.Strokes[0]) min = Math.Min(min, p.Y);
        Near(min, -1, 0.002, "Positive bulge traces counterclockwise semicircle");
        DrawingPath poly = DxfReader.ReadText(Dxf("0\nPOLYLINE\n70\n1\n0\nVERTEX\n10\n0\n20\n0\n0\nVERTEX\n10\n1\n20\n0\n0\nVERTEX\n10\n1\n20\n1\n0\nSEQEND\n", 4), 0.01, 1);
        Check(poly.PointCount == 4, "Closed POLYLINE adds final edge");
        string spline = "0\nSPLINE\n70\n0\n71\n2\n72\n6\n73\n3\n40\n0\n40\n0\n40\n0\n40\n1\n40\n1\n40\n1\n10\n0\n20\n0\n10\n1\n20\n2\n10\n2\n20\n0\n";
        DrawingPath curve = DxfReader.ReadText(Dxf(spline, 4), 0.001, 1);
        Near(curve.Strokes[0][0].X, 0, 1e-9, "Spline start"); Near(curve.Strokes[0][curve.PointCount - 1].X, 2, 1e-9, "Spline end");
        double max = 0; foreach (MotionPoint p in curve.Strokes[0]) max = Math.Max(max, p.Y); Near(max, 1, 0.001, "Quadratic spline midpoint");
        Reject(delegate { DxfReader.ReadText(Dxf("0\nINSERT\n2\nBLOCK1\n", 4), 0.01, 1); }, "Blocks must not silently disappear");
        Reject(delegate { DxfReader.ReadText(Dxf("0\nLINE\n10\n0\n20\n0\n30\n1\n11\n1\n21\n1\n", 4), 0.01, 1); }, "3D input must be rejected");
        Reject(delegate { DxfReader.ReadText("AutoCAD Binary DXF", 0.01, 1); }, "Binary DXF rejected");
        Reject(delegate { DxfReader.ReadText("0\nSECTION\n2", 0.01, 1); }, "Truncated pair rejected");
        Reject(delegate { DxfReader.ReadText(Dxf("0\nLINE\n10\nNaN\n20\n0\n11\n1\n21\n1\n", 4), 0.01, 1); }, "Nonfinite coordinate rejected");
        Reject(delegate { DxfReader.ReadText(Dxf("0\nARC\n10\n0\n20\n0\n40\n1\n51\n90\n", 4), 0.01, 1); }, "Missing start angle rejected");
        Reject(delegate { PathGeometry.Arc(0, 0, 1e100, 0, 360, 0.01); }, "Impossible chord tolerance rejected before point-count conversion");
        Reject(delegate { PathGeometry.Resample(PathGeometry.Line(0, 0, 1e100, 0).Strokes[0], 0.001); }, "Huge resampling length rejected before integer overflow");
        DrawingPath example = DxfReader.Read(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, @"..\..\..\..\examples\course-shapes.dxf"), 0.01, 1);
        Check(example.Strokes.Count == 5, "Delivered DXF imports all five entities");
        foreach (InterpolationMode mode in (InterpolationMode[])Enum.GetValues(typeof(InterpolationMode)))
            Check(MotionPlanningService.Build(example, new PlanningOptions { Mode = mode }, new MotionPoint(0, 0)).DurationMs > 0, "Delivered DXF plans in " + mode);
    }
    private static MotionPlan MakePlan(InterpolationMode mode)
    {
        PlanningOptions options = new PlanningOptions { Mode = mode, Speed = 8, Acceleration = 40, Spacing = 0.5 };
        DrawingPath path = PathGeometry.Arc(0, 0, 3, 0, 270, 0.01); path.Strokes.Add(PathGeometry.Line(-2, -2, 2, 2).Strokes[0]);
        return MotionPlanningService.Build(path, options, new MotionPoint(0, 0));
    }
    private static void Planning()
    {
        DrawingPath corner = new DrawingPath();
        corner.Strokes.Add(new List<MotionPoint> { new MotionPoint(0, 0), new MotionPoint(1, 0), new MotionPoint(1, 1) });
        MotionPlan gentleSetting = MotionPlanningService.Build(corner, new PlanningOptions { Speed = 5, Acceleration = 0.001, Spacing = 0.25 }, new MotionPoint(0, 0));
        MotionPlan aggressiveSetting = MotionPlanningService.Build(corner, new PlanningOptions { Speed = 5, Acceleration = 99999, Spacing = 0.25 }, new MotionPoint(0, 0));
        MotionSegment cornerBefore = gentleSetting.Blocks[0].CurveSegments[0];
        Check(PathGeometry.Distance(cornerBefore.EndVelocity, new MotionPoint(0, 0)) > 1, "PVT corner keeps a nonzero blended speed");
        Near(gentleSetting.Options.Acceleration, aggressiveSetting.Options.Acceleration, 1e-9,
            "PVT trajectory uses the host-estimated path acceleration");

        DrawingPath joined = new DrawingPath();
        joined.Strokes.Add(PathGeometry.Line(0, 0, 1, 0).Strokes[0]);
        joined.Strokes.Add(PathGeometry.Line(1, 0, 2, 0).Strokes[0]);
        MotionPlan joinedPlan = MotionPlanningService.Build(joined, new PlanningOptions { Spacing = 0.25 }, new MotionPoint(0, 0));
        Check(joinedPlan.Options.ContinuousPvt && joinedPlan.Blocks.Count == 1, "Contiguous PVT strokes merge into one block");
        Check(Count(joinedPlan.Program, "DWELL 0") == 1, "Continuous PVT has only final dwell");
        MotionSegment beforeJoin = joinedPlan.Blocks[0].CurveSegments[0], afterJoin = joinedPlan.Blocks[0].CurveSegments[1];
        Check(PathGeometry.Distance(beforeJoin.EndVelocity, new MotionPoint(0, 0)) > 1, "Merged stroke keeps nonzero shared velocity");
        Near(PathGeometry.Distance(beforeJoin.EndVelocity, afterJoin.StartVelocity), 0, 1e-7, "Merged stroke preserves shared velocity");

        DrawingPath separated = new DrawingPath();
        separated.Strokes.Add(PathGeometry.Line(0, 0, 1, 0).Strokes[0]);
        separated.Strokes.Add(PathGeometry.Line(2, 0, 3, 0).Strokes[0]);
        MotionPlan separatedPlan = MotionPlanningService.Build(separated, new PlanningOptions { Spacing = 0.25 }, new MotionPoint(0, 0));
        Check(separatedPlan.Blocks.Count == 3 && separatedPlan.Blocks[1].Transfer, "Separated strokes keep a transfer block");
        Check(Count(separatedPlan.Program, "DWELL 0") == 3, "Separated strokes retain explicit stop boundaries");
        Check(separatedPlan.Blocks[0].StopAfter && separatedPlan.Blocks[1].StopAfter && separatedPlan.Blocks[2].StopAfter, "Stop boundaries are explicit");

        MotionPlan legacyPlan = MotionPlanningService.Build(joined, new PlanningOptions { Spacing = 0.25, ContinuousPvt = false }, new MotionPoint(0, 0));
        Check(legacyPlan.Blocks.Count == 2 && Count(legacyPlan.Program, "DWELL 0") == 2, "Continuous PVT can be disabled");
        foreach (InterpolationMode mode in new InterpolationMode[] { InterpolationMode.PVT, InterpolationMode.Spline })
        {
            MotionPlan plan = MakePlan(mode);
            Check(plan.Blocks.Count == 4, "Separate strokes include explicit transfer blocks");
            Near(PathGeometry.Distance(plan.At(0), new MotionPoint(0, 0)), 0, 1e-8, "Initial position preserved");
            Near(PathGeometry.Distance(plan.At(plan.DurationMs), new MotionPoint(2, 2)), 0, 1e-8, "Endpoint preserved");
            Check(plan.Program.Contains("I5190=1000") && plan.Program.Contains("#1->100X"), "Program declares units and mapping");
            Check(!plan.Program.Contains("UNDEFINE ALL") && !plan.Program.Contains("ENABLE PLC"), "Program does not rewrite unrelated axes or PLCs");
            Check(plan.Program.Contains("Host planning mode: " + mode), "Requested host interpolation is declared");
            Check(plan.Program.Contains("Host curve planning; LINEAR chord geometric error <= 0.01 mm"), "Controller program records the host curve tolerance");
            Check(plan.Program.Contains("LINEAR") && !plan.Program.Contains("PVT ") && !plan.Program.Contains("SPLINE1"),
                "PVT and Spline plans are executed as controller LINEAR chords");
            Check(Count(plan.Program, "DWELL 0") == plan.Blocks.Count, "LINEAR chord program only stops at transfer/stroke boundaries");
            double maxSpeed = 0, boundary = 0;
            for (int i = 0; i < plan.Segments.Count; i++)
            {
                MotionSegment s = plan.Segments[i];
                Check(s.DurationMs > 0 && s.DurationMs <= 4000, "Turbo PMAC segment time range");
                Check(s.Mode == MotionSegmentMode.Linear, "Lower program reference contains only straight-line moves");
                if (i > 0) Near(PathGeometry.Distance(plan.Segments[i - 1].End, s.Start), 0, 1e-7, "LINEAR chord position continuity");
                for (int j = 0; j <= 20; j++)
                {
                    double u = j / 20.0; MotionPoint p = s.At(u), v = s.VelocityAt(u); maxSpeed = Math.Max(maxSpeed, PathGeometry.Distance(v, new MotionPoint(0, 0)));
                    Check(plan.Options.Mapping.Contains(p), "Interpolated point remains in envelope");
                }
                boundary += s.DurationMs;
            }
            Check(maxSpeed <= plan.Options.Speed + 1e-6, "Requested host-curve speed bound");
            Near(boundary, plan.DurationMs, 1e-6, "Durations total");
        }
        Reject(delegate { MotionPlanningService.Build(PathGeometry.Line(0, 0, 11, 0), new PlanningOptions(), new MotionPoint(0, 0)); }, "Out-of-travel path rejected");
        PlanningOptions invalid = new PlanningOptions { XMotor = 2, YMotor = 2 };
        Reject(delegate { MotionPlanningService.Build(PathGeometry.Line(0, 0, 1, 0), invalid, new MotionPoint(0, 0)); }, "Duplicate motor mapping rejected");
        // Independent constants from Turbo PMAC SRM 5-153, including the 9/10 bank boundary.
        int[] systems = { 1, 8, 9, 10, 16 }, variables = { 5190, 5890, 5990, 6090, 6690 };
        for (int i = 0; i < systems.Length; i++)
        {
            MotionPlan cs = MotionPlanningService.Build(PathGeometry.Line(0, 0, 1, 0), new PlanningOptions { CoordinateSystem = systems[i] }, new MotionPoint(0, 0));
            Check(cs.Program.Contains("I" + variables[i] + "=1000"), "Turbo coordinate-system feed units " + systems[i]);
        }
    }
    private static void NativeInterpolation()
    {
        foreach (InterpolationMode mode in new InterpolationMode[] { InterpolationMode.Linear, InterpolationMode.Circular })
        {
            MotionPlan line = MotionPlanningService.Build(PathGeometry.Line(-2, -1, 2, 1),
                new PlanningOptions { Mode = mode, MaximumXSpeed = 0.5, MaximumYSpeed = 0.25, Spacing = 100 }, new MotionPoint(0, 0));
            Check(line.Blocks.Count == 2 && line.Blocks[0].Transfer, "Native mode includes a straight transfer");
            Check(line.Program.Contains("LINEAR") && !line.Program.Contains("PVT ") && !line.Program.Contains("SPLINE1"), "Native line uses controller LINEAR commands");
            Check(line.Program.Contains("I5113=5") && line.Program.Contains("TA0 TS0"), "Native timing explicitly enables segmentation for zero acceleration time");
            foreach (MotionSegment s in line.Segments)
            {
                Check(s.Mode == MotionSegmentMode.Linear, "Straight inputs remain linear in both native modes");
                Near(PathGeometry.SegmentDistance(s.At(0.37), s.Start, s.End), 0, 1e-10, "Linear reference stays on its segment");
                Check(s.DurationMs <= 4000 && s.DurationMs % 5 == 0, "Native TM stays bounded and matches segmentation period");
                MotionPoint v = s.VelocityAt(0.37);
                Check(Math.Abs(v.X) <= 0.5 + 1e-8 && Math.Abs(v.Y) <= 0.25 + 1e-8, "Native line respects distinct axis speed limits");
            }
        }
        foreach (double sweep in new double[] { 90, -90, 270, -270, 360, -360 })
        {
            DrawingPath path = PathGeometry.Arc(1, -1, 2, 170, sweep, 0.001);
            MotionPlan plan = MotionPlanningService.Build(path, new PlanningOptions { Mode = InterpolationMode.Circular,
                Spacing = 100, MaximumXSpeed = 0.5, MaximumYSpeed = 0.25 }, path.Strokes[0][0]);
            Check(plan.Program.Contains(sweep > 0 ? "CIRCLE2" : "CIRCLE1"), "Native circular direction " + sweep);
            Check(plan.Program.Contains("INC(R)") && plan.Program.Contains("NORMAL K-1"), "Circle resets plane and incremental center-vector mode");
            double actualSweep = 0;
            for (int i = 0; i < plan.Segments.Count; i++)
            {
                MotionSegment s = plan.Segments[i]; actualSweep += s.SweepRadians;
                Check(s.Mode == MotionSegmentMode.Circular && s.SweepRadians * sweep > 0, "Arc retains its ordered direction");
                Check(Math.Abs(s.SweepRadians) <= Math.PI / 2 + 1e-8 && s.DurationMs <= 4000, "Full circles and long arcs split into bounded moves");
                if (i > 0) Near(PathGeometry.Distance(plan.Segments[i - 1].End, s.Start), 0, 1e-9, "Arc split position continuity");
                for (int j = 0; j <= 20; j++)
                {
                    double u = j / 20.0;
                    Near(PathGeometry.Distance(s.At(u), new MotionPoint(1, -1)), 2, 1e-7, "Circular reference retains radius inside each segment");
                    MotionPoint v = s.VelocityAt(u);
                    Check(Math.Abs(v.X) <= 0.5 + 1e-8 && Math.Abs(v.Y) <= 0.25 + 1e-8, "Circular reference respects both axis speeds");
                }
            }
            Near(actualSweep, sweep * Math.PI / 180, 1e-7, "Arc sweep is preserved across angle wrap");
            Near(PathGeometry.Distance(plan.At(plan.DurationMs), path.Strokes[0][path.PointCount - 1]), 0, 1e-9, "Native circle reaches original endpoint");
        }
        DrawingPath mixed = PathGeometry.Line(-2, 0, 1, 0);
        mixed.Strokes[0].AddRange(PathGeometry.Arc(0, 0, 1, 0, 90, 0.001).Strokes[0]);
        MotionPlan mixedPlan = MotionPlanningService.Build(mixed, new PlanningOptions { Mode = InterpolationMode.Circular }, new MotionPoint(-2, 0));
        Check(mixedPlan.Program.Contains("LINEAR") && mixedPlan.Program.Contains("CIRCLE2"), "Mixed polyline retains straight and circular sections");
        MotionPlan polygon = MotionPlanningService.Build(PathGeometry.Star(0, 0, 3), new PlanningOptions { Mode = InterpolationMode.Circular }, new MotionPoint(0, 0));
        Check(!polygon.Program.Contains("CIRCLE1") && !polygon.Program.Contains("CIRCLE2"), "Polygon vertices are not replaced with arcs");
        DrawingPath square = new DrawingPath(); square.Strokes.Add(new List<MotionPoint> { new MotionPoint(1, 1), new MotionPoint(-1, 1), new MotionPoint(-1, -1), new MotionPoint(1, -1), new MotionPoint(1, 1) });
        Check(!MotionPlanningService.Build(square, new PlanningOptions { Mode = InterpolationMode.Circular }, new MotionPoint(1, 1)).Program.Contains("CIRCLE"), "Cocircular square corners stay straight");
        DrawingPath peak = PathGeometry.Arc(0, 0, 1, 75, 30, 0.01);
        Reject(delegate { MotionPlanningService.Build(peak, new PlanningOptions { Mode = InterpolationMode.Circular, Spacing = 100,
            Mapping = new CanvasSettings(-2, 2, -2, 0.999, 100, 100, "mm") }, peak.Strokes[0][0]); }, "Arc interior extrema outside travel are rejected even when all vertices fit");
        DrawingPath reversal = PathGeometry.Arc(0, 0, 1, 0, 90, 0.001);
        List<MotionPoint> reverse = new List<MotionPoint>(reversal.Strokes[0]); reverse.Reverse(); reversal.Strokes[0].AddRange(reverse);
        MotionPlan reversed = MotionPlanningService.Build(reversal, new PlanningOptions { Mode = InterpolationMode.Circular }, new MotionPoint(1, 0));
        Check(reversed.Program.Contains("CIRCLE2") && reversed.Program.Contains("CIRCLE1"), "Arc reversal retains both travel directions");
        int[] systems = { 1, 8, 9, 10, 16 }, variables = { 5113, 5813, 5913, 6013, 6613 };
        for (int i = 0; i < systems.Length; i++)
            Check(MotionPlanningService.Build(PathGeometry.Line(0, 0, 1, 1), new PlanningOptions { Mode = InterpolationMode.Linear,
                CoordinateSystem = systems[i] }, new MotionPoint()).Program.Contains("I" + variables[i] + "=5"), "Native segmentation parameter bank " + systems[i]);
        Reject(delegate { new PlanningOptions { Mode = (InterpolationMode)99 }.Validate(); }, "Invalid interpolation is rejected");
    }
    private static void LinearTrajectorySampling()
    {
        List<MotionPoint> straight = new List<MotionPoint>();
        for (int i = 0; i <= 100; i++) straight.Add(new MotionPoint(i * 0.1, 0));
        straight.Add(new MotionPoint(10, 1));
        List<MotionPoint> simplified = PathGeometry.SimplifyCollinear(straight);
        Check(simplified.Count == 3 && simplified[0].X == 0 && simplified[1].X == 10 && simplified[1].Y == 0,
            "One hundred sampled points on a horizontal line reduce to its two ends without dropping the corner");
        List<MotionPoint> reversal = PathGeometry.SimplifyCollinear(new List<MotionPoint> {
            new MotionPoint(0, 0), new MotionPoint(1, 0), new MotionPoint(0, 0) });
        Check(reversal.Count == 3 && reversal[1].X == 1, "Collinear simplification retains a true reversal");

        DrawingPath path = PathGeometry.Line(0, 0, 10, 0);
        MotionPlan hostPlan = MotionPlanningService.Build(path, new PlanningOptions { Spacing = 0.1 }, new MotionPoint(0, 0));
        Check(hostPlan.Segments.Count == 1 && hostPlan.Segments[0].Start.X == 0 && hostPlan.Segments[0].End.X == 10,
            "A straight PVT path becomes a single LINEAR move using just its endpoints");
        Check(hostPlan.Program.Contains("LINEAR") && !hostPlan.Program.Contains("PVT ") && !hostPlan.Program.Contains("SPLINE1"),
            "Host-computed PVT program only contains lower-level LINEAR interpolation");

        MotionSegment curve = new MotionSegment { Mode = MotionSegmentMode.Cubic, Start = new MotionPoint(0, 0), End = new MotionPoint(10, 0),
            StartVelocity = new MotionPoint(0, 30), EndVelocity = new MotionPoint(0, -30), DurationMs = 1000 };
        MotionPlan curves = new MotionPlan { Drawing = PathGeometry.Line(0, 0, 10, 0), Options = new PlanningOptions(), InitialPosition = new MotionPoint(0, 0) };
        PlannedStroke source = new PlannedStroke { StopAfter = true }; source.Points.Add(curve.Start); source.Points.Add(curve.End); source.Segments.Add(curve);
        curves.Blocks.Add(source); curves.Segments.Add(curve);
        MotionPlan fine = LinearTrajectorySampler.Build(curves);
        Check(fine.Segments.Count > 2 && fine.Blocks[0].MaximumDeviation <= fine.Options.LinearizationTolerance,
            "Curved PVT geometry receives enough adaptive points to satisfy its error bound");
        double elapsed = 0;
        foreach (MotionSegment line in fine.Blocks[0].Segments)
        {
            Check(line.Mode == MotionSegmentMode.Linear, "Adaptive curve output uses straight-line segments");
            for (int sample = 0; sample <= 12; sample++)
            {
                double u = sample / 12.0;
                MotionPoint exact = curve.At((elapsed + line.DurationMs * u) / curve.DurationMs);
                Near(PathGeometry.SegmentDistance(exact, line.Start, line.End), 0, fine.Options.LinearizationTolerance + 1e-7,
                    "Each adaptive chord stays within the cubic geometry error");
            }
            elapsed += line.DurationMs;
        }
        PlanningOptions tighter = new PlanningOptions { LinearizationTolerance = 0.001 };
        MotionPlan strict = new MotionPlan { Drawing = curves.Drawing, Options = tighter, InitialPosition = curves.InitialPosition };
        PlannedStroke strictSource = new PlannedStroke { StopAfter = true }; strictSource.Points.Add(curve.Start); strictSource.Points.Add(curve.End); strictSource.Segments.Add(curve);
        strict.Blocks.Add(strictSource); strict.Segments.Add(curve);
        Check(LinearTrajectorySampler.Build(strict).Segments.Count > fine.Segments.Count,
            "Tighter tolerance adds samples only where the curve needs them");
        Reject(delegate { MotionPlanningService.Build(path, new PlanningOptions { LinearizationTolerance = 0 }, new MotionPoint()); },
            "Invalid curve error bound is rejected");
    }
    private static void Analysis(string output)
    {
        MotionPlan plan = MakePlan(InterpolationMode.PVT);
        TrajectoryRun delayed = new TrajectoryRun { Plan = plan, Simulation = true, Completed = true, Result = "完成", StartedUtc = DateTime.UtcNow };
        for (double t = 0; t <= plan.DurationMs + 100; t += 20) delayed.Samples.Add(new TrajectorySample(t, t, t, 2, plan.At(t - 80)));
        AnalysisResult result = TrajectoryAnalysis.Analyze(delayed);
        Check(result.EstimatedLagMs.HasValue, "Moving trace supports lag estimate"); Near(result.EstimatedLagMs.Value, 80, 10, "Known 80 ms lag recovered");
        Check(result.TrackingRms > 0.01 && result.QueryMean == 2, "Temporal error includes lag");
        MotionPlan straight = MotionPlanningService.Build(PathGeometry.Line(0, 0, 5, 0), new PlanningOptions(), new MotionPoint(0, 0));
        TrajectoryRun shifted = new TrajectoryRun { Plan = straight, Simulation = true, Result = "停止", StartedUtc = DateTime.UtcNow };
        for (double t = 0; t <= straight.DurationMs; t += 10) { MotionPoint p = straight.At(t); p.Y += 0.2; shifted.Samples.Add(new TrajectorySample(t, t, t, 1, p)); }
        AnalysisResult offset = TrajectoryAnalysis.Analyze(shifted);
        Near(offset.ContourRms, 0.2, 1e-8, "Known normal contour offset"); Near(offset.TrackingRms, 0.2, 1e-8, "Known temporal error");
        Check(offset.Text.Contains("未完整运行"), "Incomplete run is labeled");
        straight.Drawing.Strokes[0].Add(new MotionPoint(2.5, 0.5));
        AnalysisResult drawingPlan = TrajectoryAnalysis.Analyze(shifted);
        Check(drawingPlan.DrawingPlanDistanceSamples == 3, "Drawing-plan distance includes every drawing sample");
        Near(drawingPlan.DrawingPlanDistanceMean, 0.5 / 3, 1e-8, "Drawing-plan distance mean");
        Near(drawingPlan.DrawingPlanDistanceVariance, 1.0 / 18, 1e-8, "Drawing-plan distance population variance");
        Near(drawingPlan.DrawingPlanDistanceMax, 0.5, 1e-8, "Drawing-plan distance maximum");
        Check(drawingPlan.Text.Contains("绘图采样点到规划轨迹距离"), "Drawing-plan distance statistics are reported");
        string exported = RunDataExporter.Export(delayed, output);
        Check(File.ReadAllLines(Path.Combine(exported, "actual.csv")).Length == delayed.Samples.Count + 1, "Full feedback exported");
        Check(File.Exists(Path.Combine(exported, "drawing.csv")) && File.Exists(Path.Combine(exported, "planned.csv")), "Input and reference exported");
        string planned = File.ReadAllText(Path.Combine(exported, "planned.csv"));
        Check(planned.StartsWith("block,segment,transfer,stop_after,"), "Planned export includes stop boundaries");
        Check(planned.Contains(",True,"), "Planned export records explicit stop boundary");
        Reject(delegate { TrajectoryAnalysis.Analyze(new TrajectoryRun { Plan = straight }); }, "Empty samples cannot claim zero error");
        TrajectoryRun longRun = new TrajectoryRun { Plan = straight, Simulation = true, Result = "测试数据", StartedUtc = DateTime.UtcNow };
        for (int i = 0; i < 4101; i++) { double t = i * straight.DurationMs / 4100; longRun.Samples.Add(new TrajectorySample(t, t, t, 1, straight.At(t))); }
        Check(File.ReadAllLines(Path.Combine(RunDataExporter.Export(longRun, output), "actual.csv")).Length == 4102, "Analysis retains samples beyond canvas history limit");
    }
    private sealed class HomingTransport : IControllerTransport
    {
        public readonly List<string> Commands = new List<string>();
        public bool Ready = true;
        public string AxisStatus;
        public bool FailEnable;
        public double? PlcEnabledAt, HomeTriggeredAt;
        public bool IsConnected { get { return true; } }
        public string DeviceName { get { return "homing test controller"; } }
        public bool Connect(int ownerWindow) { return true; }
        public void Disconnect() { }
        public void Dispose() { }
        public void Download(string path) { throw new NotSupportedException(); }
        public CommandResult Send(string command)
        {
            Commands.Add(command);
            if (command == "ENABLE PLC 1")
            {
                if (FailEnable) throw new InvalidOperationException("PLC enable failed");
                PlcEnabledAt = MonotonicClock.NowMs;
            }
            if (command == "P801=1") HomeTriggeredAt = MonotonicClock.NowMs;
            return new CommandResult(command.EndsWith("?") ? AxisStatus ?? (Ready ? "882000000401" : "802000000401") : command.EndsWith("P") ? "0" : "", 0);
        }
    }
    private static void HardwareHoming()
    {
        using (ControllerSession session = new ControllerSession(null))
        {
            HomingTransport transport = new HomingTransport();
            typeof(ControllerSession).GetField("transport", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(session, transport);
            session.Home(1, 2, true, -1);
            Check(transport.Commands[transport.Commands.Count - 1] == "P801=1", "Hardware home sends the machine PLC trigger");
            Check(transport.Commands[transport.Commands.Count - 2] == "ENABLE PLC 1" && transport.HomeTriggeredAt.Value - transport.PlcEnabledAt.Value >= 500,
                "Hardware home enables PLC1 and waits at least 500 ms before P801=1");
            transport.Commands.Clear(); session.Home(2, 1, false, 7);
            Check(transport.Commands[transport.Commands.Count - 1] == "P801=1" && transport.Commands.Contains("ENABLE PLC 1") &&
                !transport.Commands.Contains("ENABLE PLC 7") && !transport.Commands.Exists(delegate(string command) { return command.EndsWith("HM"); }),
                "Hardware home uses the fixed PLC1 startup sequence regardless of the simulator PLC selection");
            transport.Commands.Clear(); session.Home(1, 2, true, -1, delegate { return true; });
            Check(transport.Commands.Count == 0, "Cancelled hardware home sends no trigger");
            transport.PlcEnabledAt = transport.HomeTriggeredAt = null;
            session.Home(1, 2, true, -1, delegate { return transport.PlcEnabledAt.HasValue && MonotonicClock.NowMs - transport.PlcEnabledAt.Value >= 75; });
            Check(transport.Commands.Contains("ENABLE PLC 1") && !transport.Commands.Contains("P801=1") && !transport.HomeTriggeredAt.HasValue,
                "Cancellation during the 500 ms delay suppresses the homing trigger");
            transport.Commands.Clear(); transport.FailEnable = true;
            Reject(delegate { session.Home(1, 2, true, -1); }, "Failed PLC enable reports an error");
            Check(!transport.Commands.Contains("P801=1"), "Failed PLC enable never triggers homing"); transport.FailEnable = false;
            transport.Ready = false; Reject(delegate { session.Home(1, 2, true, -1); }, "Hardware home still requires ready axes");
            Check(!transport.Commands.Contains("P801=1"), "Unready hardware cannot receive the home trigger");
            transport.Ready = true; transport.AxisStatus = "C82000000000"; transport.Commands.Clear(); session.Home(1, 2, true, -1);
            Check(transport.Commands.Contains("P801=1"), "Hardware PLC can retreat from a stationary negative limit without InPosition");
            transport.AxisStatus = null;
            transport.Ready = true; transport.Commands.Clear(); session.StopHome(1, 2, 7);
            Check(transport.Commands.IndexOf("P801=0") == 0 && transport.Commands.IndexOf("P802=0") == 1 && transport.Commands.Contains("#1J/") && transport.Commands.Contains("#2J/") && !transport.Commands.Contains("DISABLE PLC 7"),
                "Stopping hardware home clears both state machines before stopping axes and keeps the PLC running");
        }
    }
    private static void Simulator()
    {
        using (SimulatorTransport sim = new SimulatorTransport())
        {
            sim.Connect(0);
            Check(MotorStatus.Parse(sim.Send("#1?").Response).Ready, "Sim initial closed-loop state");
            sim.Send("#1HOMEZ"); Check(!MotorStatus.Parse(sim.Send("#1?").Response).HomeComplete, "HOMEZ does not prove mechanical homing");
            sim.Send("#1HM"); Check(MotorStatus.Parse(sim.Send("#1?").Response).Homing, "HM begins home search");
            Thread.Sleep(350); Check(MotorStatus.Parse(sim.Send("#1?").Response).HomeComplete, "HM completes home search");
            sim.Send("#1K"); Check(!MotorStatus.Parse(sim.Send("#1?").Response).Enabled, "Kill disables amplifier");
            Reject(delegate { sim.Send("#1J=100"); }, "Killed axis rejects queued movement");
            sim.Send("#1J/"); Check(MotorStatus.Parse(sim.Send("#1?").Response).Enabled, "J/ closes loop");
            MotionPlan plan = MotionPlanningService.Build(PathGeometry.Line(0, 0, 1, 2), new PlanningOptions { Speed = 100, Acceleration = 1000 }, new MotionPoint(0, 0));
            sim.StartPlan(plan, 0); Thread.Sleep(50);
            double x = Double.Parse(sim.Send("#1P").Response, CultureInfo.InvariantCulture), y = Double.Parse(sim.Send("#2P").Response, CultureInfo.InvariantCulture);
            Near(y, 2 * x, 5, "Both axes share path time");
            sim.StopPlan(); string p = sim.Send("#1P").Response; Thread.Sleep(100); Check(p == sim.Send("#1P").Response, "Stopping freezes planned trajectory");
            sim.Send("#1HOMEZ"); sim.Send("#2HOMEZ"); sim.StartPlan(plan, 0); sim.InjectFault(1);
            Check(!sim.PlanRunning && MotorStatus.Parse(sim.Send("#1?").Response).Fault, "Fault stops plan and exposes status");
        }
        MotorStatus status = MotorStatus.Parse("C02000004409"); Check(status.NegativeLimit && status.Fault && status.HomeComplete, "Known status mask decoding");
        Check(MotorStatus.Parse("882000000401").Ready, "Turbo enable in first word bit 19");
        Check(!MotorStatus.Parse("802000004401").Ready, "Reserved second word bit 14 cannot enable an axis");
        Check(MotorStatus.Parse("882000001001").Fault && MotorStatus.Parse("882000000801").Fault, "Latched desired/actual travel stop blocks motion");
        Check(CoordinateStatus.Parse("000001000000000000").Running, "Coordinate running bit");
        Check(CoordinateStatus.Parse("000000400000000000").Fault, "Coordinate runtime error bit");
        Check(CoordinateStatus.Parse("000000020000000000").InPosition, "Coordinate in-position bit");
        Reject(delegate { MotorStatus.Parse("0000"); }, "Malformed status rejected");
        Reject(delegate { CoordinateStatus.Parse("000000000000"); }, "Non-Turbo coordinate response rejected");
    }
    private static void Interface(string output)
    {
        using (Form1 main = new Form1())
        {
            main.Show(); Pump(200);
            ControllerSession session = Field<ControllerSession>(main, "session");
            ConnectionView connection = Field<ConnectionView>(main, "connection");
            PathView form = Field<PathView>(main, "pathView");
            Form owner = main;
            connection.ConnectButton.PerformClick();
            Until(delegate { return connection.DisconnectButton.Enabled; }, 5000, "Main simulation connects");
            Pump(200);
            int windows = 0;
            foreach (Form window in Application.OpenForms) if (window.TopLevel) windows++;
            Check(windows == 1, "All workflows share one top-level window");
            Check(main.Contains(form) && main.Contains(Field<ProgramEditorForm>(main, "editorWindow")) && main.Contains(Field<LogForm>(main, "logWindow")), "Path, editor and log are embedded in main window");
            DeviceConfiguration originalPlanning = new DeviceConfiguration(); form.SavePlanningSettings(originalPlanning);
            ComboBox interpolation = Field<ComboBox>(form, "interpolation");
            NumericUpDown samplePeriod = Field<NumericUpDown>(form, "followSamplePeriod");
            Check(!samplePeriod.Visible && samplePeriod.Value == 100,
                "Spline sample period defaults to 100 ms and stays out of PVT controls");
            interpolation.SelectedIndex = (int)InterpolationMode.Spline;
            Check(samplePeriod.Visible && samplePeriod.Enabled,
                "Spline sample period is editable only when Spline1 is selected");
            samplePeriod.Value = 200;
            DeviceConfiguration samplingSettings = new DeviceConfiguration(); form.SavePlanningSettings(samplingSettings);
            Check(samplingSettings.MouseSamplePeriodMs == 200,
                "Upper-computer sample period is included in saved planning settings");
            interpolation.SelectedIndex = (int)InterpolationMode.PVT;
            samplePeriod.Value = 100;
            Check(interpolation.Items.Count == 4 && interpolation.Items[2].ToString() == "直线插补" && interpolation.Items[3].ToString() == "圆弧插补", "Interpolation dropdown includes both native choices");
            Check(Field<Label>(form, "curveTolerance").Visible && Field<Label>(form, "curveTolerance").Text == "0.01",
                "PVT/Spline curve tolerance is shown as a geometric error");
            foreach (InterpolationMode mode in new InterpolationMode[] { InterpolationMode.Linear, InterpolationMode.Circular })
            {
                interpolation.SelectedIndex = (int)mode;
                Check(form.CurrentPlan == null && !Field<CheckBox>(form, "continuousPvt").Enabled, "Changing native mode invalidates plan and disables continuous PVT");
                Check(Field<Label>(form, "curveTolerance").Visible, "Curve tolerance remains visible for native modes");
                DeviceConfiguration saved = new DeviceConfiguration(); form.SavePlanningSettings(saved);
                string settingsFile = Path.Combine(output, "native-settings.xml"); DeviceConfigurationStore.Save(settingsFile, saved);
                form.ApplySavedPlanningSettings(DeviceConfigurationStore.Load(settingsFile));
                Check(interpolation.SelectedIndex == (int)mode, "Native interpolation survives profile save and reload");
                form.LoadDrawing(PathGeometry.Arc(0, 0, 0.5, 0, 360, 0.001)); form.GeneratePlan();
                Until(delegate { return form.CurrentPlan != null; }, 5000, "GUI generates native " + mode);
                Check(form.CurrentPlan.Options.Mode == mode, "GUI uses selected native mode");
                form.StartExecution(); Until(delegate { return form.CurrentRun != null && form.CurrentRun.Completed; }, 10000, "GUI completes native simulation " + mode);
                Near(form.LatestSnapshot.XCounts, 50, 0.1, "Native simulation final X counts");
                Near(form.LatestSnapshot.YCounts, 0, 0.1, "Native simulation final Y counts");
                string exported = RunDataExporter.Export(form.CurrentRun, output);
                Check(File.ReadAllText(Path.Combine(exported, "planned.csv")).Contains("segment_mode,center_x_mm,center_y_mm,sweep_radians"), "Native export retains geometry metadata");
                main.Size = main.MinimumSize; Pump(50);
                FlowLayoutPanel planning = Field<FlowLayoutPanel>(form, "planning");
                foreach (Control control in planning.Controls)
                    if (control.Visible) Check(planning.ClientRectangle.Contains(control.Bounds), "Native planning controls fit minimum window: " + control.Text + " " + control.Bounds + " in " + planning.ClientRectangle);
                SaveImage(main, output, "workflow-native-" + mode + ".png"); main.Size = new Size(1176, 830);
            }
            form.ApplySavedPlanningSettings(originalPlanning);
            {
                form.LoadDrawing(PathGeometry.Line(0, 0, 1, 1));
                form.GeneratePlan(); Until(delegate { return form.CurrentPlan != null; }, 5000, "Main view plans path");
                form.StartExecution();
                Check(!Field<NumericUpDown>(form, "coordinate").Enabled && !Field<NumericUpDown>(form, "lag").Enabled && !Field<NumericUpDown>(form, "scale").Enabled, "Execution locks advanced and transform parameters");
                Check(!connection.DisconnectButton.Enabled && !Field<MotionView>(main, "motion").MoveButton.Enabled, "Execution locks competing main actions");
                Until(delegate { return form.LatestSnapshot != null && form.CurrentRun.Samples.Count > 2; }, 5000, "Run sends live feedback to header");
                Check(Field<Label>(main, "xPosition").Text == "X " + (form.LatestSnapshot.XCounts / CanvasSettings.Default.XCountsPerUnit).ToString("0.000") + " mm", "Header displays planned execution feedback");
                Until(delegate { return form.CurrentRun != null && form.CurrentRun.Completed; }, 10000, "Main view runs and completes path");
                Check(form.CurrentRun.Samples.Count > 2, "Main view records actual feedback");
                Check(form.CurrentRun.Simulation, "Run identifies simulated data");
                form.Pages.SelectedIndex = 3;
                Field<Button>(form, "analyzeButton").PerformClick(); Until(delegate { return Field<TextBox>(form, "analysisText").Text.Contains("RMS"); }, 5000, "Analysis displayed");
                SaveImage(main, output, "workflow-analysis.png");
                Field<TabControl>(form, "tabs").SelectedIndex = 0;
                SaveImage(main, output, "workflow-path.png");
                main.Size = main.MinimumSize; Field<ComboBox>(form, "shape").SelectedIndex = 2; Pump(50); SaveImage(main, output, "workflow-minimum.png");
                FlowLayoutPanel geometry = Field<FlowLayoutPanel>(form, "geometry");
                foreach (Control control in geometry.Controls)
                    if (control.Visible) Check(geometry.ClientRectangle.Contains(control.Bounds), "Arc fields and mouse-follow control fit minimum window");
                FlowLayoutPanel pvtPlanning = Field<FlowLayoutPanel>(form, "planning");
                foreach (Control control in pvtPlanning.Controls)
                    if (control.Visible) Check(pvtPlanning.ClientRectangle.Contains(control.Bounds), "PVT planning controls fit minimum window");
                Console.WriteLine("Workflow: restore window size");
                main.Size = new Size(1176, 830); Pump(100);
                Console.WriteLine("Workflow: select device page");
                form.Pages.SelectedTab = form.SettingsPage;
                Console.WriteLine("Workflow: home axes");
                Field<Button>(form, "homeButton").PerformClick(); Until(delegate { return !form.IsExecuting && Field<Label>(form, "feedbackLabel").Text.Contains("机械回零完成"); }, 5000, "Restored mechanical home button waits for fresh transition and in-position");
                SaveImage(main, output, "workflow-device.png");
                // Complete a DXF -> SPLINE1 -> feedback -> export cycle through the real GUI/session.
                form.LoadDrawing(DxfReader.ReadText(Dxf("0\nLWPOLYLINE\n90\n4\n70\n1\n10\n-1\n20\n-1\n10\n1\n20\n-1\n10\n1\n20\n1\n10\n-1\n20\n1\n", 4), 0.01, 1));
                Field<ComboBox>(form, "interpolation").SelectedIndex = 1;
                form.GeneratePlan(); Until(delegate { return form.CurrentPlan != null; }, 5000, "Imported DXF spline plans");
                form.StartExecution(); Until(delegate { return form.CurrentRun != null && form.CurrentRun.Completed; }, 20000, "Imported DXF spline completes through GUI");
                string demo = RunDataExporter.Export(form.CurrentRun, output);
                string splineProgram = File.ReadAllText(Path.Combine(demo, "program.pmc"));
                Check(splineProgram.Contains("Host planning mode: Spline") && splineProgram.Contains("LINEAR") && !splineProgram.Contains("SPLINE1"),
                    "GUI exports host-planned Spline geometry as downstream LINEAR moves");
                Field<TabControl>(form, "tabs").SelectedIndex = 0; SaveImage(main, output, "workflow-dxf-spline.png");
                form.StartHoming(); Until(delegate { return !form.IsExecuting && Field<Label>(form, "feedbackLabel").Text.Contains("机械回零完成"); }, 5000, "Repeated home requires new transition");
                form.LoadDrawing(PathGeometry.Arc(0, 0, 4, 0, 360, 0.01)); form.GeneratePlan();
                Until(delegate { return form.CurrentPlan != null; }, 5000, "Second path plans");
                form.StartExecution(); Pump(250); form.Pages.SelectedTab = form.ProgramPage;
                Field<Button>(main, "globalStop").PerformClick();
                Until(delegate { return !form.IsExecuting; }, 5000, "Stop completes");
                Check(!form.CurrentRun.Completed && form.CurrentRun.Result.Contains("停止"), "Stopped run never marked complete");
                ControllerSnapshot before = null, after = null;
                Call(session, owner, delegate { before = session.ReadSnapshot(1, 2); }); Pump(150); Call(session, owner, delegate { after = session.ReadSnapshot(1, 2); });
                Near(before.XCounts, after.XCounts, 0.001, "Stopped main path does not restart");
                form.StartHoming(); Pump(80); form.StopExecution(); Until(delegate { return !form.IsExecuting; }, 5000, "Home can be cancelled");
                Call(session, owner, delegate { before = session.ReadSnapshot(1, 2); }); Pump(400); Call(session, owner, delegate { after = session.ReadSnapshot(1, 2); });
                Near(before.XCounts, after.XCounts, 0.001, "Cancelled home does not complete later");
                Call(session, owner, delegate { session.Move(1, 500, 15); }); Pump(150);
                Call(session, owner, delegate { session.SetSpeed(1, 0.01M); }); Pump(100);
                Field<ComboBox>(form, "homeTarget").SelectedIndex = 0; Field<NumericUpDown>(form, "homeTimeout").Value = 1;
                form.StartHoming(); Until(delegate { return !form.IsExecuting && Field<Label>(form, "feedbackLabel").Text.Contains("回零超时") && Field<Label>(form, "feedbackLabel").Text.Contains("已停稳"); }, 4000, "Homing timeout stops slow axis and verifies stopping");
                form.GeneratePlan(); Until(delegate { return form.CurrentPlan != null; }, 5000, "Replan at current position");
                form.StartExecution(); main.Close(); Until(delegate { return main.IsDisposed; }, 5000, "Main close cancels pending start and stops");
            }
        }
        using (Form owner = new Form())
        using (ControllerSession session = new ControllerSession())
        using (CanvasView canvases = new CanvasView())
        using (PathView hardware = new PathView(session, false, CanvasSettings.Default, false, 1, 2, canvases))
        {
            owner.Controls.Add(hardware); owner.Show();
            Call(session, owner, delegate { session.Connect(true, owner.Handle.ToInt32()); });
            {
                Pump(150); Field<CheckBox>(hardware, "hardwareConfirmed").Checked = true;
                Check(!Field<Button>(hardware, "homeButton").Enabled && !Field<Button>(hardware, "enableButton").Enabled, "Missing real calibration keeps hardware controls disabled");
                Check(!Field<ComboBox>(hardware, "homeTarget").Enabled && !Field<NumericUpDown>(hardware, "plcNumber").Enabled,
                    "Hardware home does not offer axis or PLC selection for the fixed trigger");
            }
            Call(session, owner, delegate { session.Disconnect(); }); owner.Close();
        }
    }
    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
            string output = args.Length > 0 ? args[0] : Path.GetTempPath(); Directory.CreateDirectory(output);
            Geometry(); Planning(); LinearTrajectorySampling(); NativeInterpolation(); Analysis(output); HardwareHoming(); Simulator(); Interface(output);
            Console.WriteLine("PASS: " + checks + " workflow assertions; simulation only, no hardware accessed."); return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }
}
