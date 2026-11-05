using System;
using System.Collections.Generic;
using Operations_Control.Models;

namespace Operations_Control.Motion
{
    // Numerical polyline length table. More intervals improve inverse accuracy;
    // cumulative chord parameter U is NOT the actual length of a curved segment.
    public sealed class HermiteArcLengthTable
    {
        private readonly double[] lengths;
        public CausalHermiteSegment Segment { get; private set; }
        public double Length { get { return lengths[lengths.Length - 1]; } }

        public HermiteArcLengthTable(CausalHermiteSegment segment) : this(segment, 512) { }
        public HermiteArcLengthTable(CausalHermiteSegment segment, int intervals)
        {
            if (segment == null) throw new ArgumentNullException("segment");
            if (intervals < 2 || intervals > 1000000) throw new ArgumentOutOfRangeException("intervals");
            Segment = segment; lengths = new double[intervals + 1];
            MotionPoint previous = segment.P0;
            for (int i = 1; i <= intervals; i++)
            {
                MotionPoint point = segment.At(i / (double)intervals);
                lengths[i] = lengths[i - 1] + PathGeometry.Distance(previous, point);
                if (!PlanningOptions.Finite(lengths[i])) throw new ArgumentException("Arc length overflow.");
                previous = point;
            }
        }

        public double ParameterAtLength(double distance)
        {
            if (!PlanningOptions.Finite(distance)) throw new ArgumentOutOfRangeException("distance");
            if (distance <= 0) return 0;
            if (distance >= Length) return 1;
            int low = 0, high = lengths.Length - 1;
            while (high - low > 1)
            {
                int middle = (low + high) / 2;
                if (lengths[middle] < distance) low = middle; else high = middle;
            }
            double span = lengths[high] - lengths[low];
            double fraction = span <= 0 ? 0 : (distance - lengths[low]) / span;
            return (low + fraction) / (lengths.Length - 1);
        }

        public MotionPoint AtLength(double distance) { return Segment.At(ParameterAtLength(distance)); }

        public double LengthAtParameter(double s)
        {
            if (!PlanningOptions.Finite(s) || s < 0 || s > 1) throw new ArgumentOutOfRangeException("s");
            double index = s * (lengths.Length - 1);
            int low = Math.Min(lengths.Length - 2, (int)index);
            return lengths[low] + (lengths[low + 1] - lengths[low]) * (index - low);
        }
    }

    // Single-threaded online consumer: call AddPoint on input and Advance on a
    // control tick. No trajectory is extrapolated beyond the received endpoint.
    public sealed class CausalHermiteFollower
    {
        private readonly CausalHermiteSpline spline = new CausalHermiteSpline();
        private readonly Queue<HermiteArcLengthTable> pending = new Queue<HermiteArcLengthTable>();
        private double distance;
        private bool hasPosition;
        private MotionPoint position;
        public int PendingSegmentCount { get { return pending.Count; } }
        public MotionPoint Position
        {
            get { if (!hasPosition) throw new InvalidOperationException("Receive the first point before advancing."); return position; }
        }

        public CausalHermiteSegment AddPoint(MotionPoint point)
        {
            CausalHermiteSegment segment = spline.AddPoint(point);
            if (!hasPosition) { position = point; hasPosition = true; }
            if (segment != null) pending.Enqueue(new HermiteArcLengthTable(segment));
            return segment;
        }

        // speed: position units/second; dtSeconds: seconds. No acceleration law.
        public MotionPoint Advance(double speed, double dtSeconds)
        {
            if (!PlanningOptions.Finite(speed) || speed < 0) throw new ArgumentOutOfRangeException("speed");
            if (!PlanningOptions.Finite(dtSeconds) || dtSeconds < 0) throw new ArgumentOutOfRangeException("dtSeconds");
            return AdvanceDistance(speed * dtSeconds);
        }

        public MotionPoint AdvanceDistance(double travel)
        {
            if (!PlanningOptions.Finite(travel) || travel < 0) throw new ArgumentOutOfRangeException("travel");
            if (!hasPosition) throw new InvalidOperationException("Receive the first point before advancing.");
            while (pending.Count > 0 && travel > 0)
            {
                HermiteArcLengthTable table = pending.Peek();
                double remaining = table.Length - distance;
                if (travel < remaining)
                {
                    distance += travel; position = table.AtLength(distance); return position;
                }
                travel -= remaining; position = table.Segment.P1;
                pending.Dequeue(); distance = 0;
            }
            // Drop unused travel on starvation, so a later point cannot cause a jump.
            return position;
        }

        public void Reset()
        { spline.Reset(); pending.Clear(); distance = 0; hasPosition = false; position = new MotionPoint(0, 0); }
    }
}
