using System;
using System.Collections.Generic;
using Operations_Control.Models;

namespace Operations_Control.Motion
{
    // One distance/speed state and one B-spline history for the entire stroke.
    // Segment boundaries are geometry nodes, never rest-to-rest motion blocks.
    internal sealed class ContinuousSplineSampler
    {
        internal sealed class Sample
        {
            internal MotionPoint Point;
            internal double Distance, Speed;
            internal int Tail, Sequence;
            internal bool Final;
        }

        private sealed class Node
        {
            internal double Q, SpeedLimit, Acceleration, Backward, TimeMs, StartQ;
            internal int Sequence;
            internal MotionPoint Point;
            internal HermiteArcLengthTable Curve;
        }

        private const double Period = 0.020;
        private readonly List<Node> nodes = new List<Node>();
        private readonly UniformSplineStream history;
        private readonly CanvasSettings mapping;
        private readonly double vx, vy, ax, ay;
        private double distance, velocity, requestedSpeed;
        private int tail;

        internal ContinuousSplineSampler(MotionPoint initial, CanvasSettings mapping,
            double vx, double vy, double ax, double ay)
        {
            this.mapping = mapping; this.vx = vx; this.vy = vy; this.ax = ax; this.ay = ay;
            history = new UniformSplineStream(initial, Period * 1000);
            nodes.Add(new Node { Point = initial, SpeedLimit = Double.MaxValue,
                Acceleration = 0.4 * Math.Min(ax, ay) });
        }

        internal int PendingSegmentCount
        {
            get
            {
                int count = 0, previous = -1;
                for (int i = Upper(distance); i < nodes.Count; i++)
                    if (nodes[i].Sequence != previous) { count++; previous = nodes[i].Sequence; }
                return count == 0 && tail > 0 ? 1 : count;
            }
        }

        internal double OldestTimeMs
        { get { return nodes[Math.Min(Upper(distance), nodes.Count - 1)].TimeMs; } }

        internal void SetRequestedSpeed(double speed) { requestedSpeed = speed; }

        internal bool AddSegment(HermiteArcLengthTable curve, double timeMs, int sequence)
        {
            List<double> parameters = new List<double>();
            for (int i = 0; i <= 32; i++) parameters.Add(i / 32.0);
            if (curve.Segment.StationaryParameter.HasValue) parameters.Add(curve.Segment.StationaryParameter.Value);
            parameters.Sort();
            double start = nodes[nodes.Count - 1].Q;
            List<Node> added = new List<Node>();
            foreach (double s in parameters)
            {
                Node node = MakeNode(curve, s, start, timeMs, sequence);
                if (!mapping.Contains(node.Point)) return false;
                if (added.Count == 0 || node.Q - added[added.Count - 1].Q > 1e-12) added.Add(node);
                else
                {
                    Node duplicate = added[added.Count - 1];
                    duplicate.SpeedLimit = Math.Min(duplicate.SpeedLimit, node.SpeedLimit);
                    duplicate.Acceleration = Math.Min(duplicate.Acceleration, node.Acceleration);
                }
            }
            Node junction = nodes[nodes.Count - 1];
            junction.SpeedLimit = Math.Min(junction.SpeedLimit, added[0].SpeedLimit);
            junction.Acceleration = Math.Min(junction.Acceleration, added[0].Acceleration);
            if (nodes.Count == 1) junction.TimeMs = timeMs;
            for (int i = 1; i < added.Count; i++) nodes.Add(added[i]);
            return true;
        }

        private Node MakeNode(HermiteArcLengthTable table, double s, double start, double time, int sequence)
        {
            CausalHermiteSegment curve = table.Segment;
            MotionPoint d = curve.DerivativeS(s), dd = curve.SecondDerivativeS(s);
            double norm = Math.Sqrt(d.X * d.X + d.Y * d.Y);
            Node node = new Node { Q = start + table.LengthAtParameter(s), Point = curve.At(s),
                Curve = table, StartQ = start, TimeMs = time, Sequence = sequence };
            if (norm <= curve.H * 1e-10)
            { node.SpeedLimit = 0; node.Acceleration = 0.4 * Math.Min(ax, ay); return node; }
            double tx = d.X / norm, ty = d.Y / norm, projection = tx * dd.X + ty * dd.Y;
            double kx = (dd.X - tx * projection) / (norm * norm);
            double ky = (dd.Y - ty * projection) / (norm * norm);
            node.Acceleration = 0.4 * Math.Min(AxisLimit(ax, tx), AxisLimit(ay, ty));
            node.SpeedLimit = 0.95 * Math.Min(AxisLimit(vx, tx), AxisLimit(vy, ty));
            node.SpeedLimit = Math.Min(node.SpeedLimit,
                Math.Sqrt(0.4 * Math.Min(AxisLimit(ax, kx), AxisLimit(ay, ky))));
            // A geometric sampling budget, independent of the number/length of
            // mouse segments. Dense input must not impose a minimum time per point.
            double curvature = Math.Sqrt(kx * kx + ky * ky);
            if (curvature > 1e-14)
                node.SpeedLimit = Math.Min(node.SpeedLimit, Math.Sqrt(8 * 0.002 / curvature) / Period);
            return node;
        }

        private static double AxisLimit(double limit, double component)
        { return Math.Abs(component) < 1e-14 ? Double.MaxValue : limit / Math.Abs(component); }

        private int Upper(double q)
        {
            int low = 0, high = nodes.Count;
            while (low < high)
            {
                int middle = (low + high) / 2;
                if (nodes[middle].Q <= q) low = middle + 1; else high = middle;
            }
            return low;
        }

        // Preview is read-only with respect to traversal/history. A busy append
        // retains this same Sample; only Commit advances after controller acceptance.
        internal Sample Prepare()
        {
            int index = Upper(distance);
            if (index == nodes.Count)
            {
                if (tail == 0) return null;
                Node end = nodes[nodes.Count - 1];
                return Validate(new Sample { Point = end.Point, Distance = distance,
                    Tail = tail - 1, Sequence = end.Sequence, Final = tail == 1 });
            }
            if (requestedSpeed <= 0) return null;
            // Backward braking profile uses only curves already received. A new
            // point extends the horizon; it never revises Hermite geometry.
            double commandDeceleration = nodes[index - 1].Acceleration;
            for (int i = index; i < nodes.Count; i++) commandDeceleration = Math.Min(commandDeceleration, nodes[i].Acceleration);
            for (int i = index; i < nodes.Count; i++)
            {
                double braking = Math.Sqrt(Math.Max(0, velocity * velocity -
                    2 * commandDeceleration * (nodes[i].Q - distance)));
                nodes[i].Backward = Math.Min(nodes[i].SpeedLimit, Math.Max(requestedSpeed, braking));
            }
            nodes[nodes.Count - 1].Backward = 0;
            for (int i = nodes.Count - 2; i >= index; i--)
            {
                double a = Math.Min(nodes[i].Acceleration, nodes[i + 1].Acceleration);
                nodes[i].Backward = Math.Min(nodes[i].Backward,
                    Math.Sqrt(nodes[i + 1].Backward * nodes[i + 1].Backward + 2 * a * (nodes[i + 1].Q - nodes[i].Q)));
            }
            double q = distance, v = velocity, remaining = Period;
            MotionPoint point = nodes[index - 1].Point;
            int sequence = nodes[index].Sequence;
            while (remaining > 1e-12 && index < nodes.Count)
            {
                Node next = nodes[index], previous = nodes[index - 1];
                double ds = next.Q - q, a = Math.Min(previous.Acceleration, next.Acceleration);
                // Integration can finish within roundoff of a node. Snap the
                // negligible remainder before dividing by distance for braking.
                if (ds <= 1e-10)
                {
                    q = next.Q; v = Math.Min(v, next.Backward); point = next.Point;
                    sequence = next.Sequence; index++; continue;
                }
                double endSpeed = Math.Min(next.Backward, Math.Sqrt(v * v + 2 * a * ds));
                double acceleration = (endSpeed * endSpeed - v * v) / (2 * ds);
                if (Math.Abs(acceleration) > a * 1.00001)
                    throw new InvalidOperationException("连续样条的已知轨迹不足以满足制动约束。");
                if (v + endSpeed <= 1e-14)
                    throw new InvalidOperationException("连续样条的速度规划无法通过当前曲线。");
                double duration = 2 * ds / (v + endSpeed);
                sequence = next.Sequence;
                if (duration > remaining)
                {
                    q += v * remaining + 0.5 * acceleration * remaining * remaining;
                    v = Math.Max(0, v + acceleration * remaining);
                    point = next.Curve.AtLength(q - next.StartQ); remaining = 0;
                }
                else
                {
                    q = next.Q; v = endSpeed; point = next.Point;
                    remaining -= duration; index++;
                }
            }
            bool atEnd = index == nodes.Count;
            return Validate(new Sample { Point = point, Distance = q, Speed = atEnd ? 0 : v,
                Tail = atEnd ? 2 : 0, Sequence = sequence });
        }

        private Sample Validate(Sample sample)
        {
            if (!mapping.Contains(sample.Point)) throw new InvalidOperationException("Hermite 平滑轨迹超出坐标范围，已停止。");
            MotionSegment s = history.Preview(sample.Point);
            double px = TrajectoryMath.PeakVelocity(s.Start.X, s.End.X, s.StartVelocity.X, s.EndVelocity.X, Period);
            double py = TrajectoryMath.PeakVelocity(s.Start.Y, s.End.Y, s.StartVelocity.Y, s.EndVelocity.Y, Period);
            double pax = TrajectoryMath.PeakAcceleration(s.Start.X, s.End.X, s.StartVelocity.X, s.EndVelocity.X, Period);
            double pay = TrajectoryMath.PeakAcceleration(s.Start.Y, s.End.Y, s.StartVelocity.Y, s.EndVelocity.Y, Period);
            if (px > vx * (1 + 1e-9) || py > vy * (1 + 1e-9) || pax > ax * (1 + 1e-9) || pay > ay * (1 + 1e-9))
                throw new InvalidOperationException("连续样条插补超过轴速度或加速度限制，已停止。vx=" + px + "/" + vx +
                    ", vy=" + py + "/" + vy + ", ax=" + pax + "/" + ax + ", ay=" + pay + "/" + ay +
                    ", v=" + sample.Speed + ", q=" + sample.Distance);
            return sample;
        }

        internal void Commit(Sample sample)
        {
            history.Append(sample.Point);
            distance = sample.Distance; velocity = sample.Speed; tail = sample.Tail;
            int remove = Math.Min(nodes.Count - 1, Upper(distance) - 1);
            if (remove > 0) nodes.RemoveRange(0, remove);
        }
    }
}
