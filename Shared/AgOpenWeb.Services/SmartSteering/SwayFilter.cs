// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;

namespace AgOpenWeb.Services.SmartSteering
{
    /// <summary>
    /// Where the tractor really goes against the line, for the model based steering. Its speed and heading carry the
    /// distance on, the measured one draws it in. So two things of the field are told apart from driving:
    /// - rough ground: the tractor rocks on its tyres once or twice a second, and what the roll compensation leaves of the
    ///   antenna's swing is no movement of the tractor; steered after, it only shakes the wheels;
    /// - sliding: on a slope or with an implement pulling to a side it goes another way than it points. The models thought
    ///   it went where it points, and ran 30 cm beside the line at a slide of 0.15 m/s (simulated, with a dual antenna).
    ///   The steady part of what the heading does not explain is learnt as the slide, and they steer by the real course.
    /// </summary>
    public sealed class SwayFilter
    {
        // (simulated on bumpy ground, clods and slopes, four tractors, 5 to 12 km/h: a longer time moves the motor less but
        // holds the line worse; a quicker slide takes the stones for one)
        public const double TauS = 0.15;         // how fast the measured distance draws it in
        public const double SlideTauS = 8;       // how slowly the slide is learnt
        // one fix teaches no more than this, or than the ground rocks it anyway: a stone's jolt is no slide, and where every
        // fix is rocked further than this the slide would hardly be learnt
        public const double SlideStepM = 0.02;
        public const double RockTauS = 5;
        // The more the ground rocks it (m), the longer: on even ground it is drawn in quickly and steered closely, and where the
        // antenna swings by centimetres the wheels do not follow it.
        public const double RockM = 0.005, RockMost = 3;
        public const double MaxSlideMs = 0.25, MaxCreep = 0.25;
        // learnt only while going about along the line (slowly on a steep slope it must point 9 degrees and more uphill)
        public const double MaxHeadingRad = 0.35;
        public const double JumpM = 0.25;        // further from the measured one than this: another line or a hard jolt, taken as measured
        public const double ForgetS = 5;         // a longer break than this: the slide may be another one
        public const double ForgetLeaningS = 120;   // with the roll known it is carried over a U-turn, however long that takes
        public const double RollTauS = 1;
        public const double LevelDeg = 1, SlopeDeg = 3;   // learnt leaning less: not the slope pulls it but the implement; more: the slope

        private double x = double.NaN, lastT, rock;
        // The slide is kept as so much for each metre driven: tyres creep sideways by an angle, twice as quickly at twice the
        // speed (kept as m/s it was wrong after every change of speed).
        private double creep;
        // as learnt last, which way the line ran there and how the tractor leaned (degrees)
        private double learnt, learntWay = double.NaN, learntRoll = double.NaN, lastWay = double.NaN;
        private double roll = double.NaN, rollT;

        /// <summary>The slide sideways (m/s, + to the right of the line).</summary>
        public double SlideMs { get; private set; }

        private void SetSlide(double creepNow, double speedMs)
        {
            creep = Math.Max(-MaxCreep, Math.Min(MaxCreep, creepNow));
            SlideMs = Math.Max(-MaxSlideMs, Math.Min(MaxSlideMs, creep * Math.Max(0, speedMs)));
        }

        /// <summary>The course against the line: the heading with the slide in it.</summary>
        public double Course(double headingRad, double speedMs) => speedMs > 0.3 ? headingRad + Math.Atan(SlideMs / speedMs) : headingRad;

        public void Reset()
        {
            x = double.NaN;
            SlideMs = creep = learnt = rock = 0;
            learntWay = learntRoll = lastWay = double.NaN;
        }

        /// <summary>Every fix, also while something else steers: how the tractor leans (degrees; NaN: not measured).</summary>
        public void Lean(double t, double rollDeg)
        {
            double dt = t - rollT;
            rollT = t;
            if (double.IsNaN(rollDeg) || Math.Abs(rollDeg) > 45) roll = double.NaN;
            else roll = double.IsNaN(roll) || !(dt >= 0 && dt < 1) ? rollDeg : roll + (rollDeg - roll) * dt / (RollTauS + dt);
        }

        private bool LeanKnown => !double.IsNaN(roll) && !double.IsNaN(learntRoll);

        // what the slide learnt on the last straight is here, the line running another way: a slope pulls as far as the tractor
        // leans now, to the other side after a U-turn; the implement pulls to the same side as before
        private double Carried(double wayRad)
        {
            if (LeanKnown)
            {
                double slope = Math.Max(0, Math.Min(1, (Math.Abs(learntRoll) - LevelDeg) / (SlopeDeg - LevelDeg)));
                return learnt * (1 - slope + (slope > 0 ? slope * Math.Max(-1, Math.Min(1, roll / learntRoll)) : 0));
            }
            // (without the roll: what is left of a slope's pull across the line; past a right angle it is not known)
            return double.IsNaN(wayRad) || double.IsNaN(learntWay) ? learnt : learnt * Math.Max(0, Math.Cos(wayRad - learntWay));
        }

        /// <param name="offM">The measured distance from the line (m, + to the right of it).</param>
        /// <param name="headingRad">The heading against the line's (+ to the right).</param>
        /// <param name="learnSlide">On a straight stretch: in a bend the tractor runs beside the line for other reasons.</param>
        /// <param name="wayRad">Which way the line runs here (bearing): round a corner the slope pulls another way than before it.</param>
        public double Apply(double t, double offM, double headingRad, double speedMs, bool learnSlide, double wayRad = double.NaN)
        {
            double dt = t - lastT;
            lastT = t;
            if (double.IsNaN(offM) || double.IsNaN(headingRad) || double.IsNaN(speedMs)) { x = double.NaN; return offM; }
            // (what puts the place right again is no reason to forget the slide: a line beside this one lies on the same slope,
            // and on rough ground a single jolt would throw away a minute's learning)
            bool pause = !(dt >= 0 && dt < ForgetS), otherWay = Math.Abs(PathAhead.Wrap(wayRad - lastWay)) > 1;
            lastWay = wayRad;
            if (pause && !(dt >= 0 && dt < ForgetLeaningS && LeanKnown)) learnt = 0;
            if (otherWay) x = double.NaN;   // the line driven the other way: its right is the left now
            SetSlide(pause || otherWay || !learnSlide ? Carried(wayRad) : creep, speedMs);
            if (double.IsNaN(x) || dt <= 0 || dt > 0.5) return x = offM;
            x += (speedMs * Math.Sin(headingRad) + SlideMs) * dt;
            double miss = offM - x;
            if (Math.Abs(miss) > JumpM) return x = offM;
            double tau = TauS * Math.Min(RockMost, 1 + rock / RockM);
            x += miss * dt / (tau + dt);
            rock += (Math.Abs(miss) - rock) * dt / RockTauS;
            double step = Math.Max(SlideStepM, rock);
            if (learnSlide && speedMs > 0.3 && Math.Abs(headingRad) < MaxHeadingRad)
            {
                double slide = SlideMs + Math.Max(-step, Math.Min(step, miss)) * dt / (TauS * SlideTauS);
                SetSlide(Math.Max(-MaxSlideMs, Math.Min(MaxSlideMs, slide)) / speedMs, speedMs);
                learnt = creep;
                learntWay = wayRad;
                learntRoll = roll;
            }
            return x;
        }
    }
}
