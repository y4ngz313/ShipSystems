using System;
using System.Collections.Generic;

namespace Y4NGZCompany.ShipSystems.Layout
{
    /// <summary>A trigger's local pose under its parent: localPosition, localScale and active state.</summary>
    internal readonly struct TwoStoryTriggerPose
    {
        public readonly string Path;
        public readonly float PX, PY, PZ;
        public readonly float SX, SY, SZ;
        public readonly bool Active;

        public TwoStoryTriggerPose(string path, float px, float py, float pz, float sx, float sy, float sz, bool active)
        {
            Path = path;
            PX = px;
            PY = py;
            PZ = pz;
            SX = sx;
            SY = sy;
            SZ = sz;
            Active = active;
        }
    }

    /// <summary>A ladder root's local position under HangarShip; the yaw is written only when <see cref="SetsYaw"/>.</summary>
    internal readonly struct TwoStoryLadderPose
    {
        public readonly string Path;
        public readonly float PX, PY, PZ;
        public readonly bool SetsYaw;
        public readonly float Yaw;

        public TwoStoryLadderPose(string path, float px, float py, float pz, bool setsYaw, float yaw)
        {
            Path = path;
            PX = px;
            PY = py;
            PZ = pz;
            SetsYaw = setsYaw;
            Yaw = yaw;
        }
    }

    /// <summary>
    /// Room-state triggers (the AudioReverbTriggers that set and clear isInHangarShipRoom) and the two
    /// vanilla ladder roots for the two-story layouts. Paths are relative to HangarShip; every pose is
    /// absolute so a re-apply or an in-scene TwoStory -> WiderAndTwoStory refit lands on the same state.
    /// </summary>
    internal static class TwoStoryRoomTriggers
    {
        public const string UpstreamVersion = "2.2.14";
        public const string FrontLadderPath = "LadderShort";
        public const string RearLadderPath = "LadderShort (1)";
        public const string CloneSourcePath = Reverb + "OutsideShip";
        public const string CloneName = "MelMel.OutsideShip0";

        private const string Reverb = "ReverbTriggers/";
        private const string Horizontal = "ReverbTriggers/LeavingShipTriggers/HorizontalTriggers/";

        // Final transforms of 2 Story Ship 2.2.14 Setup.cs (combo branch 522-690, non-wider 747-877,
        // Clone 1388-1394) on top of Wider Ship Mod CreateBothSides (ShipSidesMethods.cs:218-269),
        // which upstream's combined runtime runs first; rows equal to vanilla are listed on purpose.
        private static readonly TwoStoryTriggerPose[] WiderAndTwoStoryRows =
        {
            Row(Reverb + "ShipDoorClosed", 8f, 3f, 0f, 17f, 8f, 16f),
            Row(Reverb + "ShipDoorOpened", 8f, 3f, 0f, 17f, 8f, 16f),
            Row(Reverb + "OutsideShip", -4.2f, 2.2f, 0.1f, 2.8f, 6f, 15f),
            Row(Reverb + "OutsideShip (1)", 7f, 4f, -9f, 20f, 10f, 1f),
            Row(Reverb + "OutsideShip (2)", 7f, 4f, 9f, 20f, 10f, 1f),
            Row(Reverb + "OutsideShip (3)", -2f, 5f, 0f, 2f, 1f, 16f),
            Row(Reverb + "OutsideShip (4)", 18.3918f, 3.1894999f, -0.16f, 19f, 10f, 1f),
            Row(Horizontal + "LeavingShip (1)", 1f, 3f, 11f, 12.118789f, 12.233803f, 1.1885679f),
            Row(Horizontal + "LeavingShip (2)", -5.0305023f, 3.2812f, -0.19268894f, 1f, 12f, 20f),
            Row(Horizontal + "LeavingShip (3)", -1f, 3f, -11f, 2.983845f, 12.2338f, 0.8325825f),
            Row(Horizontal + "LeavingShip (4)", 14f, 3f, 12f, 11.72582f, 12.233803f, 1.1885679f),
            Row(Horizontal + "LeavingShip (5)", 20.736435f, 3.2812f, 0.45090008f, 21f, 12f, 1f),
            Row(Horizontal + "LeavingShip (6)", 9f, 3f, -11f, 3.0666373f, 12.233803f, 12.587798f, active: false),
            Row(Horizontal + "LeavingShip (7)", 18f, 3f, -12f, 3.9304533f, 12.233803f, 1.3010062f),
        };

        private static readonly TwoStoryTriggerPose[] TwoStoryRows =
        {
            Row(Reverb + "ShipDoorClosed", 8f, 3f, 1f, 17f, 8f, 7f),
            Row(Reverb + "ShipDoorOpened", 8f, 3f, 1f, 17f, 8f, 7f),
            Row(Reverb + "OutsideShip", -4.2f, 2.2f, 0.1f, 1f, 2f, 1f),
            Row(Reverb + "OutsideShip (1)", 7f, 4f, -4f, 20f, 10f, 1f),
            Row(Reverb + "OutsideShip (2)", 7f, 4f, 6f, 20f, 10f, 1f),
            Row(Reverb + "OutsideShip (3)", -2f, 5f, 1f, 2f, 1f, 8f),
            Row(Reverb + "OutsideShip (4)", 18f, 3f, -1.5f, 15f, 8f, 0f),
            Row(Horizontal + "LeavingShip (1)", 1f, 3f, 8f, 12.118789f, 12.233803f, 1.1885679f),
            Row(Horizontal + "LeavingShip (2)", -5f, 3f, 1.5f, 1f, 12f, 12f),
            Row(Horizontal + "LeavingShip (3)", -1.1875458f, 3.2812f, -5.7979565f, 5.967689f, 12.233803f, 0.8325825f),
            Row(Horizontal + "LeavingShip (4)", 14f, 3f, 9f, 11.72582f, 12.233803f, 1.1885679f),
            Row(Horizontal + "LeavingShip (5)", 21f, 3f, 0.5f, 14f, 12f, 1f),
            Row(Horizontal + "LeavingShip (6)", 8.859505f, 3.2812f, -5.5214005f, 3.0666373f, 12.233803f, 12.587798f),
            Row(Horizontal + "LeavingShip (7)", 18.1138f, 3.2812f, -7.1261005f, 3.9304533f, 12.233803f, 1.3010062f),
        };

        private static readonly TwoStoryTriggerPose WiderAndTwoStoryClone =
            Row(Reverb + CloneName, 8f, 7f, 6f, 22f, 4f, 1f);

        private static readonly TwoStoryLadderPose[] WiderAndTwoStoryLadders =
        {
            new TwoStoryLadderPose(FrontLadderPath, 9.4f, -2.6f, 4.4f, setsYaw: true, yaw: 120f),
            new TwoStoryLadderPose(RearLadderPath, -9f, -2.6f, -16.2f, setsYaw: false, yaw: 0f),
        };

        private static readonly TwoStoryLadderPose[] TwoStoryLadders =
        {
            new TwoStoryLadderPose(FrontLadderPath, 9.4f, -2.6f, 1.4f, setsYaw: true, yaw: 90f),
            new TwoStoryLadderPose(RearLadderPath, -9f, -2.6f, -11.2f, setsYaw: false, yaw: 0f),
        };

        /// <summary>The room-trigger rows a layout sets; empty for Vanilla and Wider.</summary>
        public static IReadOnlyList<TwoStoryTriggerPose> For(ShipLayoutType layout)
        {
            switch (layout)
            {
                case ShipLayoutType.WiderAndTwoStory: return WiderAndTwoStoryRows;
                case ShipLayoutType.TwoStory: return TwoStoryRows;
                default: return Array.Empty<TwoStoryTriggerPose>();
            }
        }

        /// <summary>The OutsideShip clone a layout needs (WiderAndTwoStory only); its path is under ReverbTriggers.</summary>
        public static bool TryGetClone(ShipLayoutType layout, out TwoStoryTriggerPose clone)
        {
            bool has = layout == ShipLayoutType.WiderAndTwoStory;
            clone = has ? WiderAndTwoStoryClone : default;
            return has;
        }

        /// <summary>The ladder root poses a layout sets; empty for Vanilla and Wider.</summary>
        public static IReadOnlyList<TwoStoryLadderPose> LaddersFor(ShipLayoutType layout)
        {
            switch (layout)
            {
                case ShipLayoutType.WiderAndTwoStory: return WiderAndTwoStoryLadders;
                case ShipLayoutType.TwoStory: return TwoStoryLadders;
                default: return Array.Empty<TwoStoryLadderPose>();
            }
        }

        private static TwoStoryTriggerPose Row(string path, float px, float py, float pz, float sx, float sy, float sz, bool active = true)
        {
            return new TwoStoryTriggerPose(path, px, py, pz, sx, sy, sz, active);
        }
    }
}
