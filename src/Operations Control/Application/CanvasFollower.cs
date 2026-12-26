using Operations_Control.Communication;
using System;
using System.Collections.Generic;
using System.Threading;
using Operations_Control.Models;
using Operations_Control.Motion;

namespace Operations_Control.Application
{
    public sealed class FollowDistanceStatistics
    {
        public int Samples;
        public double Mean, Variance, Maximum;
        public bool HasData { get { return Samples > 0; } }
    }

    public sealed class CanvasFollower
    {
        public const double DefaultDelayMs = 100;
        public const double StartToleranceMm = 0.5;
        private const double SampleMs = 20, MouseSampleMs = 100, ContourToleranceMm = 0.02, MaximumInputAgeMs = 15000;
        private const double MaximumPreviousWeight = 0.25;
        public const double ArrivalToleranceMm = 0.05;
        private sealed class PendingPoint
        {
            public MotionPoint Point;
            public double TimeMs, DistanceMm, DurationMs;
            public int Sequence;
            public HermiteArcLengthTable Curve;
            public PendingPoint(MotionPoint point, double timeMs) { Point = point; TimeMs = timeMs; }
        }
        private sealed class Segment
        {
            public MotionPoint End, Velocity;
            public double Duration;
            public ContinuousSplineSampler.Sample SplineSample;
        }

        private readonly IControllerSession session;
        private readonly Func<double> now;
        private readonly Queue<PendingPoint> points = new Queue<PendingPoint>();
        private readonly Queue<PendingPoint> samplePoints = new Queue<PendingPoint>();
        private readonly FollowTiming timing = new FollowTiming();
        private readonly List<MotionPoint> followInputPoints = new List<MotionPoint>();
        private readonly List<MotionPoint> followPlanPoints = new List<MotionPoint>();
        private FollowDistanceStatistics followDistance = new FollowDistanceStatistics();
        private readonly CausalHermiteSpline mouseSpline = new CausalHermiteSpline(0.0001);
        private ContinuousSplineSampler continuousSpline;
        private MotionPoint latestMousePoint;
        private readonly object timingLock = new object();
        private int inputSequence;
        private int generation, xMotor, yMotor, coordinateSystem, stepsRemaining, sourceSteps;
        private bool pending, configured, streaming, streamStarted, hasFallback, sourcePlanned;
        private InterpolationMode mode;
        private decimal speed;
        private decimal ySpeed;
        private double delayMs, executionEnd, retryAt, sourceDuration;
        private double maximumXAcceleration = 100000, maximumYAcceleration = 100000;
        private MotionPoint latestFallback, lastPoint, lastSubmitted, lastFilteredPoint, lastSampledPoint, lastVelocity, sourceStep;
        private bool hasSubmitted;
        private bool timedInput;
        private bool hasLatestMousePoint;
        private int mouseSamplePeriodMs = (int)MouseSampleMs;
        private double sampleAt, sampleDistance, lastInputAt, nextMouseSampleAt;
        private CanvasSettings mapping;
        private PendingPoint source, lookahead;
        private MotionSegment sourceCurve;
        private Segment prepared;
        public bool Active { get; private set; }
        public bool WaitingForBuffer { get; private set; }
        public int PendingPointCount { get { return continuousSpline != null ? continuousSpline.PendingSegmentCount :
            samplePoints.Count + points.Count + (source == null ? 0 : 1) + (lookahead == null ? 0 : 1); } }
        public event EventHandler Failed;
        public string Error { get; private set; }
        public double FollowSpeedMmPerSecond { get; private set; }
        public double MouseSpeedMmPerSecond { get; private set; }
        public double SmoothedMouseSpeedMmPerSecond { get; private set; }
        public bool SpeedLimited { get; private set; }
        public FollowTiming Timing { get { lock (timingLock) { return timing.Copy(); } } }
        public FollowDistanceStatistics DistanceStatistics { get { return followDistance; } }
        public int FollowInputSampleCount { get { return followInputPoints.Count; } }

        public CanvasFollower(IControllerSession session) : this(session, delegate { return MonotonicClock.NowMs; }) { }
        public CanvasFollower(IControllerSession session, Func<double> now) { this.session = session; this.now = now; }

        public void Begin(int x, int y, decimal velocity)
        { Begin(x, y, velocity, CanvasSettings.Default, 1, DefaultDelayMs, new MotionPoint(0, 0), InterpolationMode.PVT); }

        public void Begin(int x, int y, decimal velocity, CanvasSettings settings, int cs, double followDelayMs, MotionPoint initial)
        { Begin(x, y, velocity, settings, cs, followDelayMs, initial, InterpolationMode.PVT); }

        public void BeginPath(int x, int y, decimal maximumXCountsPerMs, decimal maximumYCountsPerMs,
            CanvasSettings settings, int cs, double followDelayMs, MotionPoint initial, InterpolationMode interpolation)
        { BeginPath(x, y, maximumXCountsPerMs, maximumYCountsPerMs, 12M, 12M, settings, cs, followDelayMs, initial, interpolation); }

        public void BeginPath(int x, int y, decimal maximumXCountsPerMs, decimal maximumYCountsPerMs,
            decimal maximumXCountsPerMsSquared, decimal maximumYCountsPerMsSquared,
            CanvasSettings settings, int cs, double followDelayMs, MotionPoint initial, InterpolationMode interpolation)
        {
            if (!(session is IStreamingTrajectorySession)) throw new InvalidOperationException("当前会话不支持同步轨迹随动。");
            if (maximumXCountsPerMs <= 0 || maximumXCountsPerMs > AxisConfiguration.MaximumSupportedSpeedCtPerMs ||
                maximumYCountsPerMs <= 0 || maximumYCountsPerMs > AxisConfiguration.MaximumSupportedSpeedCtPerMs)
                throw new ArgumentOutOfRangeException("maximumXCountsPerMs");
            if (maximumXCountsPerMsSquared <= 0 || maximumYCountsPerMsSquared <= 0)
                throw new ArgumentOutOfRangeException("maximumXCountsPerMsSquared");
            Begin(x, y, maximumXCountsPerMs, settings, cs, followDelayMs, initial, interpolation);
            ySpeed = maximumYCountsPerMs;
            maximumXAcceleration = (double)maximumXCountsPerMsSquared * 1000000 / mapping.XCountsPerUnit;
            maximumYAcceleration = (double)maximumYCountsPerMsSquared * 1000000 / mapping.YCountsPerUnit;
        }

        public void BeginTimedPath(int x, int y, decimal maximumXCountsPerMs, decimal maximumYCountsPerMs,
            decimal maximumXCountsPerMsSquared, decimal maximumYCountsPerMsSquared,
            CanvasSettings settings, int cs, double followDelayMs, MotionPoint initial, InterpolationMode interpolation)
        {
            BeginTimedPath(x, y, maximumXCountsPerMs, maximumYCountsPerMs, maximumXCountsPerMsSquared,
                maximumYCountsPerMsSquared, settings, cs, followDelayMs, initial, interpolation, (int)MouseSampleMs);
        }

        public void BeginTimedPath(int x, int y, decimal maximumXCountsPerMs, decimal maximumYCountsPerMs,
            decimal maximumXCountsPerMsSquared, decimal maximumYCountsPerMsSquared,
            CanvasSettings settings, int cs, double followDelayMs, MotionPoint initial, InterpolationMode interpolation, int inputSamplePeriodMs)
        {
            if (inputSamplePeriodMs < 20 || inputSamplePeriodMs > 2000 || inputSamplePeriodMs % 20 != 0)
                throw new ArgumentOutOfRangeException("inputSamplePeriodMs");
            BeginPath(x, y, maximumXCountsPerMs, maximumYCountsPerMs, maximumXCountsPerMsSquared, maximumYCountsPerMsSquared,
                settings, cs, followDelayMs, initial, interpolation);
            timedInput = true; lastSubmitted = lastFilteredPoint = lastSampledPoint = initial; hasSubmitted = true; sampleAt = lastInputAt = now();
            mouseSamplePeriodMs = inputSamplePeriodMs; nextMouseSampleAt = now() + mouseSamplePeriodMs;
            mouseSpline.AddPoint(initial);
            if (mode == InterpolationMode.Spline)
                continuousSpline = new ContinuousSplineSampler(initial, mapping,
                    maximumXAcceleration, maximumYAcceleration);
        }

        public void BeginMouseSampling(MotionPoint point)
        {
            if (!Active || !timedInput || mode != InterpolationMode.Spline || !Finite(point)) return;
            latestMousePoint = point; hasLatestMousePoint = true;
            nextMouseSampleAt = now() + mouseSamplePeriodMs;
        }

        public void UpdateMousePointerMm(MotionPoint point)
        {
            if (!Active || !timedInput || mode != InterpolationMode.Spline || !Finite(point)) return;
            latestMousePoint = point; hasLatestMousePoint = true;
        }

        public void Begin(int x, int y, decimal velocity, CanvasSettings settings, int cs, double followDelayMs, MotionPoint initial, InterpolationMode interpolation)
        {
            if (x == y || x < 1 || x > 8 || y < 1 || y > 8) throw new ArgumentException("X/Y 必须选择不同的有效电机。");
            if (velocity <= 0 || velocity > AxisConfiguration.MaximumSupportedSpeedCtPerMs) throw new ArgumentOutOfRangeException("velocity");
            if (settings == null || cs < 1 || cs > 16 || !PlanningOptions.Finite(followDelayMs) || followDelayMs < 0 || followDelayMs > 2000)
                throw new ArgumentException("鼠标随动坐标或延迟参数无效。");
            Interlocked.Increment(ref generation);
            points.Clear(); samplePoints.Clear(); source = lookahead = null; prepared = null; sourceCurve = null;
            mouseSpline.Reset(); continuousSpline = null;
            xMotor = x; yMotor = y; speed = velocity; coordinateSystem = cs; mapping = settings; mode = interpolation;
            ySpeed = velocity;
            maximumXAcceleration = maximumYAcceleration = 100000;
            lastVelocity = new MotionPoint(0, 0);
            FollowSpeedMmPerSecond = 0;
            timedInput = SpeedLimited = false; sampleDistance = 0;
            MouseSpeedMmPerSecond = SmoothedMouseSpeedMmPerSecond = 0;
            followInputPoints.Clear(); followPlanPoints.Clear(); followDistance = new FollowDistanceStatistics();
            followInputPoints.Add(initial); followPlanPoints.Add(initial);
            lock (timingLock) { timing.Reset(); inputSequence = 0; }
            delayMs = followDelayMs; lastPoint = initial; executionEnd = retryAt = 0;
            pending = configured = streamStarted = hasFallback = hasSubmitted = sourcePlanned = WaitingForBuffer = false;
            hasLatestMousePoint = false; nextMouseSampleAt = 0;
            streaming = session is IStreamingTrajectorySession;
            Error = null; Active = true;
        }

        public void SubmitMm(MotionPoint point)
        {
            if (!Active || !Finite(point)) return;
            if (!mapping.Contains(point)) { Fail("鼠标随动目标超出坐标范围，已停止。"); return; }
            if (hasSubmitted && PathGeometry.Distance(lastSubmitted, point) < 0.0001) return;
            if (PendingPointCount >= 10000) { Fail("待发送轨迹过多，已停止；请缩短连续拖画时间。"); return; }
            double inputAt = now();
            if (timedInput && mode == InterpolationMode.PVT) lastInputAt = inputAt;
            lock (timingLock)
            {
                CausalHermiteSegment curve = timedInput && mode == InterpolationMode.Spline ? mouseSpline.AddPoint(point) : null;
                if (timedInput && mode == InterpolationMode.Spline && curve == null) return;
                PendingPoint input = new PendingPoint(point, inputAt) { Sequence = ++inputSequence };
                if (timedInput)
                {
                    double rawDistance = PathGeometry.Distance(lastSubmitted, point);
                    if (mode == InterpolationMode.Spline)
                    {
                        // Preserve the sampled endpoint and preceding causal tangent.
                        input.Curve = new HermiteArcLengthTable(curve);
                        input.DistanceMm = input.Curve.Length;
                        if (!continuousSpline.AddSegment(input.Curve, mouseSamplePeriodMs, inputAt, input.Sequence))
                        { Fail("Hermite 平滑轨迹超出坐标范围，已停止。"); return; }
                    }
                    else
                    {
                        sampleDistance += rawDistance;
                        // PVT retains its existing causal point filter.
                        double weight = rawDistance <= ContourToleranceMm ? MaximumPreviousWeight :
                            Math.Min(MaximumPreviousWeight, ContourToleranceMm / (rawDistance - ContourToleranceMm));
                        input.Point = new MotionPoint((weight * lastSubmitted.X + point.X) / (weight + 1),
                            (weight * lastSubmitted.Y + point.Y) / (weight + 1));
                        input.DistanceMm = PathGeometry.Distance(lastFilteredPoint, input.Point);
                        samplePoints.Enqueue(input);
                    }
                    lastFilteredPoint = input.Point;
                }
                else points.Enqueue(input);
                timing.SetInput(point, inputAt);
            }
            lastSubmitted = point; hasSubmitted = true;
            followInputPoints.Add(point);
        }

        private void AddPlannedSegment(MotionSegment segment)
        {
            if (followPlanPoints.Count == 0) followPlanPoints.Add(segment.Start);
            for (int i = 1; i <= 32; i++)
            {
                MotionPoint point = segment.At(i / 32.0);
                if (PathGeometry.Distance(followPlanPoints[followPlanPoints.Count - 1], point) > 0.000001)
                    followPlanPoints.Add(point);
            }
        }

        private void CaptureDistanceStatistics()
        {
            FollowDistanceStatistics result = new FollowDistanceStatistics();
            if (followInputPoints.Count == 0 || followPlanPoints.Count == 0) { followDistance = result; return; }
            double mean = 0, squaredDeviation = 0;
            foreach (MotionPoint input in followInputPoints)
            {
                double distance = Double.PositiveInfinity;
                if (followPlanPoints.Count == 1) distance = PathGeometry.Distance(input, followPlanPoints[0]);
                else for (int i = 1; i < followPlanPoints.Count; i++) distance = Math.Min(distance, PathGeometry.SegmentDistance(input, followPlanPoints[i - 1], followPlanPoints[i]));
                int count = ++result.Samples; double delta = distance - mean;
                mean += delta / count; squaredDeviation += delta * (distance - mean); result.Maximum = Math.Max(result.Maximum, distance);
            }
            result.Mean = mean; result.Variance = Math.Max(0, squaredDeviation / result.Samples); followDistance = result;
        }

        // Feed the latest controller feedback into the current target timing.
        // The arrival timestamp is the controller sample timestamp, so the
        // displayed latency includes communication and feedback sampling.
        public bool RecordFeedback(MotionPoint actual, double feedbackAtMs)
        {
            lock (timingLock)
            {
                if (!Active || !timing.HasTarget || !timing.ControllerAcceptedAtMs.HasValue || timing.ArrivedAtMs.HasValue) return false;
                if (feedbackAtMs < timing.ControllerAcceptedAtMs.Value || !Finite(actual)) return false;
                if (PathGeometry.Distance(actual, timing.Target) > ArrivalToleranceMm) return false;
                timing.ArrivedAtMs = feedbackAtMs;
                return true;
            }
        }

        // Compatibility for older count-based callers.
        public void Submit(MotionPoint target)
        { if (Active && Finite(target)) { latestFallback = target; hasFallback = true; } }

        public void Pump()
        {
            if (!Active) return;
            double time = now();
            if (timedInput && mode == InterpolationMode.Spline && hasLatestMousePoint && time >= nextMouseSampleAt)
            {
                SubmitMm(latestMousePoint);
                do { nextMouseSampleAt += mouseSamplePeriodMs; } while (nextMouseSampleAt <= time);
            }
            if (timedInput && mode == InterpolationMode.PVT) SampleInput(time);
            double oldest = source != null ? source.TimeMs : lookahead != null ? lookahead.TimeMs : points.Count > 0 ? points.Peek().TimeMs : samplePoints.Count > 0 ? samplePoints.Peek().TimeMs : time;
            if (continuousSpline != null) oldest = continuousSpline.PendingSegmentCount > 0 ? continuousSpline.OldestTimeMs : time;
            if (time - oldest > MaximumInputAgeMs) { Fail("鼠标轨迹已积压超过 15 秒，已停止；请检查平台速度与通信。"); return; }
            if (pending) return;
            // Bound submitted lookahead without blocking the COM/UI thread.
            if (time < retryAt || executionEnd - time > 300) { WaitingForBuffer = true; return; }
            WaitingForBuffer = false;
            if (timedInput && mode == InterpolationMode.PVT && source != null && lookahead == null && points.Count > 0)
                lookahead = TakeNext(source.Point);
            if (timedInput && mode == InterpolationMode.PVT && source != null && lookahead == null && time - lastInputAt < MouseSampleMs)
                return;
            if (continuousSpline != null)
            {
                if (prepared == null)
                {
                    if (continuousSpline.OldestTimeMs > time - delayMs) return;
                    ContinuousSplineSampler.Sample next;
                    try { next = continuousSpline.Prepare(); }
                    catch (InvalidOperationException error) { Fail(error.Message); return; }
                    if (next == null) { FollowSpeedMmPerSecond = 0; return; }
                    prepared = new Segment { End = next.Point, Duration = SampleMs, SplineSample = next };
                    FollowSpeedMmPerSecond = next.Speed;
                    SpeedLimited = next.Speed + 1e-9 < SmoothedMouseSpeedMmPerSecond;
                }
            }
            else if (prepared == null)
            {
                if (source == null)
                {
                    if (streaming)
                    {
                        if (lookahead != null)
                        {
                            if (lookahead.TimeMs > time - delayMs) return;
                            source = lookahead; lookahead = null;
                        }
                        else
                        {
                            if (points.Count == 0 || points.Peek().TimeMs > time - delayMs) return;
                            source = TakeNext(lastPoint);
                        }
                        // Freeze the next chord before choosing this chord's terminal
                        // velocity. Do not later simplify away a braking constraint.
                        if (mode != InterpolationMode.Spline && points.Count > 0) lookahead = TakeNext(source.Point);
                    }
                    else
                    {
                        if (!hasFallback) return;
                        source = new PendingPoint(mapping.FromCounts(latestFallback.X, latestFallback.Y), time);
                    }
                }
                if (source != null && !sourcePlanned)
                {
                double distance = PathGeometry.Distance(source.Point, lastPoint);
                    // Sampling time determines the requested speed; axis constraints
                    // may lengthen motion time, without discarding the path.
                    double requestedTime = Math.Max(SampleMs, source.DurationMs);
                    if (mode == InterpolationMode.Spline)
                    {
                        double interval = SampleMs / 1000;
                        double xSpeed = (double)speed * 1000 / mapping.XCountsPerUnit, ySpeedMm = (double)ySpeed * 1000 / mapping.YCountsPerUnit;
                        double xStep = Math.Min(xSpeed * interval, 0.5 * maximumXAcceleration * interval * interval);
                        double yStep = Math.Min(ySpeedMm * interval, 0.5 * maximumYAcceleration * interval * interval);
                        double step = Math.Max(0.000001, Math.Min(xStep, yStep));
                        double splineDuration = Math.Max(requestedTime, 1500 * Math.Max(Math.Abs(source.Point.X - lastPoint.X) / Math.Max(0.000001, xSpeed), Math.Abs(source.Point.Y - lastPoint.Y) / Math.Max(0.000001, ySpeedMm)));
                        splineDuration = Math.Max(splineDuration, 1000 * Math.Sqrt(6 * distance / Math.Max(0.000001, Math.Min(maximumXAcceleration, maximumYAcceleration))));
                        int movingSteps = Math.Max(1, (int)Math.Ceiling(Math.Max(distance / step, splineDuration / SampleMs)));
                        sourceSteps = stepsRemaining = movingSteps + 2;
                        sourceDuration = SampleMs; sourceCurve = null;
                        sourceStep = new MotionPoint((source.Point.X - lastPoint.X) / movingSteps, (source.Point.Y - lastPoint.Y) / movingSteps);
                        FollowSpeedMmPerSecond = distance * 1000 / (sourceSteps * sourceDuration);
                        SpeedLimited = timedInput && sourceSteps * sourceDuration > source.DurationMs * 1.001;
                    }
                    else
                    {
                    double safeTime = SafeTime(lastPoint, source.Point, requestedTime);
                    MotionPoint endVelocity = new MotionPoint(0, 0);
                    if (distance > 1e-9 && lookahead != null)
                    {
                        double nextDistance = PathGeometry.Distance(source.Point, lookahead.Point);
                        double dx = source.Point.X - lastPoint.X, dy = source.Point.Y - lastPoint.Y;
                        double nx = lookahead.Point.X - source.Point.X, ny = lookahead.Point.Y - source.Point.Y;
                        if (nextDistance > 1e-9)
                        {
                            double nextTime = SafeTime(source.Point, lookahead.Point, Math.Max(SampleMs, lookahead.DurationMs));
                            if (timedInput)
                                endVelocity = JunctionVelocity(dx, dy, nx, ny, distance, nextDistance, safeTime, nextTime);
                            else if (dx * nx + dy * ny > 0 && Math.Abs(dx * ny - dy * nx) <= 1e-9 * distance * nextDistance)
                            {
                                double terminal = Math.Min(distance * 1000 / safeTime, nextDistance * 1000 / nextTime);
                                endVelocity = new MotionPoint(terminal * dx / distance, terminal * dy / distance);
                            }
                        }
                    }
                    sourceCurve = new MotionSegment { Start = lastPoint, End = source.Point, StartVelocity = lastVelocity, EndVelocity = endVelocity, DurationMs = safeTime };
                    while (!WithinLimits(sourceCurve) && safeTime < MaximumInputAgeMs)
                    {
                        safeTime = Math.Min(MaximumInputAgeMs, safeTime * 2);
                        sourceCurve.DurationMs = safeTime;
                    }
                    // The conservative upper time gives nonnegative Bezier velocity
                    // controls and bounds acceleration. Shorten only after analytic
                    // checks of the entire cubic, keeping the starting velocity fixed.
                    double low = requestedTime, high = safeTime;
                    for (int i = 0; i < 32; i++)
                    {
                        double middle = (low + high) / 2;
                        sourceCurve.DurationMs = middle;
                        if (WithinLimits(sourceCurve)) high = middle; else low = middle;
                    }
                    double duration = mode == InterpolationMode.Spline ? Math.Ceiling(high / SampleMs) * SampleMs : high;
                    sourceCurve.DurationMs = duration;
                    if (!WithinLimits(sourceCurve)) { Fail("无法在配置的速度和加速度内生成连续随动轨迹，已停止。"); return; }
                    if (duration > MaximumInputAgeMs) { Fail("目标距离与随动约束不匹配，预计超过 15 秒，已停止。"); return; }
                    sourceSteps = stepsRemaining = Math.Max(1, (int)Math.Ceiling(duration / (mode == InterpolationMode.Spline ? SampleMs : 120)));
                    sourceDuration = duration / sourceSteps;
                    FollowSpeedMmPerSecond = distance * 1000 / duration;
                    SpeedLimited = timedInput && duration > source.DurationMs * 1.001;
                }
                    sourcePlanned = true;
                }
                double fraction = (sourceSteps - stepsRemaining + 1.0) / sourceSteps;
                // Legacy untimed polyline mode retains its exact vertex behavior.
                // Timed mouse Spline uses continuousSpline above.
                MotionPoint end;
                if (sourceCurve != null) end = sourceCurve.At(fraction);
                else end = stepsRemaining <= 3 ? source.Point : new MotionPoint(lastPoint.X + sourceStep.X, lastPoint.Y + sourceStep.Y);
                prepared = new Segment { End = end, Duration = sourceDuration,
                    Velocity = sourceCurve == null ? new MotionPoint(0, 0) : sourceCurve.VelocityAt(fraction) };
            }
            int epoch = generation, x = xMotor, y = yMotor, cs = coordinateSystem;
            InterpolationMode interpolation = mode;
            CanvasSettings currentMapping = mapping; decimal velocity = speed, yVelocity = ySpeed; Segment segment = prepared;
            bool timingSegment = segment.SplineSample != null ? segment.SplineSample.Final : source != null && stepsRemaining == 1;
            int timingSequence = segment.SplineSample != null ? segment.SplineSample.Sequence : source == null ? -1 : source.Sequence;
            pending = true;
            session.Execute(delegate
            {
                if (Thread.VolatileRead(ref generation) != epoch) return;
                double sentAt = now();
                if (streaming)
                {
                    IStreamingTrajectorySession stream = (IStreamingTrajectorySession)session;
                    if (!streamStarted)
                    {
                        if (interpolation == InterpolationMode.Spline) stream.BeginSplineFollow(cs, x, y, currentMapping);
                        else stream.BeginPvtFollow(cs, x, y, currentMapping);
                        streamStarted = true;
                    }
                    if (Thread.VolatileRead(ref generation) != epoch) return;
                    if (interpolation == InterpolationMode.Spline) stream.AppendSplineFollow(segment.Duration, new MotionPoint[] { segment.End });
                    else stream.AppendPvtFollow(segment.Duration, segment.End, segment.Velocity);
                }
                else
                {
                    if (!configured) { session.SetSpeed(x, velocity); session.SetSpeed(y, yVelocity); }
                    if (Thread.VolatileRead(ref generation) == epoch) session.MovePair(x, y, currentMapping.ToCounts(segment.End));
                }
                lock (timingLock)
                    if (timingSegment && inputSequence == timingSequence) timing.HostSentAtMs = sentAt;
            }, delegate(Exception failure)
            {
                if (generation != epoch) return;
                pending = false;
                if (failure is FollowBufferBusyException)
                {
                    // No line was written: retain this exact segment for retry.
                    WaitingForBuffer = true; retryAt = now() + 50; return;
                }
                if (failure != null) { Fail(failure.Message); return; }
                lock (timingLock)
                    if (timingSegment && inputSequence == timingSequence) timing.ControllerAcceptedAtMs = now();
                configured = true; hasFallback = false; lastPoint = segment.End; lastVelocity = segment.Velocity;
                executionEnd = Math.Max(executionEnd, now()) + segment.Duration;
                if (segment.SplineSample != null)
                    AddPlannedSegment(continuousSpline.Commit(segment.SplineSample));
                else
                {
                    if (sourceCurve != null)
                    {
                        double endFraction = (sourceSteps - stepsRemaining + 1.0) / sourceSteps;
                        double startFraction = (sourceSteps - stepsRemaining) / (double)sourceSteps;
                        MotionSegment planned = new MotionSegment { Mode = MotionSegmentMode.Cubic,
                            Start = sourceCurve.At(startFraction), End = sourceCurve.At(endFraction),
                            StartVelocity = sourceCurve.VelocityAt(startFraction), EndVelocity = sourceCurve.VelocityAt(endFraction),
                            DurationMs = sourceDuration };
                        AddPlannedSegment(planned);
                    }
                    else AddPlannedSegment(new MotionSegment { Mode = MotionSegmentMode.Linear, Start = lastPoint, End = segment.End,
                        StartVelocity = segment.Velocity, EndVelocity = segment.Velocity, DurationMs = Math.Max(SampleMs, segment.Duration) });
                    stepsRemaining--;
                    if (stepsRemaining == 0) { source = null; sourcePlanned = false; }
                }
                prepared = null;
            });
        }

        private void SampleInput(double time)
        {
            double elapsed = time - sampleAt;
            if (elapsed < MouseSampleMs) return;
            sampleAt = time;
            if (samplePoints.Count == 0)
            {
                MouseSpeedMmPerSecond = SmoothedMouseSpeedMmPerSecond = 0;
                return;
            }
            MouseSpeedMmPerSecond = sampleDistance * 1000 / elapsed;
            double alpha = 1 - Math.Exp(-elapsed / 40);
            SmoothedMouseSpeedMmPerSecond = SmoothedMouseSpeedMmPerSecond <= 0 ? MouseSpeedMmPerSecond :
                SmoothedMouseSpeedMmPerSecond + alpha * (MouseSpeedMmPerSecond - SmoothedMouseSpeedMmPerSecond);
            List<PendingPoint> window = new List<PendingPoint>();
            double windowDistance = 0;
            while (samplePoints.Count > 0)
            {
                PendingPoint input = samplePoints.Dequeue();
                windowDistance += input.DistanceMm; window.Add(input);
            }
            PendingPoint endpoint = window[window.Count - 1];
            bool straight = true; double previousProjection = 0;
            foreach (PendingPoint input in window)
            {
                double projection;
                if (!OnChord(input.Point, lastSampledPoint, endpoint.Point, out projection) || projection < previousProjection - 1e-12)
                { straight = false; break; }
                previousProjection = projection;
            }
            if (straight)
            {
                endpoint.DistanceMm = windowDistance;
                endpoint.DurationMs = windowDistance * 1000 / SmoothedMouseSpeedMmPerSecond;
                points.Enqueue(endpoint);
            }
            else
                foreach (PendingPoint input in window)
                {
                    input.DurationMs = input.DistanceMm * 1000 / SmoothedMouseSpeedMmPerSecond;
                    points.Enqueue(input);
                }
            lastSampledPoint = endpoint.Point;
            sampleDistance = 0;
        }

        private MotionPoint JunctionVelocity(double dx, double dy, double nx, double ny,
            double distance, double nextDistance, double durationMs, double nextDurationMs)
        {
            double incomingX = dx / distance, incomingY = dy / distance;
            double outgoingX = nx / nextDistance, outgoingY = ny / nextDistance;
            double dot = Math.Max(-1, Math.Min(1, incomingX * outgoingX + incomingY * outgoingY));
            if (dot <= 0) return new MotionPoint(0, 0);

            double tangentX = incomingX + outgoingX, tangentY = incomingY + outgoingY;
            double tangentLength = Math.Sqrt(tangentX * tangentX + tangentY * tangentY);
            if (tangentLength < 1e-9) return new MotionPoint(0, 0);
            tangentX /= tangentLength; tangentY /= tangentLength;

            double cornerSpeed = Math.Min(distance * 1000 / durationMs, nextDistance * 1000 / nextDurationMs) *
                Math.Sqrt((1 + dot) / 2);
            cornerSpeed = Math.Min(cornerSpeed, Math.Sqrt(Math.Min(maximumXAcceleration, maximumYAcceleration) * ContourToleranceMm));
            return new MotionPoint(tangentX * cornerSpeed, tangentY * cornerSpeed);
        }

        private double SafeTime(MotionPoint start, MotionPoint end, double requested)
        {
            double dx = Math.Abs(end.X - start.X), dy = Math.Abs(end.Y - start.Y);
            // Reserve the zero-to-zero cubic speed factor, then check the
            // actual shared endpoint velocities analytically below.
            double time = Math.Max(requested, 1500 * Math.Max(dx / ((double)speed * 1000 / mapping.XCountsPerUnit), dy / ((double)ySpeed * 1000 / mapping.YCountsPerUnit)));
            time = Math.Max(time, 1000 * Math.Sqrt(6 * Math.Max(dx / maximumXAcceleration, dy / maximumYAcceleration)));
            return mode == InterpolationMode.Spline ? Math.Ceiling(time / SampleMs) * SampleMs : time;
        }

        private bool WithinLimits(MotionSegment s)
        {
            double t = s.DurationMs / 1000;
            return TrajectoryMath.PeakVelocity(s.Start.X, s.End.X, s.StartVelocity.X, s.EndVelocity.X, t) <= (double)speed * 1000 / mapping.XCountsPerUnit * (1 + 1e-10) &&
                TrajectoryMath.PeakVelocity(s.Start.Y, s.End.Y, s.StartVelocity.Y, s.EndVelocity.Y, t) <= (double)ySpeed * 1000 / mapping.YCountsPerUnit * (1 + 1e-10) &&
                TrajectoryMath.PeakAcceleration(s.Start.X, s.End.X, s.StartVelocity.X, s.EndVelocity.X, t) <= maximumXAcceleration * (1 + 1e-10) &&
                TrajectoryMath.PeakAcceleration(s.Start.Y, s.End.Y, s.StartVelocity.Y, s.EndVelocity.Y, t) <= maximumYAcceleration * (1 + 1e-10);
        }

        private PendingPoint TakeNext(MotionPoint start)
        {
            PendingPoint next = points.Dequeue();
            List<MotionPoint> folded = new List<MotionPoint>(); folded.Add(next.Point);
            while (points.Count > 0 && folded.Count < 256)
            {
                PendingPoint candidate = points.Peek();
                // Folding geometry must not erase a meaningful change of drawing speed.
                if (timedInput && Math.Abs(candidate.DistanceMm / candidate.DurationMs - next.DistanceMm / next.DurationMs) >
                    0.2 * Math.Max(candidate.DistanceMm / candidate.DurationMs, next.DistanceMm / next.DurationMs)) break;
                MotionPoint end = points.Peek().Point;
                bool straight = true;
                double previousProjection = 0;
                foreach (MotionPoint point in folded)
                {
                    double projection;
                    if (!OnChord(point, start, end, out projection) || projection < previousProjection - 1e-12) { straight = false; break; }
                    previousProjection = projection;
                }
                if (!straight) break;
                double duration = next.DurationMs + candidate.DurationMs, distance = next.DistanceMm + candidate.DistanceMm;
                next = points.Dequeue(); next.DurationMs = duration; next.DistanceMm = distance; folded.Add(next.Point);
            }
            return next;
        }

        private static bool OnChord(MotionPoint point, MotionPoint start, MotionPoint end, out double u)
        {
            double dx = end.X - start.X, dy = end.Y - start.Y, length2 = dx * dx + dy * dy;
            u = 0;
            if (length2 < 1e-12) return PathGeometry.Distance(point, start) < 0.0001;
            u = ((point.X - start.X) * dx + (point.Y - start.Y) * dy) / length2;
            if (u < 0 || u > 1) return false; // Retain reversals and overshoots.
            return PathGeometry.Distance(point, new MotionPoint(start.X + u * dx, start.Y + u * dy)) <= ContourToleranceMm;
        }

        private void Fail(string message)
        { Error = message; Cancel(); if (Failed != null) Failed(this, EventArgs.Empty); }

        public void Cancel()
        {
            CaptureDistanceStatistics();
            bool stop = Active; Active = WaitingForBuffer = false;
            points.Clear(); samplePoints.Clear(); sampleDistance = 0;
            mouseSpline.Reset(); continuousSpline = null;
            MouseSpeedMmPerSecond = SmoothedMouseSpeedMmPerSecond = 0; SpeedLimited = false;
            source = lookahead = null; prepared = null; sourceCurve = null; sourcePlanned = false; hasFallback = false; Interlocked.Increment(ref generation);
            if (!stop) return;
            int x = xMotor, y = yMotor, cs = coordinateSystem; streamStarted = false;
            InterpolationMode interpolation = mode;
            session.Execute(delegate
            {
                if (!session.IsConnected) return;
                if (session is IStreamingTrajectorySession)
                {
                    IStreamingTrajectorySession stream = (IStreamingTrajectorySession)session;
                    if (interpolation == InterpolationMode.Spline) stream.AbortSplineFollow(cs, x, y); else stream.AbortPvtFollow(cs, x, y);
                }
                else session.Stop(new int[] { x, y });
            }, delegate(Exception failure)
            {
                if (failure != null) { Error = "绘图停止失败：" + failure.Message; if (Failed != null) Failed(this, EventArgs.Empty); }
            });
        }

        private static bool Finite(MotionPoint point) { return PlanningOptions.Finite(point.X) && PlanningOptions.Finite(point.Y); }
    }
}
