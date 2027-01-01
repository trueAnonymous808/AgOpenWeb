// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;

namespace AgOpenWeb.Models.Tool
{
    /// <summary>
    /// Where the tool hangs on the tractor: the one place that turns the vehicle's and the tool's
    /// settings into the tool's mount and the point it is attached at. The tool position (sections,
    /// coverage), the map's implement, the U-turn's swept path and the settings that invalidate a
    /// remembered U-turn all read it, so they cannot disagree (they each had their own copy, and
    /// the copies differed on which flag won when a profile set two).
    /// Distances follow ISO 11783-10's device axes: x along the tractor from the centre of the
    /// rear axle, positive ahead (NonTracked/HITCH_MODEL_PLAN.md).
    /// </summary>
    public static class RigGeometry
    {
        /// <summary>
        /// The tool's mount from its type flags. The flags are set together by
        /// <see cref="ToolConfig.SetToolType"/>, but a profile sets them one by one, so more than
        /// one can be on. As the tool position always read them: a fixed flag makes the tool fixed,
        /// and it is ahead only with the front flag alone; otherwise TBT before trailing. None set
        /// is a rear-fixed tool.
        /// </summary>
        public static ToolMount Mount(ToolConfig tool)
        {
            bool trailed = tool.IsToolTrailing || tool.IsToolTBT;
            if (tool.IsToolFrontFixed && !tool.IsToolRearFixed && !trailed) return ToolMount.FrontFixed;
            if (tool.IsToolFrontFixed || tool.IsToolRearFixed) return ToolMount.RearFixed;
            if (tool.IsToolTBT) return ToolMount.TBT;
            if (tool.IsToolTrailing) return ToolMount.Trailing;
            return ToolMount.RearFixed;
        }

        /// <summary>Front or rear fixed: the tool follows the tractor's heading.</summary>
        public static bool IsRigid(ToolMount mount) => mount is ToolMount.FrontFixed or ToolMount.RearFixed;

        /// <summary>
        /// How far an articulated tractor's joint is ahead of its rear axle; 0 for any other machine. It is guided at the
        /// joint, and its antenna and its hitches are measured from there, as others' are from the axle that does not steer.
        /// </summary>
        public static double JointAheadOfRearAxle(VehicleType type, double wheelbase) =>
            type == VehicleType.FourWD ? Math.Max(0, wheelbase) / 2 : 0;

        /// <summary>
        /// How far the point a machine is guided at and measured from is ahead of its rear axle: nothing for a tractor, half the
        /// wheelbase for an articulated one (its joint), all of it for a combine (its front axle).
        /// </summary>
        public static double GuidedAheadOfRearAxle(VehicleType type, double wheelbase) =>
            type == VehicleType.Harvester ? Math.Max(0, wheelbase) : JointAheadOfRearAxle(type, wheelbase);

        /// <summary>
        /// The operator chose another vehicle type: the hitches stay where they are on the machine, counted from the
        /// point this type is measured from.
        /// </summary>
        public static void KeepHitchesInPlace(VehicleConfig vehicle, VehicleType before)
        {
            double by = GuidedAheadOfRearAxle(vehicle.Type, vehicle.Wheelbase) - GuidedAheadOfRearAxle(before, vehicle.Wheelbase);
            if (by == 0) return;
            vehicle.HitchLength = Math.Round(Math.Max(0, vehicle.HitchLength + by), 2);
            vehicle.ThreePointHitchLength = Math.Round(Math.Max(0, vehicle.ThreePointHitchLength + by), 2);
            if (vehicle.FrontHitchLength > 0) vehicle.FrontHitchLength = Math.Round(Math.Max(0, vehicle.FrontHitchLength - by), 2);
        }

        /// <summary>
        /// An articulated tractor's rear hitch nearer to the joint than its rear axle is cannot be: it was measured from
        /// the axle, as the page said before it named the joint. Counted from the joint then. True when it was so.
        /// </summary>
        public static bool RearHitchesFromJoint(VehicleConfig vehicle)
        {
            double joint = JointAheadOfRearAxle(vehicle.Type, vehicle.Wheelbase);
            bool drawbar = vehicle.HitchLength < joint, lift = vehicle.ThreePointHitchLength < joint;
            if (drawbar) vehicle.HitchLength = Math.Round(vehicle.HitchLength + joint, 2);
            if (lift) vehicle.ThreePointHitchLength = Math.Round(vehicle.ThreePointHitchLength + joint, 2);
            return drawbar || lift;
        }

        /// <summary>
        /// Where the tool is placed along the tractor from the rear axle (an articulated tractor's joint; + ahead), as ISO
        /// 11783-10 chains it: the tractor's connector, then the tool from it. A fixed tool: its
        /// working point, the vehicle's 3-point hitch (front or rear) plus the tool's distance from
        /// it, away from the tractor. A trailed or TBT tool: the drawbar pin, behind the axle.
        /// </summary>
        public static double AttachX(ToolMount mount, double drawbar, double threePoint, double frontHitch, double workingPointFromHitch) =>
            mount switch
            {
                ToolMount.FrontFixed => Math.Abs(frontHitch) + workingPointFromHitch,
                ToolMount.RearFixed => -(Math.Abs(threePoint) + workingPointFromHitch),
                _ => -Math.Abs(drawbar),
            };

        /// <inheritdoc cref="AttachX(ToolMount, double, double, double, double)"/>
        public static double AttachX(VehicleConfig vehicle, ToolConfig tool) =>
            AttachX(Mount(tool), vehicle.HitchLength, vehicle.ThreePointHitchLength, vehicle.FrontHitchLength, tool.WorkingPointFromHitch);

        /// <summary>
        /// A front tool on a vehicle whose front hitch was never set (0) worked, and was drawn, at
        /// the rear axle, in the middle of the tractor. Gives such a vehicle a front hitch where one
        /// is as a rule: a good metre before the front axle (a combine's header is before its
        /// front axle, the pivot; an articulated tractor's pivot is its joint). True when it did.
        /// </summary>
        public static bool FillFrontHitch(VehicleConfig vehicle, ToolConfig tool)
        {
            if (Mount(tool) != ToolMount.FrontFixed || vehicle.FrontHitchLength > 0) return false;
            double front = vehicle.Type switch { VehicleType.Harvester => 0, VehicleType.FourWD => JointAheadOfRearAxle(vehicle.Type, vehicle.Wheelbase), _ => vehicle.Wheelbase };
            if (tool.WorkingPointFromHitch > front) return false;   // the tool's own length says it all
            vehicle.FrontHitchLength = Math.Round(front + (vehicle.Type == VehicleType.Tractor ? 1.2 : 2), 1);
            return true;
        }

        /// <summary>
        /// A fixed tool's working point from the rear axle, the way profiles stored it before the
        /// hitch points moved to the vehicle (format 2's <c>Tool.HitchLength</c>, positive, ahead
        /// for a front tool): what an older build reads back from a newer profile.
        /// </summary>
        public static double AxleToWorkingPoint(VehicleConfig vehicle, ToolConfig tool) =>
            Mount(tool) == ToolMount.FrontFixed
                ? Math.Abs(vehicle.FrontHitchLength) + tool.WorkingPointFromHitch
                : Math.Abs(vehicle.ThreePointHitchLength) + tool.WorkingPointFromHitch;

        /// <summary>The point <paramref name="x"/> along the tractor (+ ahead) from <paramref name="pivot"/>.</summary>
        public static Vec3 AlongTractor(Vec3 pivot, double heading, double x) =>
            new(pivot.Easting + Math.Sin(heading) * x, pivot.Northing + Math.Cos(heading) * x, heading);

        /// <summary>
        /// How far a trailed tool's working centre is behind what pulls it (the hitch, or the TBT
        /// tank): the trailing hitch length plus AgOpenGPS's pivot distance
        /// (setTool_trailingToolToPivotLength, the Tool panel's Behind / Ahead): positive with the
        /// tool behind its wheels, negative with it ahead.
        /// </summary>
        public static double ToolBehindPivot(ToolConfig tool) => tool.TrailingHitchLength + tool.TrailingToolToPivotLength;

        /// <summary>
        /// A trailed or TBT tool's working centre, from the tractor's hitch and the headings of the
        /// TBT tank and of the tool.
        /// </summary>
        public static (double Easting, double Northing) TrailedToolCentre(
            double hitchEasting, double hitchNorthing, double tankHeading, double toolHeading, ToolConfig tool)
        {
            if (tool.IsToolTBT)
            {
                hitchEasting -= Math.Sin(tankHeading) * tool.TankTrailingHitchLength;
                hitchNorthing -= Math.Cos(tankHeading) * tool.TankTrailingHitchLength;
            }
            double behind = ToolBehindPivot(tool);
            return (hitchEasting - Math.Sin(toolHeading) * behind, hitchNorthing - Math.Cos(toolHeading) * behind);
        }

        /// <summary>The implement's geometry for <see cref="ImplementSweptPath"/>.</summary>
        /// <param name="fieldAlong">The heading from A to B, radians, which a reversible plough's side goes by.</param>
        public static ToolGeometry Geometry(VehicleConfig vehicle, ToolConfig tool, double width, double fieldAlong = 0) => new(
            Mount: Mount(tool),
            Width: width,
            Offset: tool.Offset,
            AttachX: AttachX(vehicle, tool),
            // A part the mount has not is 0 (as JobRig): a fixed tool's trailing settings keep their
            // values (the store takes no 0 for them, #1098) but are not the rig's.
            TrailingHitchLength: IsRigid(Mount(tool)) ? 0 : tool.TrailingHitchLength,
            TrailingToolToPivotLength: IsRigid(Mount(tool)) ? 0 : tool.TrailingToolToPivotLength,
            TankTrailingHitchLength: Mount(tool) == ToolMount.TBT ? tool.TankTrailingHitchLength : 0,
            Length: tool.Length,
            Reversible: tool.IsReversible,
            FieldAlong: tool.IsReversible ? fieldAlong : 0);

        /// <summary>
        /// A stamp of every setting that moves the tool relative to the tractor: a value worked out
        /// from the tool's position (a U-turn tried and refused at this end) is stale once it changes.
        /// </summary>
        public static int Stamp(VehicleConfig vehicle, ToolConfig tool) => HashCode.Combine(
            Mount(tool), AttachX(vehicle, tool), tool.TrailingHitchLength,
            tool.TrailingToolToPivotLength, tool.TankTrailingHitchLength, tool.Offset, tool.Length, tool.IsReversible);
    }
}
