// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

#nullable disable

using System;
using System.Collections.Generic;
using AgOpenWeb.Models.Base;

namespace AgOpenWeb.Services.SmartSteering
{
    /// <summary>
    /// The path ahead of the tractor as a polyline (easting, northing), from the point of the line closest to the
    /// pivot onwards in the driving direction: points, headings and curvature at a distance along it.
    /// </summary>
    public static class PathAhead
    {
        /// <summary>The point at distance s along the path (before its start and past its end: straight on).</summary>
        public static Vec2 PointAt(IList<Vec2> path, double s)
        {
            if (path.Count == 1) return path[0];
            if (s <= 0) return Extend(path[0], path[1], s);
            double gone = 0;
            for (int i = 0; i < path.Count - 1; i++)
            {
                double len = Dist(path[i], path[i + 1]);
                if (gone + len >= s && len > 1e-9)
                {
                    double f = (s - gone) / len;
                    return new Vec2(path[i].Easting + (path[i + 1].Easting - path[i].Easting) * f,
                        path[i].Northing + (path[i + 1].Northing - path[i].Northing) * f);
                }
                gone += len;
            }
            return Extend(path[path.Count - 2], path[path.Count - 1], s - gone + Dist(path[path.Count - 2], path[path.Count - 1]));
        }

        /// <summary>The path's heading (bearing, rad: 0 north, clockwise) at distance s, over a chord of 2 m.</summary>
        public static double HeadingAt(IList<Vec2> path, double s)
        {
            Vec2 a = PointAt(path, s - 1), b = PointAt(path, s + 1);
            return Math.Atan2(b.Easting - a.Easting, b.Northing - a.Northing);
        }

        /// <summary>The mean curvature between s0 and s1 (1/m, + turning right): the heading change over the length.</summary>
        public static double MeanCurvature(IList<Vec2> path, double s0, double s1)
        {
            if (path.Count < 2 || s1 - s0 < 0.5) return 0;
            return Wrap(HeadingAt(path, s1) - HeadingAt(path, s0)) / (s1 - s0);
        }

        /// <summary>
        /// For pure pursuit on curves: it steers with the path's curvature between the tractor and its goal point, so it
        /// turns in before a curve as early as the look-ahead and cuts it. The correction (degrees) swaps that for the
        /// curvature where the wheels will have come round: after the dead time and the time they lag behind (lagS), or
        /// need to turn half way to the curve's angle, if that is longer (a slow motor). On a straight or an even arc it is 0.
        /// </summary>
        public static double CurvePreviewDeg(IList<Vec2> path, CurveMemory curve, double goalDistanceM, double speedMs, double deadTimeS, double lagS,
            double wheelbaseM, double turnRateDegS = 25, double limitDeg = 5)
        {
            if (path == null || path.Count < 2 || goalDistanceM < 1 || wheelbaseM < 0.5) return 0;
            // what it sees: the goal point's distance to the side comes from each curvature on the way times the rest of the
            // way to it, so the near ones count most (an even mean took too much of the far end off: worse than no preview)
            const double step = 0.5;
            double sees = 0, weights = 0, tightest = 0;
            for (double s = step / 2; s < goalDistanceM; s += step)
            {
                double c = curve.At(path, s);
                tightest = Math.Max(tightest, Math.Abs(c));
                sees += c * (goalDistanceM - s);
                weights += goalDistanceM - s;
            }
            double swingS = Math.Atan(wheelbaseM * tightest) * 180 / Math.PI / 2 / Math.Max(1, turnRateDegS);
            // (the way driven until the wheels have come all the way round: most of the way to the goal point, and the swap
            // only makes it later - 68 cm off instead of 18 on an 8 m bend with a slow motor)
            double wayM = speedMs * (deadTimeS + Math.Max(lagS, 2 * swingS));
            double share = Math.Max(0, Math.Min(1, (NoPreviewPart - wayM / goalDistanceM) / (NoPreviewPart - FullPreviewPart)));
            if (share <= 0) return 0;
            double ahead = curve.At(path, speedMs * (deadTimeS + Math.Max(lagS, swingS)));
            double deg = (Math.Atan(wheelbaseM * ahead) - Math.Atan(wheelbaseM * sees / weights)) * 180 / Math.PI;
            return Math.Max(-limitDeg, Math.Min(limitDeg, deg * share));
        }

        /// <summary>The preview counts fully while the wheels come round within the first part of the look-ahead, not at all from the second.</summary>
        public const double FullPreviewPart = 0.5, NoPreviewPart = 0.75;

        /// <summary>
        /// The path's heading beside the tractor (rad). A curve is a row of points a metre apart: its first stretch has one
        /// heading from point to point, and measured against that the tractor's own heading jumped at every point (a degree
        /// on a 60 m bend). So the turn at the next point is spread over the stretch, as on the real curve.
        /// </summary>
        public static double StartHeading(IList<Vec2> path)
        {
            double first = Math.Atan2(path[1].Easting - path[0].Easting, path[1].Northing - path[0].Northing);
            if (path.Count < 3) return first;
            double next = Dist(path[1], path[2]);
            if (next < 0.2) return first;
            double turn = Wrap(Math.Atan2(path[2].Easting - path[1].Easting, path[2].Northing - path[1].Northing) - first);
            if (Math.Abs(turn) > 0.5) return first;   // a corner, no bend
            return first + turn * Math.Max(-0.5, Math.Min(0.5, 0.5 - Dist(path[0], path[1]) / next));
        }

        /// <summary>
        /// The point beside the tractor and the next one of the curve all but in one place, or that one just passed already:
        /// the first stretch's heading would be anything, even backwards. The next point goes then.
        /// </summary>
        public static void DropPointAtStart(List<Vec2> path)
        {
            while (path.Count > 2)
            {
                double gone = Dist(path[0], path[1]);
                double ahead = (path[1].Easting - path[0].Easting) * (path[2].Easting - path[1].Easting)
                    + (path[1].Northing - path[0].Northing) * (path[2].Northing - path[1].Northing);
                if (gone > 0.05 && (ahead > 0 || gone > 0.5)) return;
                path.RemoveAt(1);
            }
        }

        /// <summary>
        /// A path that was driven, without the centimetres every fix is off: its bends measured over a few metres jumped by
        /// 5 to 10 degrees of the wheels. Only noise goes: what the smoothing took off a bend is put back (smoothed twice),
        /// so it is not cut. The two ends stay.
        /// </summary>
        public static List<Vec3> Smoothed(IReadOnlyList<Vec3> path)
        {
            int n = path.Count;
            var smooth = new List<Vec3>(path);
            if (n < 5) return smooth;
            var along = new double[n];
            for (int i = 1; i < n; i++)
                along[i] = along[i - 1] + Math.Sqrt((path[i].Easting - path[i - 1].Easting) * (path[i].Easting - path[i - 1].Easting)
                    + (path[i].Northing - path[i - 1].Northing) * (path[i].Northing - path[i - 1].Northing));
            double[] e = new double[n], north = new double[n];
            for (int i = 0; i < n; i++) (e[i], north[i]) = (path[i].Easting, path[i].Northing);
            double[] e1 = Smooth(e, along), n1 = Smooth(north, along);
            for (int i = 0; i < n; i++) (e[i], north[i]) = (e[i] - e1[i], north[i] - n1[i]);
            double[] e2 = Smooth(e, along), n2 = Smooth(north, along);
            for (int i = 1; i < n - 1; i++) smooth[i] = new Vec3(e1[i] + e2[i], n1[i] + n2[i], path[i].Heading);
            return smooth;
        }

        /// <summary>
        /// The same path with points no farther apart than stepM, on the bend through the points instead of the chords between
        /// them. A route has a point every two metres: in an 8 m corner the heading jumped by 14 degrees at each, the wheels were
        /// sent to and fro between 0 and 25 degrees, and the tractor ran 1.3 m wide with half its steering unused.
        /// </summary>
        public static void Densify(List<Vec3> path, double stepM = 0.5)
        {
            int n = path.Count;
            if (n < 3) return;
            var points = path.ToArray();
            path.Clear();
            (double E, double N) Tangent(int i)
            {
                // over the two stretches beside it, the nearer point counting more (uneven points); at an end its own stretch
                if (i == 0 || i == n - 1)
                {
                    var (p, q) = i == 0 ? (points[0], points[1]) : (points[n - 2], points[n - 1]);
                    double l = Math.Max(1e-6, Length(p, q));
                    return ((q.Easting - p.Easting) / l, (q.Northing - p.Northing) / l);
                }
                double a = Math.Max(1e-6, Length(points[i - 1], points[i])), b = Math.Max(1e-6, Length(points[i], points[i + 1]));
                return ((b * (points[i].Easting - points[i - 1].Easting) / a + a * (points[i + 1].Easting - points[i].Easting) / b) / (a + b),
                    (b * (points[i].Northing - points[i - 1].Northing) / a + a * (points[i + 1].Northing - points[i].Northing) / b) / (a + b));
            }
            for (int i = 0; i + 1 < n; i++)
            {
                path.Add(points[i]);
                double len = Length(points[i], points[i + 1]);
                int parts = (int)Math.Ceiling(len / stepM);
                if (parts < 2 || len > 10) continue;
                var (t0, t1) = (Tangent(i), Tangent(i + 1));
                if (t0.E * t1.E + t0.N * t1.N < 0.5) continue;   // a corner, no bend
                for (int k = 1; k < parts; k++)
                {
                    double f = (double)k / parts, f2 = f * f, f3 = f2 * f;
                    double h0 = 2 * f3 - 3 * f2 + 1, h1 = 1 - h0, g0 = (f3 - 2 * f2 + f) * len, g1 = (f3 - f2) * len;
                    path.Add(new Vec3(h0 * points[i].Easting + h1 * points[i + 1].Easting + g0 * t0.E + g1 * t1.E,
                        h0 * points[i].Northing + h1 * points[i + 1].Northing + g0 * t0.N + g1 * t1.N, points[i].Heading));
                }
            }
            path.Add(points[n - 1]);
        }

        private static double Length(Vec3 a, Vec3 b) => Math.Sqrt((b.Easting - a.Easting) * (b.Easting - a.Easting) + (b.Northing - a.Northing) * (b.Northing - a.Northing));

        private const double SmoothM = 1.5;

        // a bell over the distance along the path, narrower towards the ends
        private static double[] Smooth(double[] of, double[] along)
        {
            int n = of.Length;
            var result = new double[n];
            for (int i = 0; i < n; i++)
            {
                double wide = Math.Min(SmoothM, Math.Min(along[i] - along[0], along[n - 1] - along[i]) / 2.5);
                double sum = 0, weights = 0;
                for (int way = -1; way <= 1; way += 2)
                    for (int j = way < 0 ? i : i + 1; j >= 0 && j < n && wide > 0.05 && Math.Abs(along[j] - along[i]) <= 2.5 * wide; j += way)
                    {
                        double x = (along[j] - along[i]) / wide;
                        double w = Math.Exp(-x * x / 2) * (along[Math.Min(j + 1, n - 1)] - along[Math.Max(j - 1, 0)]);
                        sum += w * of[j];
                        weights += w;
                    }
                result[i] = weights > 0 ? sum / weights : of[i];
            }
            return result;
        }

        public static double Wrap(double a)
        {
            while (a > Math.PI) a -= 2 * Math.PI;
            while (a < -Math.PI) a += 2 * Math.PI;
            return a;
        }

        private static double Dist(Vec2 a, Vec2 b) => Math.Sqrt((b.Easting - a.Easting) * (b.Easting - a.Easting) + (b.Northing - a.Northing) * (b.Northing - a.Northing));

        private static Vec2 Extend(Vec2 a, Vec2 b, double s)
        {
            double len = Dist(a, b);
            if (len < 1e-9) return a;
            return new Vec2(a.Easting + (b.Easting - a.Easting) / len * s, a.Northing + (b.Northing - a.Northing) / len * s);
        }
    }

    /// <summary>
    /// Model predictive steering: the tractor is simulated a few seconds ahead - its geometry, the steering's dead time,
    /// how fast the wheels turn, the angles already sent and not yet answered, and a learnt offset (slope, sensor zero).
    /// Two angles are searched (the first half second, then the rest) for the one that keeps it closest to the path with
    /// the least steering; the first is sent, and it is worked out again on the next fix.
    /// </summary>
    public sealed class MpcSteering
    {
        public double HorizonS = 3.0;
        public double StepS = 0.05;
        public double FirstMoveS = 0.5;
        public double WeightHeading = PlainWeightHeading;     // m² per rad² of heading off the path
        public double WeightMove = 3e-5;       // per deg² of change in the angle asked for (1° ≈ 0.5 cm off the line)

        /// <summary>The longest look ahead when coming onto the line (s).</summary>
        public const double MaxEntryHorizonS = 12;

        /// <summary>
        /// How far ahead to plan (s) from here. Coming onto the line, the wheels go far round and must be back in time: a
        /// steering of 8 degrees a second needs nearly four seconds from 30 degrees, and with three seconds planned it was
        /// seen too late - the tractor shot over the line, or went round in a circle. So the plan covers the dead time and
        /// that way back while off the line or turned away from it; on the line the driver's own setting (two angles
        /// cannot follow a curve much further). The way back alone was not enough: steered at 5-8 degrees a second and
        /// turned 40 degrees away, it went from lock to lock over the line and never came to rest.
        /// </summary>
        public static double EntryHorizonS(double settingS, double deadTimeS, double rateDegS, double offLineM, double headingOffRad)
        {
            double need = 3 + Math.Max(0, deadTimeS) + WayBackTimes * 30 / Math.Max(5, rateDegS);
            double share = EntryShare(offLineM, headingOffRad);
            return Math.Max(settingS, settingS + (Math.Min(MaxEntryHorizonS, need) - settingS) * share);
        }

        private const double WayBackTimes = 1.6;   // the wheels' way back from full lock, and room to straighten up after it

        // how much it is coming onto the line rather than holding it (0: on the line, 1: a metre off, or 12 degrees turned away)
        public static double EntryShare(double offLineM, double headingOffRad)
        {
            double share = Math.Max((Math.Abs(offLineM) - 0.3) / 0.7, (Math.Abs(headingOffRad) * 180 / Math.PI - 4) / 8);
            return Math.Max(0, Math.Min(1, share));
        }

        /// <summary>The weight of the heading off the path while holding the line, and while coming onto it (m² per rad²).</summary>
        public const double PlainWeightHeading = 0.5, EntryWeight = 2;

        /// <summary>
        /// The weight of the heading here. With the plain one a tractor below 8 km/h came onto the line too steeply and ran
        /// 10-30 cm over; heavier it straightens up sooner, for about half a second more until it is there. On the line
        /// the plain weight.
        /// </summary>
        public static double EntryWeightHeading(double offLineM, double headingOffRad) =>
            PlainWeightHeading + (EntryWeight - PlainWeightHeading) * EntryShare(offLineM, headingOffRad);

        /// <summary>
        /// What to plan with from the measured answer near the angle asked (deg/s per degree to go; 0: full speed to the
        /// end, as before). Planned a third firmer than measured: planned weaker than it is, it asks for too much and
        /// swings. A steering that answers firmly needs none of this.
        /// </summary>
        public static double PlanAnswer(double measuredPerS) =>
            double.IsNaN(measuredPerS) || measuredPerS <= 0 || measuredPerS > 2.6 ? 0 : Math.Max(1.5, measuredPerS * 1.3);

        public const double UnknownAnswerPerS = 1.6;

        /// <summary>
        /// PlanAnswer here: as measured while coming onto the line, firmer the closer to it, full speed on it. The measured
        /// dead time has about half of the way the wheels lag behind in it already; reckoned with twice, a softly answering
        /// steering was asked for ever more on an even bend, back and forth (40 degrees a second at 12 km/h).
        /// NaN: not measured yet, right after the first start. Reckoned as a soft one then: as a firm one it brought a
        /// combine onto the line too steeply, 1.9 m over it instead of 0.9.
        /// </summary>
        public static double EntryAnswer(double measuredPerS, double offLineM, double headingOffRad)
        {
            double plan = PlanAnswer(double.IsNaN(measuredPerS) ? UnknownAnswerPerS : measuredPerS), share = EntryShare(offLineM, headingOffRad);
            return share < 0.01 ? 0 : plan / share;
        }

        /// <summary>
        /// Coming onto the line, never steeper towards it than the tractor can be turned back from beside it: how much that
        /// counts (0: not at all, holding the line or in a U-turn, whose path leads there itself; 1: fully). The two angles planned with cannot show the whole way back, and from a pass width
        /// away it drove at the line square on and up to 1.5 m over it, most of all slowly and with slow wheels.
        /// </summary>
        public double KeepWayBack;
        private const double WayBackWeight = 100, WayBackRoom = 1.35, WayBackCheckS = 0.5;   // cost per m² too little room; the room it needs times this; when it is looked at

        // How much room beside the line (m) the way back needs: the wheels over to the other side, then the arc. psi: turned
        // towards the line (rad, > 0); wheelDeg: the wheels now, + the way back; maxDeg, rateDegS: what they can do that way.
        // bend: how the line bends there (1/m, + the way back). Outside a circle it bends away: turned back sooner, and the wheels
        // on the circle's own angle turn the tractor no further towards it. Reckoned as a straight line, a tractor with a slow
        // steering went round a circle of 14 m for as long as it lasted 80 cm outside, the wheels sent to and fro by 12 degrees.
        private static double WayBackRoomM(double psi, double wheelDeg, double maxDeg, double rateDegS, double speedMs, double wheelbaseM, double bend)
        {
            maxDeg = Math.Max(3, maxDeg);
            double overS = Math.Max(0, maxDeg - wheelDeg) / rateDegS, radius = wheelbaseM / Math.Tan(maxDeg * Math.PI / 180);
            if (bend != 0)
            {
                radius = 1 / Math.Max(0.2 / radius, 1 / radius - bend);
                wheelDeg -= Math.Atan(wheelbaseM * bend) * 180 / Math.PI;
            }
            // still turned towards the line, the wheels turn it on until they are straight (or as the line bends)
            if (wheelDeg < 0) psi = Math.Min(Math.PI / 2, psi + speedMs / wheelbaseM * wheelDeg * wheelDeg / 2 / rateDegS * Math.PI / 180);
            return WayBackRoom * (radius * (1 - Math.Cos(psi)) + speedMs * Math.Sin(psi) * overS / 2);
        }

        // how the path bends beside this segment (1/m, + to the right), over some metres: its points have the receiver's noise in them
        private double BendAt(int seg)
        {
            const double Over = 4;
            int from = seg, to = seg;
            double gone = 0;
            while (gone < Over && (from > 0 || to < segCount - 1))
            {
                if (to < segCount - 1) { gone += (segLen[to] + segLen[to + 1]) / 2; to++; }
                if (from > 0 && gone < Over) { gone += (segLen[from] + segLen[from - 1]) / 2; from--; }
            }
            return gone < 0.5 * Over ? 0 : PathAhead.Wrap(segHead[to] - segHead[from]) / gone;
        }

        /// <summary>A coarser search (about a third of the work), for a slow computer.</summary>
        public bool Quick;

        // the last answer: the next search starts around it (the whole range every tenth time, or when it runs to the edge)
        private double warm1 = double.NaN, warm2;
        private int sinceFull;

        /// <summary>The next search covers the whole range (MPC was not steering a while: the last answer is stale).</summary>
        public void ForgetWarmStart() => warm1 = double.NaN;

        public struct State
        {
            public double East, North, HeadingRad, SpeedMs, WheelbaseM;
            public double WheelDeg;            // where the wheels are now (the model's angle, the offset not in it)
            public double MaxDeg, RateDegS;
            public double MaxRightDeg, MaxLeftDeg;   // the most it can really turn each way, when known apart (0: MaxDeg)
            /// <summary>How much of the turning at full lock to count on for the way back, by side (0 or 1: all of it).</summary>
            public double SureRight, SureLeft;
            public double MeanRateShare;       // how fast the wheels turn over a whole swing, as a share of the turning speed (0: all of it)
            public double RateRightDegS, RateLeftDegS;   // the turning speed each way, when measured apart (0: RateDegS)
            public double AnswerPerS;          // near the angle asked the wheels slow down: deg/s per degree still to go (0: not known, full speed to the end)
            public double BiasDeg;             // learnt: the angle the tractor drives straight with
            public double SlipMs;              // the tractor's slide sideways (+ right; a slope), from the state estimator
            public double LastDeg;             // the angle asked for on the fix before
            public double[] Pending;           // the angles already sent and still on their way (one per step)
        }

        /// <summary>
        /// In a U-turn: the angle the path itself asks for at every step of the plan (degrees); the two angles searched come on top
        /// of it. Without it two angles had to be an arc, a straight and an arc: the wheels were let go 5 m before the arc's end.
        /// Null: the two angles alone.
        /// </summary>
        public double[] Follow;
        private double followed;   // what the last answer had on top of it
        private bool followedBefore;

        // the path as segments, worked out once per solve
        private double[] segE, segN, segDe, segDn, segLen, segHead;
        // in a U-turn the path's heading goes over evenly from stretch to stretch: with one heading for each the angle asked for
        // went to and fro by 3 degrees, as the tractor was at the front or at the back of one
        private double[] bendHead, bendRate;
        private int segCount;

        /// <summary>The angle to ask for now (degrees, + right).</summary>
        public double Solve(State st, IList<Vec2> path)
        {
            Prepare(path);
            if (segCount == 0 || st.SpeedMs <= 0.1 || st.WheelbaseM < 0.5) return st.LastDeg;
            double maxRight = Math.Max(5, st.MaxRightDeg > 0 ? st.MaxRightDeg : st.MaxDeg);
            double maxLeft = Math.Max(5, st.MaxLeftDeg > 0 ? st.MaxLeftDeg : st.MaxDeg);

            // the angles worth trying: what the sideways grip allows at this speed (around the learnt offset). At work
            // speed that is the whole range; fast, only tenths of a degree - so the search's steps shrink with it, else
            // a 2 degree step would be far too coarse and it would swing from side to side
            double reach = LateralLimitDeg(st.SpeedMs, st.WheelbaseM);
            double centre = -st.BiasDeg;
            lo = Math.Max(-maxLeft, centre - reach);
            hi = Math.Min(maxRight, centre + reach);
            if (hi - lo < 0.02) { lo = Math.Max(-maxLeft, centre - 0.01); hi = Math.Min(maxRight, centre + 0.01); }
            double f = Math.Min(1, (hi - lo) / 70);   // 1 at the whole range of +-35 degrees
            double follow = 0;
            (askLo, askHi) = (lo, hi);
            // (the last answer was an angle on top of the path's own, or was not: no start for this one)
            bool begins = Follow != null && !followedBefore;
            if (Follow != null != followedBefore) warm1 = double.NaN;
            followedBefore = Follow != null;
            if (Follow != null)
            {
                follow = Follow[Math.Min(Follow.Length - 1, st.Pending?.Length ?? 0)];
                double most = 0, least = 0;
                foreach (double a in Follow) { most = Math.Max(most, a); least = Math.Min(least, a); }
                lo -= most;
                hi -= least;
                if (double.IsNaN(warm1)) followed = st.LastDeg - follow;
                // The path's own angle taken up: from the last angle on. Looked for over the whole range, the first answer was 15
                // degrees somewhere else for one fix, as good a beginning as any to a plan of 5 s
                if (begins) (warm1, warm2, sinceFull) = (followed, 0, 0);
            }

            double best1 = Math.Max(lo, Math.Min(hi, 0)), best2 = best1, bestCost = double.MaxValue;

            // coarse first - around the last answer, or over the whole range - then finer around the best
            double coarse = (Quick ? 5 : 3) * f;
            bool warm = !double.IsNaN(warm1) && sinceFull < 10;
            if (warm)
            {
                double window = 8 * f;
                double step = (Quick ? 4 : 2) * f;
                double w1 = Math.Max(lo, Math.Min(hi, warm1)), w2 = Math.Max(lo, Math.Min(hi, warm2));
                Search(st, w1 - window, w1 + window, step, w2 - window, w2 + window, step, ref best1, ref best2, ref bestCost);
                sinceFull++;
                // at the window's edge the best may lie outside it: the whole range after all
                if (Math.Abs(best1 - w1) >= window - 1e-9 || Math.Abs(best2 - w2) >= window - 1e-9) warm = false;
            }
            if (!warm)
            {
                Search(st, lo, hi, coarse, lo, hi, coarse, ref best1, ref best2, ref bestCost);
                sinceFull = 0;
            }
            // then finer around the best: a pattern search (8 directions, the step halved when none is better) instead
            // of full grids - the same resolution with about a sixth of the cost evaluations
            Refine(st, Quick ? QuickSteps : FineSteps, f, ref best1, ref best2, ref bestCost);
            warm1 = best1;
            warm2 = best2;
            followed = best1;
            return Math.Max(askLo, Math.Min(askHi, best1 + follow));
        }

        /// <summary>The sideways acceleration the angles are kept within (m/s²): a tractor's tyres on the field and the road.</summary>
        public const double LateralAccelMax = 4;

        /// <summary>The largest steer angle (degrees) that stays within the sideways grip at this speed.</summary>
        public static double LateralLimitDeg(double speedMs, double wheelbaseM)
        {
            double v2 = Math.Max(0.25, speedMs * speedMs);
            return Math.Atan(LateralAccelMax * wheelbaseM / v2) * 180 / Math.PI;
        }

        // the range this solve searches (within the steering's limits and the sideways grip)
        private double lo, hi, askLo, askHi;

        private void Search(State st, double from1, double to1, double step1, double from2, double to2, double step2,
            ref double best1, ref double best2, ref double bestCost)
        {
            step1 = Math.Max(1e-3, step1);
            step2 = Math.Max(1e-3, step2);
            for (double u1 = Math.Max(lo, from1); u1 <= Math.Min(hi, to1) + 1e-9; u1 += step1)
                for (double u2 = Math.Max(lo, from2); u2 <= Math.Min(hi, to2) + 1e-9; u2 += step2)
                {
                    double c = Cost(st, u1, u2, bestCost);
                    if (c < bestCost) { bestCost = c; best1 = u1; best2 = u2; }
                }
        }

        // the pattern search's steps (times the range factor f): down to 0.1 degree, or 0.25 in the quick search
        private static readonly double[] FineSteps = { 1, 0.5, 0.25, 0.1 };
        private static readonly double[] QuickSteps = { 2, 1, 0.5, 0.25 };
        private static readonly int[] Dir1 = { 1, -1, 0, 0, 1, 1, -1, -1 };
        private static readonly int[] Dir2 = { 0, 0, 1, -1, 1, -1, 1, -1 };

        // from the best so far: a step in each of 8 directions (u1, u2 and both together: they are linked), to the best
        // of them while one is better, then the step smaller
        private void Refine(State st, double[] steps, double f, ref double best1, ref double best2, ref double bestCost)
        {
            foreach (double s in steps)
            {
                double step = Math.Max(1e-3, s * f);
                for (int round = 0; round < 40; round++)
                {
                    double from1 = best1, from2 = best2;
                    for (int k = 0; k < Dir1.Length; k++)
                    {
                        double u1 = Math.Max(lo, Math.Min(hi, from1 + Dir1[k] * step));
                        double u2 = Math.Max(lo, Math.Min(hi, from2 + Dir2[k] * step));
                        if (u1 == from1 && u2 == from2) continue;   // at the range's edge
                        double c = Cost(st, u1, u2, bestCost);
                        if (c < bestCost) { bestCost = c; best1 = u1; best2 = u2; }
                    }
                    if (best1 == from1 && best2 == from2) break;   // none better: a smaller step
                }
            }
        }

        /// <summary>The cost of asking u1 now and u2 after the first move (stops early once over the best so far).</summary>
        public double Cost(State st, double u1, double u2, double stopAbove = double.MaxValue)
        {
            double dt = StepS;
            int steps = (int)Math.Round(HorizonS / dt);
            int pending = st.Pending?.Length ?? 0;
            int lookBackAt = KeepWayBack > 0 ? pending + (int)Math.Round(WayBackCheckS / dt) : -1;
            double maxRight = Math.Max(5, st.MaxRightDeg > 0 ? st.MaxRightDeg : st.MaxDeg);
            double maxLeft = Math.Max(5, st.MaxLeftDeg > 0 ? st.MaxLeftDeg : st.MaxDeg);
            double mean = st.MeanRateShare > 0 ? st.MeanRateShare : 1;
            double sureRight = st.SureRight > 0 ? st.SureRight : 1, sureLeft = st.SureLeft > 0 ? st.SureLeft : 1;
            double x = st.East, y = st.North, h = st.HeadingRad, d = st.WheelDeg;
            double v = st.SpeedMs, rate = Math.Max(1, st.RateDegS) * dt;
            double rateRight = st.RateRightDegS > 0 ? Math.Max(1, st.RateRightDegS) * dt : rate;
            double rateLeft = st.RateLeftDegS > 0 ? Math.Max(1, st.RateLeftDegS) * dt : rate;
            double close = st.AnswerPerS > 0 ? 1 - Math.Exp(-st.AnswerPerS * dt) : 1;   // the share of the way still to go covered in a step
            double last = Follow != null ? followed : st.LastDeg;
            double cost = WeightMove * ((u1 - last) * (u1 - last) + (u2 - u1) * (u2 - u1));
            int seg = Nearest(x, y);
            // the heading's sine and cosine turned on step by step (the same as working them out each step, a fraction of
            // the cost); the turn a step only worked out again when the wheels' angle changed - mostly they hold it
            double sinH = Math.Sin(h), cosH = Math.Cos(h);
            double turnD = double.NaN, turn = 0, sinT = 0, cosT = 1;
            double turnK = v / st.WheelbaseM * dt;
            for (int k = 0; k < steps; k++)
            {
                double target = k < pending ? st.Pending[k] : ((k - pending) * dt < FirstMoveS ? u1 : u2);
                if (Follow != null && k >= pending) target = Math.Max(askLo, Math.Min(askHi, target + Follow[Math.Min(k, Follow.Length - 1)]));
                double move = (target - d) * close;
                d += move > rateRight ? rateRight : move < -rateLeft ? -rateLeft : move;
                if (d != turnD)
                {
                    turnD = d;
                    turn = turnK * Math.Tan((d + st.BiasDeg) * Math.PI / 180);
                    sinT = Math.Sin(turn);
                    cosT = Math.Cos(turn);
                }
                h += turn;
                double s = sinH * cosT + cosH * sinT;
                cosH = cosH * cosT - sinH * sinT;
                sinH = s;
                x += (v * sinH + st.SlipMs * cosH) * dt;
                y += (v * cosH - st.SlipMs * sinH) * dt;

                // off the path: the segment beside the point (onwards only), its side distance and heading
                while (seg < segCount - 1 && Along(seg, x, y) > segLen[seg]) seg++;
                double side = ((x - segE[seg]) * segDn[seg] - (y - segN[seg]) * segDe[seg]) / segLen[seg];
                double psi = PathAhead.Wrap(h - (Follow == null ? segHead[seg] : bendHead[seg] + bendRate[seg] * Along(seg, x, y)));
                cost += (side * side + WeightHeading * psi * psi) * dt;
                if (k == lookBackAt && side * psi < 0)
                {
                    double bend = BendAt(seg);
                    double room = side > 0
                        ? WayBackRoomM(Math.Abs(psi), d + st.BiasDeg, (maxRight + st.BiasDeg) * sureRight, rateRight / dt * mean, v, st.WheelbaseM, bend)
                        : WayBackRoomM(Math.Abs(psi), -d - st.BiasDeg, (maxLeft - st.BiasDeg) * sureLeft, rateLeft / dt * mean, v, st.WheelbaseM, -bend);
                    double missing = room - Math.Abs(side);
                    if (missing > 0) cost += KeepWayBack * WayBackWeight * missing * missing;
                }
                if (cost > stopAbove) return cost;
            }
            return cost;
        }

        private double Along(int i, double x, double y) => ((x - segE[i]) * segDe[i] + (y - segN[i]) * segDn[i]) / segLen[i];

        // the segment the start is beside (the path starts at the closest point, so it is one of the first)
        private int Nearest(double x, double y)
        {
            int best = 0;
            double bestD = double.MaxValue;
            for (int i = 0; i < Math.Min(segCount, 20); i++)
            {
                double t = Math.Max(0, Math.Min(segLen[i], Along(i, x, y)));
                double ex = segE[i] + segDe[i] / segLen[i] * t - x, ey = segN[i] + segDn[i] / segLen[i] * t - y;
                double dd = ex * ex + ey * ey;
                if (dd < bestD) { bestD = dd; best = i; }
            }
            return best;
        }

        private void Prepare(IList<Vec2> path)
        {
            int n = path?.Count ?? 0;
            if (segE == null || segE.Length < n)
            {
                int cap = Math.Max(16, n);
                segE = new double[cap]; segN = new double[cap]; segDe = new double[cap]; segDn = new double[cap];
                segLen = new double[cap]; segHead = new double[cap]; bendHead = new double[cap]; bendRate = new double[cap];
            }
            segCount = 0;
            for (int i = 0; i + 1 < n; i++)
            {
                double de = path[i + 1].Easting - path[i].Easting, dn = path[i + 1].Northing - path[i].Northing;
                double len = Math.Sqrt(de * de + dn * dn);
                if (len < 0.05) continue;   // points on top of each other
                segE[segCount] = path[i].Easting;
                segN[segCount] = path[i].Northing;
                segDe[segCount] = de;
                segDn[segCount] = dn;
                segLen[segCount] = len;
                segHead[segCount] = Math.Atan2(de, dn);
                segCount++;
            }
            if (Follow != null) PrepareBends();
        }

        private void PrepareBends()
        {
            // at a stretch's end the heading is half way to the next one's. The first stretch is only a piece of one, from beside
            // the tractor on: nothing is taken from it, it bends as the next one does
            for (int i = 0; i < segCount; i++)
            {
                double to = i + 1 < segCount ? PathAhead.Wrap(segHead[i + 1] - segHead[i]) / 2 : 0;
                double from = i > 1 ? PathAhead.Wrap(segHead[i] - segHead[i - 1]) / 2 : i == 1 ? to : 0;
                bendHead[i] = segHead[i] - from;
                bendRate[i] = (from + to) / segLen[i];
            }
            if (segCount < 3) return;
            bendRate[0] = bendRate[1];
            bendHead[0] = bendHead[1] - bendRate[0] * segLen[0];
        }
    }

    /// <summary>
    /// Play compensation: the wheels stay behind the asked angle by half the play in whichever direction it moves.
    /// The angle sent is put ahead by that half in the direction it moves (with a little hysteresis, so standing
    /// still it does not jump from side to side).
    /// </summary>
    public sealed class PlayCompensation
    {
        public const double MinPlayDeg = 0.3, MaxPlayDeg = 3, TurnDeg = 0.2;
        private int dir;
        private double edge = double.NaN;

        public int Direction => dir;

        public void Reset()
        {
            dir = 0;
            edge = double.NaN;
        }

        public double Apply(double deg, double playDeg)
        {
            if (double.IsNaN(playDeg) || playDeg < MinPlayDeg || double.IsNaN(deg))
            {
                Reset();
                return deg;
            }
            if (double.IsNaN(edge)) edge = deg;
            // edge: the furthest the angle went in the direction it moves (where it started, before it moved)
            if (dir == 0)
            {
                if (deg > edge + TurnDeg) { dir = 1; edge = deg; }
                else if (deg < edge - TurnDeg) { dir = -1; edge = deg; }
            }
            else if (dir > 0)
            {
                if (deg > edge) edge = deg;
                else if (deg < edge - TurnDeg) { dir = -1; edge = deg; }
            }
            else
            {
                if (deg < edge) edge = deg;
                else if (deg > edge + TurnDeg) { dir = 1; edge = deg; }
            }
            return deg + dir * Math.Min(MaxPlayDeg, playDeg) / 2;
        }
    }
}
