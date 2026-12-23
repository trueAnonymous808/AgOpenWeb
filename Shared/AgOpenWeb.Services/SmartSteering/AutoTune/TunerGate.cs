// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Linq;

namespace AgOpenWeb.Services.SmartSteering.AutoTune
{
    /// <summary>
    /// When the automatic tuner may change a value: only at a pass change (just after a U-turn), never on the line.
    /// With autosteer off nothing is steered, so a change is harmless there.
    /// </summary>
    public static class TunerGate
    {
        /// <summary>How long after the end of a U-turn a change may still be made, s.</summary>
        public const double AfterTurnS = 3;

        public static bool MayApply(bool autosteerOn, bool inUTurn, double secondsSinceUTurnEnded)
        {
            if (inUTurn) return false;
            if (!autosteerOn) return true;
            return secondsSinceUTurnEnded >= 0 && secondsSinceUTurnEnded <= AfterTurnS;
        }

        /// <summary>
        /// When an undo may be made: an undo of a sensor's zero or scale (Smart WAS, roll zero, counts per degree, Ackermann)
        /// moves the line or the wheel angle's reading under the tractor as much as the change did, so it waits for the pass change as a change does; any other undo goes at once.
        /// </summary>
        public static bool UndoMayApply(bool sensor, bool autosteerOn, bool inUTurn, double secondsSinceUTurnEnded)
        {
            return !sensor || MayApply(autosteerOn, inUTurn, secondsSinceUTurnEnded);
        }

        /// <summary>
        /// The cooldown after a change still runs, but ends while the pass-change window (after a U-turn) is open: the
        /// check is then not used up, so the change is made in that window instead of waiting for the next pass.
        /// </summary>
        public static bool CooldownEndsInWindow(double cooldownLeftS, double secondsSinceUTurnEnded)
        {
            if (secondsSinceUTurnEnded < 0 || secondsSinceUTurnEnded > AfterTurnS) return false;
            return cooldownLeftS <= AfterTurnS - secondsSinceUTurnEnded;
        }
    }

    /// <summary>What a held undo puts back.</summary>
    public enum HeldValue { WasZero, RollZero, WasScale, WasLinearity, RollCompensation }

    /// <summary>
    /// A sensor zero (Smart WAS, roll zero) or scale judged worse whose undo waits for the pass change. It outlives its trial: when
    /// the trial is cleared (fully automatic off, new starting values, another implement, the A/B comparison) the old zero
    /// still goes back. Only what was changed goes back, only into the vehicle profile it was judged on, and only while it
    /// is still the one judged worse (one set by hand or restored since stays).
    /// </summary>
    public sealed class HeldZeroUndo
    {
        private SteerBaseline before;
        private SteerBaseline bad;
        private HeldValue what;
        private string profile;

        public bool Held => before != null;
        public string Name { get; private set; }
        public double BeforeCm { get; private set; }
        public double AfterCm { get; private set; }
        public bool TakeOvers { get; private set; }

        /// <param name="name">the change's name</param>
        /// <param name="value">what was changed</param>
        /// <param name="valuesBefore">the values before the change</param>
        /// <param name="valuesNow">the values now (with the zero judged worse)</param>
        /// <param name="vehicleProfile">the vehicle profile loaded now</param>
        public void Hold(string name, HeldValue value, SteerBaseline valuesBefore, SteerBaseline valuesNow, string vehicleProfile,
            double beforeCm, double afterCm, bool takeOvers)
        {
            before = valuesBefore;
            what = value;
            profile = vehicleProfile ?? "";
            bad = SteerBaseline.Load(valuesNow.Save());
            Name = name;
            BeforeCm = beforeCm;
            AfterCm = afterCm;
            TakeOvers = takeOvers;
        }

        /// <summary>
        /// The values to write for the undo: those now with the zero from before the change. Null when it no longer
        /// applies (another vehicle profile, or the zero moved since). It is no longer held either way.
        /// </summary>
        public SteerBaseline Take(string vehicleProfileNow, SteerBaseline now)
        {
            SteerBaseline undo = Undone(vehicleProfileNow, now);
            Drop();
            return undo;
        }

        /// <summary>
        /// The values now, but with the zero from before the change while the undo is held and still applies: a baseline
        /// taken now keeps the good zero, not the one judged worse. The undo stays held (it waits for the pass change).
        /// </summary>
        public SteerBaseline WithOldZero(string vehicleProfileNow, SteerBaseline now)
        {
            return Undone(vehicleProfileNow, now) ?? now;
        }

        // the values now with the zero from before the change; null when nothing is held or it no longer applies
        private SteerBaseline Undone(string vehicleProfileNow, SteerBaseline now)
        {
            SteerBaseline b = before;
            if (b == null || bad == null || now == null || (vehicleProfileNow ?? "") != profile) return null;
            SteerBaseline undo = SteerBaseline.Load(now.Save());
            if (undo == null) return null;
            switch (what)
            {
                case HeldValue.WasZero:
                    if (now.WasOffset != bad.WasOffset) return null;
                    undo.WasOffset = b.WasOffset;
                    break;
                case HeldValue.WasScale:
                    if (Math.Abs(now.Cpd - bad.Cpd) > 1e-9 || now.Ackermann != bad.Ackermann) return null;
                    undo.Cpd = b.Cpd;
                    undo.Ackermann = b.Ackermann;
                    break;
                case HeldValue.WasLinearity:
                    if (!Same(now.LinMiddle, bad.LinMiddle) || !Same(now.LinBig, bad.LinBig)) return null;
                    undo.LinMiddle = b.LinMiddle;
                    undo.LinBig = b.LinBig;
                    break;
                case HeldValue.RollCompensation:
                    if (!Same(now.RollShift, bad.RollShift) || !Same(now.RollGain, bad.RollGain)) return null;
                    undo.RollShift = b.RollShift;
                    undo.RollGain = b.RollGain;
                    break;
                default:
                    if (double.IsNaN(b.RollZero) || !(Math.Abs(now.RollZero - bad.RollZero) < 1e-9)) return null;
                    undo.RollZero = b.RollZero;
                    break;
            }
            return undo;
        }

        private static bool Same(double a, double b) => Math.Abs(a - b) < 1e-9;

        public void Drop() => before = null;
    }
}
