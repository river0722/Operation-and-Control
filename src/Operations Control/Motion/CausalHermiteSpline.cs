using System;
using System.Collections.Generic;
using Operations_Control.Models;

namespace Operations_Control.Motion
{
    // Spatial geometry only. Tangents are dP/du, never servo velocities.
    public sealed class CausalHermiteSegment
    {
        public MotionPoint P0 { get; private set; }
        public MotionPoint P1 { get; private set; }
        public MotionPoint D0 { get; private set; }
        public MotionPoint D1 { get; private set; }
        public double H { get; private set; }
        public double U0 { get; private set; }
        public double U1 { get { return U0 + H; } }
        public bool HasStationaryPoint { get; private set; }
        public double? StationaryParameter { get; private set; }
        private readonly MotionPoint m0, quadratic, cubic;

        public CausalHermiteSegment(MotionPoint p0, MotionPoint p1, MotionPoint d0, MotionPoint d1, double h)
            : this(p0, p1, d0, d1, h, 0) { }

        internal CausalHermiteSegment(MotionPoint p0, MotionPoint p1, MotionPoint d0, MotionPoint d1, double h, double u0)
        {
            ValidatePoint(p0); ValidatePoint(p1); ValidatePoint(d0); ValidatePoint(d1);
            if (!PlanningOptions.Finite(h) || h <= 0) throw new ArgumentOutOfRangeException("h");
            P0 = p0; P1 = p1; D0 = d0; D1 = d1; H = h; U0 = u0;
            m0 = new MotionPoint(h * d0.X, h * d0.Y);
            quadratic = new MotionPoint(3 * (p1.X - p0.X) - 2 * m0.X - h * d1.X,
                3 * (p1.Y - p0.Y) - 2 * m0.Y - h * d1.Y);
            cubic = new MotionPoint(-2 * (p1.X - p0.X) + m0.X + h * d1.X,
                -2 * (p1.Y - p0.Y) + m0.Y + h * d1.Y);
            ValidatePoint(m0); ValidatePoint(quadratic); ValidatePoint(cubic);
            bool useX = Math.Max(Math.Abs(m0.X), Math.Max(Math.Abs(quadratic.X), Math.Abs(cubic.X))) >=
                Math.Max(Math.Abs(m0.Y), Math.Max(Math.Abs(quadratic.Y), Math.Abs(cubic.Y)));
            double a = 3 * (useX ? cubic.X : cubic.Y), b = 2 * (useX ? quadratic.X : quadratic.Y), c = useX ? m0.X : m0.Y;
            double scale = Math.Max(Math.Abs(a), Math.Max(Math.Abs(b), Math.Abs(c)));
            if (scale == 0) HasStationaryPoint = true;
            else
            {
                a /= scale; b /= scale; c /= scale;
                if (Math.Abs(a) < 1e-14)
                    HasStationaryPoint = Math.Abs(b) > 1e-14 && IsStationary(-c / b);
                else
                {
                    double discriminant = b * b - 4 * a * c;
                    if (discriminant >= 0)
                    {
                        double q = -0.5 * (b + (b >= 0 ? 1 : -1) * Math.Sqrt(discriminant));
                        HasStationaryPoint = q == 0 ? IsStationary(-b / (2 * a)) : IsStationary(q / a) || IsStationary(c / q);
                    }
                }
            }
        }

        private bool IsStationary(double s)
        {
            if (s <= 0 || s >= 1) return false;
            MotionPoint d = DerivativeS(s);
            double scale = Math.Max(H, Math.Max(Math.Abs(m0.X) + Math.Abs(quadratic.X) + Math.Abs(cubic.X),
                Math.Abs(m0.Y) + Math.Abs(quadratic.Y) + Math.Abs(cubic.Y)));
            bool stationary = Math.Abs(d.X) <= 1e-12 * scale && Math.Abs(d.Y) <= 1e-12 * scale;
            if (stationary) StationaryParameter = s;
            return stationary;
        }

        public MotionPoint At(double s)
        {
            ValidateParameter(s);
            if (s == 0) return P0;
            if (s == 1) return P1;
            return new MotionPoint(P0.X + s * (m0.X + s * (quadratic.X + s * cubic.X)),
                P0.Y + s * (m0.Y + s * (quadratic.Y + s * cubic.Y)));
        }

        public MotionPoint DerivativeS(double s)
        {
            ValidateParameter(s);
            if (s == 0) return m0;
            if (s == 1) return new MotionPoint(H * D1.X, H * D1.Y);
            return new MotionPoint(m0.X + s * (2 * quadratic.X + 3 * s * cubic.X),
                m0.Y + s * (2 * quadratic.Y + 3 * s * cubic.Y));
        }

        public MotionPoint DerivativeU(double s)
        {
            ValidateParameter(s);
            if (s == 0) return D0;
            if (s == 1) return D1;
            MotionPoint d = DerivativeS(s);
            return new MotionPoint(d.X / H, d.Y / H);
        }

        public MotionPoint SecondDerivativeS(double s)
        {
            ValidateParameter(s);
            return new MotionPoint(2 * quadratic.X + 6 * s * cubic.X, 2 * quadratic.Y + 6 * s * cubic.Y);
        }

        // sampleCount is the total number of samples INCLUDING both endpoints.
        public IList<MotionPoint> Sample(int sampleCount)
        {
            if (sampleCount < 2) throw new ArgumentOutOfRangeException("sampleCount");
            List<MotionPoint> result = new List<MotionPoint>(sampleCount);
            for (int i = 0; i < sampleCount; i++) result.Add(At(i / (sampleCount - 1.0)));
            return result;
        }

        internal static void ValidatePoint(MotionPoint point)
        {
            if (!PlanningOptions.Finite(point.X) || !PlanningOptions.Finite(point.Y))
                throw new ArgumentException("Point/tangent must contain finite coordinates.");
        }

        private static void ValidateParameter(double s)
        {
            if (!PlanningOptions.Finite(s) || s < 0 || s > 1) throw new ArgumentOutOfRangeException("s");
        }
    }

    // Causal Piecewise Cubic Hermite Spline with Backward-Difference Tangents.
    // State is O(1); returned segments are immutable and never revised.
    public sealed class CausalHermiteSpline
    {
        private readonly double epsilon;
        private MotionPoint previousPoint, previousTangent;
        private bool hasPoint, hasTangent;
        public double U { get; private set; }

        public CausalHermiteSpline() : this(0.000001) { }
        public CausalHermiteSpline(double epsilon)
        {
            if (!PlanningOptions.Finite(epsilon) || epsilon <= 0) throw new ArgumentOutOfRangeException("epsilon");
            this.epsilon = epsilon;
        }

        public CausalHermiteSegment AddPoint(MotionPoint point)
        {
            CausalHermiteSegment.ValidatePoint(point);
            if (!hasPoint) { previousPoint = point; hasPoint = true; return null; }
            double dx = point.X - previousPoint.X, dy = point.Y - previousPoint.Y;
            double scale = Math.Max(Math.Abs(dx), Math.Abs(dy));
            double h = scale == 0 ? 0 : scale * Math.Sqrt((dx / scale) * (dx / scale) + (dy / scale) * (dy / scale));
            if (!PlanningOptions.Finite(h) || !PlanningOptions.Finite(U + h)) throw new ArgumentException("Chord parameter overflow.");
            // Ignored points do not change the accepted point, tangent or U.
            if (h < epsilon) return null;
            MotionPoint tangent = new MotionPoint(dx / h, dy / h);
            CausalHermiteSegment segment = new CausalHermiteSegment(previousPoint, point,
                hasTangent ? previousTangent : tangent, tangent, h, U);
            previousPoint = point; previousTangent = tangent; hasTangent = true; U += h;
            return segment;
        }

        public void Reset() { hasPoint = hasTangent = false; U = 0; }

        public static IList<MotionPoint> HermiteSegment(MotionPoint p0, MotionPoint p1, MotionPoint d0,
            MotionPoint d1, double h, int sampleCount)
        { return new CausalHermiteSegment(p0, p1, d0, d1, h).Sample(sampleCount); }
    }
}
