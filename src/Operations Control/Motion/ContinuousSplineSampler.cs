using System;
using System.Collections.Generic;
using Operations_Control.Models;

namespace Operations_Control.Motion
{
    // Each received Hermite segment has its own constant arc-length speed.
    // Segment boundaries intentionally accept a speed step; output stays on TM20.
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
            internal double Q, Speed, TimeMs, StartQ;
            internal int Sequence;
            internal MotionPoint Point;
            internal HermiteArcLengthTable Curve;
        }

        private const double Period = 0.020;
        private readonly List<Node> nodes = new List<Node>();
        private readonly UniformSplineStream history;
        private readonly CanvasSettings mapping;
        private readonly double ax, ay;
        private double distance;
        private int tail;

        internal ContinuousSplineSampler(MotionPoint initial, CanvasSettings mapping,
            double ax, double ay)
        {
            this.mapping = mapping; this.ax = ax; this.ay = ay;
            history = new UniformSplineStream(initial, Period * 1000);
            nodes.Add(new Node { Point = initial, Speed = 0 });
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

        internal bool AddSegment(HermiteArcLengthTable curve, int periodMs, double timeMs, int sequence)
        {
            double speed = curve.Length * 1000 / periodMs;
            if (!PlanningOptions.Finite(speed) || speed <= 0) return false;
            List<double> parameters = new List<double>();
            for (int i = 0; i <= 32; i++) parameters.Add(i / 32.0);
            if (curve.Segment.StationaryParameter.HasValue) parameters.Add(curve.Segment.StationaryParameter.Value);
            parameters.Sort();
            double start = nodes[nodes.Count - 1].Q;
            List<Node> added = new List<Node>();
            foreach (double s in parameters)
            {
                Node node = MakeNode(curve, s, start, timeMs, sequence, speed);
                if (!mapping.Contains(node.Point)) return false;
                if (added.Count == 0 || node.Q - added[added.Count - 1].Q > 1e-12) added.Add(node);
            }
            Node junction = nodes[nodes.Count - 1];
            if (nodes.Count == 1) junction.TimeMs = timeMs;
            for (int i = 1; i < added.Count; i++) nodes.Add(added[i]);
            return true;
        }

        private Node MakeNode(HermiteArcLengthTable table, double s, double start, double time, int sequence, double speed)
        {
            Node node = new Node { Q = start + table.LengthAtParameter(s), Point = table.Segment.At(s),
                Curve = table, StartQ = start, TimeMs = time, Sequence = sequence, Speed = speed };
            return node;
        }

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
            double q = distance, speed = 0, remaining = Period;
            MotionPoint point = nodes[index - 1].Point;
            int sequence = nodes[index].Sequence;
            while (remaining > 1e-12 && index < nodes.Count)
            {
                Node next = nodes[index];
                double ds = next.Q - q;
                if (ds <= 1e-10)
                {
                    q = next.Q; point = next.Point;
                    sequence = next.Sequence; index++; continue;
                }
                speed = next.Speed;
                if (speed <= 0) throw new InvalidOperationException("Hermite 曲线段的规划速度无效。");
                double duration = ds / speed;
                sequence = next.Sequence;
                if (duration > remaining)
                {
                    q += speed * remaining;
                    point = next.Curve.AtLength(q - next.StartQ); remaining = 0;
                }
                else
                {
                    q = next.Q; point = next.Point;
                    remaining -= duration; index++;
                }
            }
            bool atEnd = index == nodes.Count;
            return Validate(new Sample { Point = point, Distance = q, Speed = atEnd ? 0 : speed,
                Tail = atEnd ? 2 : 0, Sequence = sequence });
        }

        private Sample Validate(Sample sample)
        {
            if (!mapping.Contains(sample.Point)) throw new InvalidOperationException("Hermite 平滑轨迹超出坐标范围，已停止。");
            MotionSegment s = history.Preview(sample.Point);
            double pax = TrajectoryMath.PeakAcceleration(s.Start.X, s.End.X, s.StartVelocity.X, s.EndVelocity.X, Period);
            double pay = TrajectoryMath.PeakAcceleration(s.Start.Y, s.End.Y, s.StartVelocity.Y, s.EndVelocity.Y, Period);
            if (pax > ax * (1 + 1e-9) || pay > ay * (1 + 1e-9))
                throw new InvalidOperationException("连续样条插补超过轴加速度限制，已停止。ax=" + pax + "/" + ax + ", ay=" + pay + "/" + ay +
                    ", v=" + sample.Speed + ", q=" + sample.Distance);
            return sample;
        }

        internal MotionSegment Commit(Sample sample)
        {
            MotionSegment segment = history.Append(sample.Point);
            distance = sample.Distance; tail = sample.Tail;
            int remove = Math.Min(nodes.Count - 1, Upper(distance) - 1);
            if (remove > 0) nodes.RemoveRange(0, remove);
            return segment;
        }
    }
}
