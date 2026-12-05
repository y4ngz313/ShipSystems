using UnityEngine;

namespace Y4NGZCompany.ShipSystems.Turret
{
    /// <summary>
    /// #1560 S7a2: the turret console furniture's fixed facts: the save/network names, the S7c bundle and
    /// its prefab contract (docs/assets/30-turret-console-asset.md), and the generated children. Free of
    /// Unity calls (Vector3 is only constructed and read), so the regression suite links it.
    /// </summary>
    internal static class TurretConsoleSpec
    {
        /// <summary>Stable forever: it names the vanilla save keys (ShipUnlockMoved_/Pos_/Rot_).</summary>
        internal const string UnlockableName = "Turret Console";
        /// <summary>Stable forever: the network prefab hash is derived from it.</summary>
        internal const string PrefabName = "LGUShipSystems_TurretConsoleFurniture";
        internal const string DawnNamespace = "lgu_ship_systems";
        internal const string DawnUnlockableKey = "turret_console";
        internal const string LogLabel = "turret console";

        internal const string BundleFileName = "y4ngz-turret-console.bundle";
        internal const string PrefabAddress = "assets/y4ngz/shipsystems/turretconsole/y4ngz_turretconsole.prefab";

        /// <summary>Vanilla's PlaceableShipObjects layer, the only layer build mode's selection ray hits.</summary>
        internal const int PlaceableLayer = 26;

        // Generated children of the network prefab root.
        internal const string VisualChild = "Visual";
        internal const string PlaceableHandleChild = "TurretConsole_PlaceableHandle";
        internal const string PlacementMeshProxyChild = "TurretConsole_PlacementMeshProxy";
        internal const string InteractTriggerChild = "TurretConsole_InteractTrigger";
        internal const string OperatorStandChild = "OperatorStand";
        internal const string FallbackHousingChild = "TurretConsole_FallbackHousing";

        // Bundle parts, relative to Visual (the S7c prefab root).
        internal const string ScreenPath = "Screen";
        internal const string GripLeftPath = "Grip_L";
        internal const string GripRightPath = "Grip_R";
        internal const string FireButtonPath = "Grip_R/FireButton";
        internal const string AuxButtonPath = "Grip_L/AuxButton";
        internal const string LedReadyPath = "Led_Ready";
        internal const string LedCooldownPath = "Led_Cooldown";
        internal const string LedFaultPath = "Led_Fault";
        internal const string OperatorAnchorPath = "OperatorAnchor";
        internal const string WallSnapPath = "WallSnap";

        // The prefab contract, root frame: origin = back plate centre at screen-centre height, +Z out of
        // the wall, +Y up. A missing bundle builds its stand-ins from these.
        internal static readonly Vector3 OperatorAnchorLocal = new Vector3(0f, 0f, 0.8625f);
        internal const float OperatorAnchorYawDeg = 180f;
        internal static readonly Vector3 WallSnapLocal = new Vector3(0f, -0.075f, 0f);
        /// <summary>
        /// The Interact box, the one source for the handle, the trigger and every placement: it clears the
        /// grips by 1.5 mm, so it is copied, never widened.
        /// </summary>
        internal static readonly Vector3 InteractCentre = new Vector3(0f, -0.075f, 0.29125f);
        internal static readonly Vector3 InteractSize = new Vector3(0.73f, 0.73f, 0.5825f);

        /// <summary>
        /// D29: the screen centre (the root) sits this far above the ship floor, the vanilla Terminal's screen
        /// height (a Lethal Company player is 2.5 m tall with the eye at 2.36 m).
        /// </summary>
        internal const float ScreenCentreHeight = 2.42f;
        /// <summary>
        /// The stand's floor probe under the anchor (at <see cref="ScreenCentreHeight"/>); beyond it the stand falls
        /// back. It reaches 1.58 m under the floor, as F6's 3 m did under a 1.45 m anchor.
        /// </summary>
        internal const float StandProbeMetres = 4f;

        /// <summary>
        /// The vanilla terminal trigger's own animation (its InteractTrigger in the offline level3 dump:
        /// animationString SA_Typing, stopAnimationString SA_stopAnimation, animationWaitTime 2).
        /// </summary>
        internal const string TurretConsoleTriggerAnimation = "SA_Typing";
        internal const string TurretConsoleStopAnimation = "SA_stopAnimation";

        /// <summary>The ship child the default pose is resolved from (HangarShip = elevatorTransform).</summary>
        internal const string MonitorWallPath = "ShipModels2b/MonitorWall";

        // The vanilla MonitorWall in the HangarShip frame, from the MonitorWall hierarchy of the offline
        // level3 dump: position, yaw and uniform lossy scale. The prefab's default offset and a ship without
        // the wall use it.
        internal static readonly Vector3 VanillaMonitorWallPosition = new Vector3(9.6725f, 4.4832f, -6.25f);
        internal const float VanillaMonitorWallYawDeg = 9.192f;
        internal const float VanillaMonitorWallScale = 1.1554868f;
    }
}
