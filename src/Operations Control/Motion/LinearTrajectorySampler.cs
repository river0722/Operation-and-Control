using System;
using Operations_Control.Models;

namespace Operations_Control.Motion
{
    // Flatten host-planned PVT/Hermite and B-spline curves into timed LINEAR chords.
    public static class LinearTrajectorySampler
    {
        public const int MaximumSegments = 200000;
        private const double MaximumLinearTimeMs = 4000;
        private const double MinimumLinearTimeMs = 10;
        private const int MaximumDepth = 24;

        private sealed class Bezier
        {
            public MotionPoint A, B, C, D;
            public Bezier(MotionPoint a, MotionPoint b, MotionPoint c, MotionPoint d) { A = a; B = b; C = c; D = d; }
        }

        public static MotionPlan Build(MotionPlan curves)
        {
            PlanningOptions options = curves.Options;
            options.Validate();
            if (options.Mode != InterpolationMode.PVT && options.Mode != InterpolationMode.Spline) return curves;
            MotionPlan result = new MotionPlan { Drawing = curves.Drawing, Options = options, InitialPosition = curves.InitialPosition };
            foreach (PlannedStroke source in curves.Blocks)
            {
                PlannedStroke block = new PlannedStroke { Transfer = source.Transfer, StopAfter = source.StopAfter };
                block.Points.AddRange(source.Points);
                block.CurveSegments.AddRange(source.Segments);
                foreach (MotionSegment curve in source.Segments)
                {
                    double seconds = curve.DurationMs / 1000;
                    Bezier cubic = new Bezier(curve.Start,
                        new MotionPoint(curve.Start.X + curve.StartVelocity.X * seconds / 3, curve.Start.Y + curve.StartVelocity.Y * seconds / 3),
                        new MotionPoint(curve.End.X - curve.EndVelocity.X * seconds / 3, curve.End.Y - curve.EndVelocity.Y * seconds / 3),
                        curve.End);
                    Flatten(cubic, curve.DurationMs, 0, options.LinearizationTolerance, block, result);
                }
                result.Blocks.Add(block);
            }
            if (result.DurationMs > 3600000) throw new ArgumentException("离散后的运行时间超过一小时，请拆分任务。");
            return result;
        }

        private static void Flatten(Bezier curve, double duration, int depth, double tolerance, PlannedStroke block, MotionPlan plan)
        {
            double error = Math.Max(PathGeometry.SegmentDistance(curve.B, curve.A, curve.D),
                PathGeometry.SegmentDistance(curve.C, curve.A, curve.D));
            if (error <= tolerance && duration <= MaximumLinearTimeMs)
            {
                block.MaximumDeviation = Math.Max(block.MaximumDeviation, error);
                AddLinear(curve.A, curve.D, duration, block, plan);
                return;
            }
            if (depth >= MaximumDepth) throw new ArgumentException("曲线无法在设定误差内离散，请放宽曲线误差。");
            MotionPoint ab = PathGeometry.Lerp(curve.A, curve.B, 0.5), bc = PathGeometry.Lerp(curve.B, curve.C, 0.5), cd = PathGeometry.Lerp(curve.C, curve.D, 0.5);
            MotionPoint abc = PathGeometry.Lerp(ab, bc, 0.5), bcd = PathGeometry.Lerp(bc, cd, 0.5);
            MotionPoint middle = PathGeometry.Lerp(abc, bcd, 0.5);
            Flatten(new Bezier(curve.A, ab, abc, middle), duration * 0.5, depth + 1, tolerance, block, plan);
            Flatten(new Bezier(middle, bcd, cd, curve.D), duration * 0.5, depth + 1, tolerance, block, plan);
        }

        private static void AddLinear(MotionPoint start, MotionPoint end, double duration, PlannedStroke block, MotionPlan plan)
        {
            if (duration > MaximumLinearTimeMs) throw new ArgumentException("直线插补时间超过控制器上限。");
            duration = Math.Max(MinimumLinearTimeMs, duration);
            MotionPoint velocity = new MotionPoint((end.X - start.X) * 1000 / duration, (end.Y - start.Y) * 1000 / duration);
            if (PathGeometry.Distance(start, end) < 1e-9) return;
            if (!PlanningOptions.Finite(velocity.X) || !PlanningOptions.Finite(velocity.Y)) throw new ArgumentException("离散轨迹速度超出数值范围。");
            if (block.Segments.Count > 0 && CanJoin(block.Segments[block.Segments.Count - 1], start, velocity, duration))
            {
                MotionSegment previous = block.Segments[block.Segments.Count - 1];
                previous.End = end; previous.DurationMs += duration; previous.EndVelocity = velocity;
                plan.DurationMs += duration;
                return;
            }
            if (plan.Segments.Count >= MaximumSegments) throw new ArgumentException("离散直线段数超过 200000，请放宽曲线误差。");
            MotionSegment segment = new MotionSegment { Mode = MotionSegmentMode.Linear, Start = start, End = end,
                StartVelocity = velocity, EndVelocity = velocity, DurationMs = duration, StartMs = plan.DurationMs, Transfer = block.Transfer };
            TrajectoryPlanner.CheckExtrema(segment, plan.Options.Mapping);
            block.Segments.Add(segment); plan.Segments.Add(segment); plan.DurationMs += duration;
        }

        private static bool CanJoin(MotionSegment previous, MotionPoint start, MotionPoint velocity, double duration)
        {
            if (PathGeometry.Distance(previous.End, start) > 1e-8 || previous.DurationMs + duration > MaximumLinearTimeMs) return false;
            if (PathGeometry.Distance(previous.EndVelocity, previous.StartVelocity) > 1e-7 || PathGeometry.Distance(velocity, previous.EndVelocity) > 1e-7) return false;
            return true;
        }
    }
}
