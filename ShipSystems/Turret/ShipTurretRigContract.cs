using System;
using System.Collections.Generic;

namespace Y4NGZCompany.ShipSystems.Turret
{
    /// <summary>
    /// #1560 S7e: the named-node contract between the ship turret asset (y4ngz-ship-turret.bundle) and the code
    /// that rigs it, plus the generated stand-in used when the asset is missing or broken. #1760 W14-D/W14-F: the root is
    /// the wall plate's back-face centre on the hull, +Z out of it; the wall bracket art under it (Pillar, Pillar/Telescope)
    /// is optional and rendered as authored; the code never looks it up or scales it. No UnityEngine usage, so the
    /// regression suites link it.
    /// </summary>
    internal static class ShipTurretRigContract
    {
        internal const string BundleFileName = "y4ngz-ship-turret.bundle";
        internal const string PrefabAddress = "Assets/Y4NGZ/ShipSystems/ShipTurret/ShipTurret.prefab";

        internal const string YawPivotPath = "YawPivot";
        internal const string YawRingPath = "YawPivot/YawRing";
        internal const string PitchPivotPath = "YawPivot/PitchPivot";
        internal const string GunPath = "YawPivot/PitchPivot/Gun";
        internal const string MuzzlePath = "YawPivot/PitchPivot/Muzzle";
        internal const string CameraPath = "YawPivot/PitchPivot/Camera";
        internal const string StatusLampPath = "YawPivot/PitchPivot/StatusLamp";
        internal const string PaintPlatePath = "PaintPlate";

        /// <summary>A collider proxy parent path naming the model root itself.</summary>
        internal const string RootPath = "";

        // The stand-in's bracket node; the boxes under it come from TurretWallMount.BracketBoxes.
        private const string StandInBracketPath = "Bracket";

        /// <summary>Every node the code looks up; PaintPlate is informational and the base art optional, so neither is required.</summary>
        internal static readonly string[] RequiredNodePaths =
        {
            YawPivotPath,
            YawRingPath,
            PitchPivotPath,
            GunPath,
            MuzzlePath,
            CameraPath,
            StatusLampPath,
        };

        internal const string PaintMaterialPrefix = "M_ShipTurret_Paint";
        internal const string MetalMaterialName = "M_ShipTurret_Metal";
        internal const string LampMaterialName = "M_ShipTurret_Lamp";

        /// <summary>Paint-aware renderers are found by material name, so authors may split the paint into several materials.</summary>
        internal static bool IsPaintMaterialName(string materialName)
        {
            return materialName != null && materialName.StartsWith(PaintMaterialPrefix, StringComparison.Ordinal);
        }

        /// <summary>Required paths whose node does not exist, in RequiredNodePaths order; a null predicate reports all of them.</summary>
        internal static List<string> FindMissingNodes(Func<string, bool> nodeExists)
        {
            var missing = new List<string>();
            for (int i = 0; i < RequiredNodePaths.Length; i++)
            {
                string path = RequiredNodePaths[i];
                if (nodeExists == null || !nodeExists(path))
                    missing.Add(path);
            }

            return missing;
        }

        internal enum FallbackShape : byte
        {
            Empty,
            Box,
            Cylinder,
            Sphere,
        }

        internal enum FallbackMaterial : byte
        {
            None,
            Metal,
            Paint,
            Lamp,
        }

        internal readonly struct FallbackPart
        {
            /// <summary>Slash path from the ShipTurret root, parents listed before children.</summary>
            internal readonly string Path;

            /// <summary>Empty = transform only; others = a Unity primitive mesh on that node.</summary>
            internal readonly FallbackShape Shape;

            internal readonly FallbackMaterial Material;

            /// <summary>Local position in the parent.</summary>
            internal readonly float PosX, PosY, PosZ;

            /// <summary>Local scale (Unity primitive cube = 1 m, cylinder = 1 m wide 2 m tall, sphere = 1 m).</summary>
            internal readonly float ScaleX, ScaleY, ScaleZ;

            /// <summary>Local X rotation in degrees (the barrels lie along +Z).</summary>
            internal readonly float EulerX;

            internal FallbackPart(string path, FallbackShape shape, FallbackMaterial material,
                float px, float py, float pz, float sx, float sy, float sz, float eulerX = 0f)
            {
                Path = path;
                Shape = shape;
                Material = material;
                PosX = px;
                PosY = py;
                PosZ = pz;
                ScaleX = sx;
                ScaleY = sy;
                ScaleZ = sz;
                EulerX = eulerX;
            }
        }

        /// <summary>
        /// The generated stand-in: exactly the contract hierarchy and names plus primitive child meshes, on a bracket of the
        /// <see cref="TurretWallMount.BracketBoxes"/> with the yaw pivot at (0, <see cref="TurretWallMount.YawPivotHeightMetres"/>,
        /// <see cref="TurretWallMount.YawPivotOutMetres"/>).
        /// </summary>
        internal static readonly FallbackPart[] FallbackParts = BuildFallbackParts();

        private static FallbackPart[] BuildFallbackParts()
        {
            TurretBracketBox[] bracket = TurretWallMount.BracketBoxes;
            var parts = new List<FallbackPart>(bracket.Length + 13)
            {
                new FallbackPart(StandInBracketPath, FallbackShape.Empty, FallbackMaterial.None, 0f, 0f, 0f, 1f, 1f, 1f),
            };
            for (int i = 0; i < bracket.Length; i++)
            {
                TurretBracketBox box = bracket[i];
                parts.Add(new FallbackPart(StandInBracketPath + "/" + box.Name, FallbackShape.Box, FallbackMaterial.Metal,
                    box.CenterX, box.CenterY, box.CenterZ, box.SizeX, box.SizeY, box.SizeZ));
            }

            parts.Add(new FallbackPart(YawPivotPath, FallbackShape.Empty, FallbackMaterial.None,
                0f, TurretWallMount.YawPivotHeightMetres, TurretWallMount.YawPivotOutMetres, 1f, 1f, 1f));
            parts.Add(new FallbackPart(YawRingPath, FallbackShape.Cylinder, FallbackMaterial.Metal, 0f, 0.04f, 0f, 0.46f, 0.04f, 0.46f));
            parts.Add(new FallbackPart(PitchPivotPath, FallbackShape.Empty, FallbackMaterial.None, 0f, 0.22f, 0f, 1f, 1f, 1f));
            parts.Add(new FallbackPart(GunPath, FallbackShape.Empty, FallbackMaterial.None, 0f, 0f, 0f, 1f, 1f, 1f));
            parts.Add(new FallbackPart("YawPivot/PitchPivot/Gun/Housing", FallbackShape.Box, FallbackMaterial.Paint, 0f, 0f, 0.10f, 0.55f, 0.45f, 0.60f));
            parts.Add(new FallbackPart("YawPivot/PitchPivot/Gun/BarrelLeft", FallbackShape.Cylinder, FallbackMaterial.Metal, -0.12f, 0.02f, 0.85f, 0.08f, 0.45f, 0.08f, 90f));
            parts.Add(new FallbackPart("YawPivot/PitchPivot/Gun/BarrelRight", FallbackShape.Cylinder, FallbackMaterial.Metal, 0.12f, 0.02f, 0.85f, 0.08f, 0.45f, 0.08f, 90f));
            parts.Add(new FallbackPart(MuzzlePath, FallbackShape.Empty, FallbackMaterial.None, 0f, 0.02f, 1.30f, 1f, 1f, 1f));
            parts.Add(new FallbackPart(CameraPath, FallbackShape.Empty, FallbackMaterial.None, 0.20f, 0.08f, 0.47f, 1f, 1f, 1f));
            parts.Add(new FallbackPart(StatusLampPath, FallbackShape.Sphere, FallbackMaterial.Lamp, 0.20f, 0.08f, 0.41f, 0.10f, 0.10f, 0.10f));
            parts.Add(new FallbackPart(PaintPlatePath, FallbackShape.Empty, FallbackMaterial.None, 0f, 0f, 0f, 1f, 1f, 1f));
            return parts.ToArray();
        }

        /// <summary>The Room layer by name, as the console's floor probe resolves it; this index when the layer has no name.</summary>
        internal const int RoomLayerFallback = 8;

        /// <summary>Name prefix of the runtime collider children (#1760 W3-1).</summary>
        internal const string ColliderProxyPrefix = "ColliderProxy_";

        /// <summary>One solid box the runtime adds under a model node: the asset ships no colliders.</summary>
        internal readonly struct ColliderProxy
        {
            /// <summary>The child is named <see cref="ColliderProxyPrefix"/> + Name.</summary>
            internal readonly string Name;

            /// <summary>Slash path of the parent node from the ShipTurret root (<see cref="RootPath"/> for the root); its scale is 1.</summary>
            internal readonly string ParentPath;

            /// <summary>BoxCollider centre and size in the parent's local space.</summary>
            internal readonly float CenterX, CenterY, CenterZ;
            internal readonly float SizeX, SizeY, SizeZ;

            internal ColliderProxy(string name, string parentPath, float cx, float cy, float cz, float sx, float sy, float sz)
            {
                Name = name;
                ParentPath = parentPath;
                CenterX = cx;
                CenterY = cy;
                CenterZ = cz;
                SizeX = sx;
                SizeY = sy;
                SizeZ = sz;
            }
        }

        // #1760 W3-1: the player walked through the turret. #1760 W14-D: one Bracket box per TurretWallMount.BracketBoxes entry on
        // the model root, then the gun's own: authored sizes from
        // docs/assets/32-ship-turret-asset.md where it gives one (housing), the stand-in's otherwise. Housing and barrels sit
        // inside the mesh (at most 0.02 m) so a passing body does not snag on them. The ring sits under YawPivot, not YawRing:
        // the stand-in's YawRing node is a scaled primitive, and a child of it would inherit that scale. The barrels are one
        // box over both barrel axes (authored Y 0.11, stand-in 0.02) from inside the housing to the muzzle at Z 1.30.
        internal static readonly ColliderProxy[] ColliderProxies = BuildColliderProxies();

        /// <summary>Name prefix of the bracket's collider proxies: <see cref="ColliderProxyPrefix"/> + this + the box name.</summary>
        internal const string BracketProxyPrefix = "Bracket";

        private static ColliderProxy[] BuildColliderProxies()
        {
            TurretBracketBox[] bracket = TurretWallMount.BracketBoxes;
            var proxies = new List<ColliderProxy>(bracket.Length + 3);
            for (int i = 0; i < bracket.Length; i++)
            {
                TurretBracketBox box = bracket[i];
                proxies.Add(new ColliderProxy(BracketProxyPrefix + box.Name, RootPath,
                    box.CenterX, box.CenterY, box.CenterZ, box.SizeX, box.SizeY, box.SizeZ));
            }

            proxies.Add(new ColliderProxy("YawRing", YawPivotPath, 0f, 0.04f, 0f, 0.46f, 0.08f, 0.46f));
            proxies.Add(new ColliderProxy("Housing", GunPath, 0f, 0f, 0.10f, 0.54f, 0.44f, 0.59f));
            proxies.Add(new ColliderProxy("Barrels", GunPath, 0f, 0.065f, 0.845f, 0.32f, 0.17f, 0.91f));
            return proxies.ToArray();
        }
    }
}
