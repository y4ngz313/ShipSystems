using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using UnityEngine;
using Y4NGZCompany.ShipSystems.Layout;
using Y4NGZCore.Diagnostics;
using Y4NGZCore.Modules.Net;

namespace Y4NGZCompany.ShipSystems.Turret
{
    internal static partial class ShipTurret
    {
        private static string _lastDebugAction;

        /// <summary>Debug: the local preview of the selected gun (see <see cref="SelectedSide"/>).</summary>
        internal static void DebugSetPreview(bool on)
        {
            DebugSetPreview(on, SelectedSide);
        }

        /// <summary>Debug: the local preview of <paramref name="side"/>; local only, nothing is sent.</summary>
        internal static void DebugSetPreview(bool on, TurretSide side)
        {
            if (!TurretSides.IsValid(side))
            {
                LogDebugAction("Debug: preview refused: side " + (int)side + " names no gun");
                return;
            }

            SetDebugPreview(on, side);
            string tag = TurretSides.Tag(side);
            LogDebugAction(!IsGunSpawned(side)
                ? "Debug: preview refused: " + tag + " not spawned"
                : on ? "Debug: preview on " + tag : "Debug: preview off");
        }

        /// <summary>Debug: the local preview of gun <paramref name="sideId"/> (0 port, 1 starboard).</summary>
        internal static void DebugPreviewGun(int sideId)
        {
            if (sideId < 0 || sideId >= TurretSides.Count)
            {
                LogDebugAction("Debug: preview refused: side " + sideId + " names no gun");
                return;
            }

            DebugSetPreview(true, (TurretSide)sideId);
        }

        /// <summary>
        /// Debug: both guns' table mounts for the current layout against the mounts that stand. Each gun reads
        /// the fixture layout of its own face: port on the +Z (Right) face, starboard on the -Z (Left) face.
        /// </summary>
        internal static void DebugDescribeMounts()
        {
            ShipLayoutType layout = ShipLayoutManager.CurrentLayout;
            var text = new StringBuilder(256);
            text.Append("Debug wall mounts: layout=").Append(layout).Append(" side=").Append(ShipLayoutManager.CurrentWiderSide);
            for (int i = 0; i < Guns.Length; i++)
            {
                TurretGun gun = Guns[i];
                TurretWallPose pose = TurretWallMount.Get(gun.Side, ShipLayoutManager.FixtureLayout(MountFace(gun.Side)));
                text.Append(' ').Append(TurretSides.Tag(gun.Side))
                    .Append(" table=").Append(DebugPose(pose))
                    .Append(" current=").Append(gun.Mount != null
                        ? DebugPosition(gun.Mount.localPosition) + " yaw=" + DebugNumber(gun.Mount.localEulerAngles.y)
                        : "none")
                    .Append(';');
            }

            LogDebugAction(text.ToString());
        }

        // The hull face a gun's wall mount stands on: port +Z is the Right face, starboard -Z the Left.
        private static HullFace MountFace(TurretSide side)
        {
            return side == TurretSide.Port ? HullFace.Right : HullFace.Left;
        }

        /// <summary>Debug: both guns' table mounts for <paramref name="layoutName"/> (the current layout when empty).</summary>
        internal static void DebugDescribeMounts(string layoutName)
        {
            if (string.IsNullOrEmpty(layoutName))
            {
                DebugDescribeMounts();
                return;
            }

            if (!Enum.TryParse(layoutName, true, out ShipLayoutType layout)
                || !Enum.IsDefined(typeof(ShipLayoutType), layout))
            {
                LogDebugAction("Debug wall mounts: unknown layout \"" + layoutName + "\"");
                return;
            }

            if (layout == ShipLayoutManager.CurrentLayout)
            {
                DebugDescribeMounts();
                return;
            }

            LogDebugAction("Debug wall mounts: layout=" + layout + " (not applied) "
                + TurretSides.Tag(TurretSide.Port) + " table=" + DebugPose(TurretWallMount.Get(TurretSide.Port, layout)) + "; "
                + TurretSides.Tag(TurretSide.Starboard) + " table=" + DebugPose(TurretWallMount.Get(TurretSide.Starboard, layout)) + ";");
        }

        internal static string DebugGetStatus()
        {
            var text = new StringBuilder(768);
            text.Append("unlocked=").Append(IsUnlocked).Append(" spawned=").Append(IsSpawned)
                .Append(" level=").Append(_level);
            text.Append("\nlayout=").Append(ShipLayoutManager.CurrentLayout);
            for (int i = 0; i < Guns.Length; i++)
            {
                TurretGun gun = Guns[i];
                text.Append("\n[").Append(TurretSides.Tag(gun.Side)).Append("] spawned=").Append(gun.IsSpawned)
                    .Append(" mount=").Append(gun.Mount != null ? DebugPosition(gun.Mount.localPosition) : "none")
                    .Append(" aim=").Append(DebugAim(gun.TargetYaw, gun.TargetPitch))
                    .Append(" cooldown=").Append(DebugNumber(gun.CooldownRemaining))
                    .Append(" view=").Append(gun.View != null ? gun.View.width + "x" + gun.View.height : "none");
            }

            text.Append("\noperator=").Append(DebugClient(OperatorClientId))
                .Append(" selected=").Append(TurretSides.Tag(SelectedSide))
                .Append(" localOperating=").Append(LocalOperating)
                .Append(" preview=").Append(DebugPreviewActive ? TurretSides.Tag(_debugPreviewSide) : "off");

            Camera camera = Guns[(int)ScreenSide].Camera;
            text.Append('\n');
            if (camera != null)
                text.Append("screen camera [").Append(TurretSides.Tag(ScreenSide)).Append("] far=")
                    .Append(camera.farClipPlane.ToString("0.####", CultureInfo.InvariantCulture))
                    .Append(" cullingMask=0x").Append(camera.cullingMask.ToString("X8", CultureInfo.InvariantCulture));
            else
                text.Append("no camera");

            text.Append("\nLast debug action: ").Append(_lastDebugAction ?? "none");
            text.Append("\nPer-gun poses, pivots, cameras and proxies: DescribeGuns()");
            return text.ToString();
        }

        /// <summary>
        /// Pilot proof: one block per gun with its mount (ship-local and world), pivots, muzzle and camera in world
        /// space, every aim this peer knows (host authority on the host only, the replicated target, the visual and the local
        /// prediction), the yaw limit, the cooldown and every collider proxy; then the lease and the selections.
        /// </summary>
        internal static string DebugDescribeGuns()
        {
            var text = new StringBuilder(2048);
            bool host = NetworkRole.IsListeningServer();
            text.Append("layout=").Append(ShipLayoutManager.CurrentLayout)
                .Append(" mountedLayout=").Append(MountedLayout)
                .Append(" level=").Append(_level)
                .Append(" host=").Append(host)
                .Append(" operator=").Append(DebugClient(OperatorClientId))
                .Append(" hostSelected=").Append(TurretSides.Tag(host ? Authority.SelectedSide : _hostSide))
                .Append(" localSelected=").Append(TurretSides.Tag(_localSide))
                .Append(" selected=").Append(TurretSides.Tag(SelectedSide))
                .Append(" localOperating=").Append(LocalOperating)
                .Append(" preview=").Append(DebugPreviewActive ? TurretSides.Tag(_debugPreviewSide) : "off");

            for (int i = 0; i < Guns.Length; i++)
            {
                TurretGun gun = Guns[i];
                TurretSide side = gun.Side;
                text.Append("\n[").Append(TurretSides.Tag(side)).Append("] side=").Append((int)side)
                    .Append(" spawned=").Append(gun.IsSpawned);

                Transform mount = gun.Mount;
                if (mount != null)
                {
                    text.Append("\n  mount local=").Append(DebugPosition(mount.localPosition))
                        .Append(" yaw=").Append(DebugNumber(mount.localEulerAngles.y))
                        .Append(" world=").Append(DebugPosition(mount.position))
                        .Append(" fwd=").Append(DebugPosition(mount.forward));
                }
                else
                {
                    text.Append("\n  mount none");
                }

                text.Append("\n  yawPivot=").Append(DebugWorld(gun.YawPivot))
                    .Append(" pitchPivot=").Append(DebugWorld(gun.PitchPivot));
                text.Append("\n  muzzle=").Append(DebugWorld(gun.Muzzle))
                    .Append(" fwd=").Append(gun.Muzzle != null ? DebugPosition(gun.Muzzle.forward) : "none");
                Transform eye = gun.Camera != null ? gun.Camera.transform : null;
                text.Append("\n  camera=").Append(DebugWorld(eye))
                    .Append(" fwd=").Append(eye != null ? DebugPosition(eye.forward) : "none")
                    .Append(" view=").Append(gun.View != null ? "on" : "off");
                text.Append("\n  aim host=").Append(host ? DebugAim(Authority.Yaw(side), Authority.Pitch(side)) : "n/a")
                    .Append(" target=").Append(DebugAim(gun.TargetYaw, gun.TargetPitch))
                    .Append(" visual=").Append(DebugAim(gun.VisualYaw, gun.VisualPitch))
                    .Append(" local=").Append(DebugAim(gun.LocalYaw, gun.LocalPitch))
                    .Append(" yawLimit=").Append(DebugNumber(TurretWallMount.YawLimitDeg(side)))
                    .Append(" pitchFloor=").Append(DebugNumber(TurretWallMount.PitchMinDeg(side, MountedLayout, gun.TargetYaw)))
                    .Append(" cooldown=").Append(DebugNumber(host ? Authority.CooldownRemaining(side, Time.realtimeSinceStartup) : gun.CooldownRemaining));

                BoxCollider[] proxies = gun.Proxies;
                text.Append("\n  proxies=").Append(proxies.Length);
                for (int p = 0; p < proxies.Length; p++)
                {
                    BoxCollider box = proxies[p];
                    if (box == null)
                    {
                        text.Append("\n    destroyed");
                        continue;
                    }

                    Bounds bounds = box.bounds;
                    text.Append("\n    ").Append(box.gameObject.name)
                        .Append(" layer=").Append(box.gameObject.layer)
                        .Append(" enabled=").Append(box.enabled && box.gameObject.activeInHierarchy)
                        .Append(" trigger=").Append(box.isTrigger)
                        .Append(" min=").Append(DebugPosition(bounds.min))
                        .Append(" max=").Append(DebugPosition(bounds.max));
                }
            }

            string dump = text.ToString();
            LogDebugAction("Debug: describe guns:\n" + dump);
            return dump;
        }

        /// <summary>
        /// Pilot proof: the mount-relative yaw and pitch that point <paramref name="sideId"/>'s muzzle at a world point,
        /// solved from the live pivots without moving them, and whether that aim is inside the gun's clamps. Pure maths: aims
        /// nothing.
        /// </summary>
        internal static string DebugSolveAim(int sideId, float wx, float wy, float wz)
        {
            if (sideId < 0 || sideId >= TurretSides.Count)
                return LogDebugResult("Debug: solve aim refused: side " + sideId + " names no gun");
            var side = (TurretSide)sideId;
            TurretGun gun = Guns[sideId];
            if (gun.YawPivot == null || gun.PitchPivot == null || gun.Muzzle == null)
                return LogDebugResult("Debug: solve aim refused: " + TurretSides.Tag(side) + " not spawned");
            if (!IsFinite(wx) || !IsFinite(wy) || !IsFinite(wz))
                return LogDebugResult("Debug: solve aim refused: non-finite point");

            var target = new Vector3(wx, wy, wz);
            if (!TrySolveAim(gun, target, out float yaw, out float pitch))
                return LogDebugResult("Debug: solve aim " + TurretSides.Tag(side) + ": no solution (point on the pitch axis or the muzzle has no pitch reach)");

            float limit = TurretWallMount.YawLimitDeg(side);
            ShipLayoutType layout = MountedLayout;
            TurretWallMount.ClampAim(side, layout, yaw, pitch, out float clampedYaw, out float clampedPitch);
            float floor = TurretWallMount.PitchMinDeg(side, layout, clampedYaw);
            bool yawInside = Mathf.Abs(yaw) <= limit;
            bool pitchInside = pitch >= floor && pitch <= ShipTurretAuthority.PitchMaxDeg;
            return LogDebugResult("Debug: solve aim " + TurretSides.Tag(side) + " target=" + DebugPosition(target)
                + " yaw=" + DebugNumber(yaw) + " pitch=" + DebugNumber(pitch)
                + " inside=" + (yawInside && pitchInside)
                + " yawInside=" + yawInside + " (limit " + DebugNumber(limit) + ")"
                + " pitchInside=" + pitchInside + " (" + DebugNumber(floor) + ".." + DebugNumber(ShipTurretAuthority.PitchMaxDeg)
                + " on " + layout + ")"
                + " clamped=" + DebugAim(clampedYaw, clampedPitch));
        }

        /// <summary>
        /// Pilot proof, host only: aims <paramref name="sideId"/> while nobody operates, through the authority's
        /// clamps, and broadcasts it like an operator's aim. Refused on a client and while someone holds the lease.
        /// </summary>
        internal static string DebugAimGun(int sideId, float yawDeg, float pitchDeg)
        {
            if (!NetworkRole.IsListeningServer())
                return LogDebugResult("Debug: aim refused: host only");
            if (sideId < 0 || sideId >= TurretSides.Count)
                return LogDebugResult("Debug: aim refused: side " + sideId + " names no gun");
            var side = (TurretSide)sideId;
            if (!Authority.TryDebugAim(side, yawDeg, pitchDeg))
                return LogDebugResult("Debug: aim " + TurretSides.Tag(side) + " refused: someone operates or the aim is not finite");

            Guns[sideId].HostAimDirty = true;
            return LogDebugResult("Debug: aim " + TurretSides.Tag(side) + " requested=" + DebugAim(yawDeg, pitchDeg)
                + " applied=" + DebugAim(Authority.Yaw(side), Authority.Pitch(side)));
        }

        // Clearance sweep: the proxies that turn with the gun (the bracket's stand still), the invisible helper
        // layers it ignores, the contact lines kept per list, the smallest step and the overlap buffer.
        private static readonly string[] SweepProxyNames = { "YawRing", "Housing", "Barrels" };
        private static readonly string[] SweepIgnoredLayers = { "ScanNode", "NavigationSurface" };
        private const int SweepContactLineCap = 40;
        private const float SweepMinStepDeg = 1f;
        private static readonly Collider[] SweepHits = new Collider[64];

        /// <summary>
        /// Pilot clearance proof, host only and while nobody holds the lease: poses gun <paramref name="sideId"/> at
        /// every yaw from -limit to +limit and every pitch from -46 to +25 in <paramref name="stepDeg"/> steps (the limits and
        /// that yaw's pitch floor always included), and overlaps its YawRing, Housing and Barrels proxies against every layer,
        /// ignoring triggers, both turret mounts, players and the ScanNode/NavigationSurface helpers. Contacts at poses the
        /// clamp allows and at poses below the pitch floor are listed apart, so the second list shows whether the floor is
        /// needed. The gun's pose is restored afterwards; nothing is sent.
        /// </summary>
        internal static string DebugSweepClearance(int sideId, float stepDeg)
        {
            if (!NetworkRole.IsListeningServer())
                return LogDebugResult("Debug: sweep refused: host only");
            if (sideId < 0 || sideId >= TurretSides.Count)
                return LogDebugResult("Debug: sweep refused: side " + sideId + " names no gun");
            if (Authority.OperatorClientId != NoOperator)
                return LogDebugResult("Debug: sweep refused: someone operates");
            if (!IsFinite(stepDeg) || stepDeg < SweepMinStepDeg)
                return LogDebugResult("Debug: sweep refused: the step must be at least " + DebugNumber(SweepMinStepDeg) + " degrees");

            var side = (TurretSide)sideId;
            TurretGun gun = Guns[sideId];
            List<BoxCollider> boxes = SweepBoxes(gun);
            if (!gun.IsSpawned || gun.YawPivot == null || gun.PitchPivot == null || boxes.Count == 0)
                return LogDebugResult("Debug: sweep refused: " + TurretSides.Tag(side) + " not spawned");

            ShipLayoutType layout = MountedLayout;
            float limit = TurretWallMount.YawLimitDeg(side);
            List<float> yaws = SweepValues(-limit, limit, stepDeg);
            List<float> grid = SweepValues(ShipTurretAuthority.PitchMinDeg, ShipTurretAuthority.PitchMaxDeg, stepDeg);
            var allowed = new List<string>();
            var belowFloor = new List<string>();
            int allowedPoses = 0;
            int belowFloorPoses = 0;
            float visualYaw = gun.VisualYaw;
            float visualPitch = gun.VisualPitch;
            try
            {
                for (int y = 0; y < yaws.Count; y++)
                {
                    float yaw = yaws[y];
                    float floor = TurretWallMount.PitchMinDeg(side, layout, yaw);
                    var pitches = new List<float>(grid);
                    if (!pitches.Exists(pitch => Mathf.Abs(pitch - floor) < 1e-3f))
                    {
                        pitches.Add(floor);
                        pitches.Sort();
                    }

                    for (int p = 0; p < pitches.Count; p++)
                    {
                        bool allowedPose = pitches[p] >= floor;
                        if (allowedPose)
                            allowedPoses++;
                        else
                            belowFloorPoses++;
                        SweepPose(gun, yaw, pitches[p], boxes, allowedPose ? allowed : belowFloor);
                    }
                }
            }
            finally
            {
                gun.VisualYaw = visualYaw;
                gun.VisualPitch = visualPitch;
                ApplyAim(gun);
                Physics.SyncTransforms();
            }

            var text = new StringBuilder(4096);
            text.Append("Debug: sweep ").Append(TurretSides.Tag(side)).Append(" layout=").Append(layout)
                .Append(" step=").Append(DebugNumber(stepDeg))
                .Append(" envelope yaw ").Append(DebugNumber(-limit)).Append("..").Append(DebugNumber(limit))
                .Append(" pitch ").Append(DebugNumber(ShipTurretAuthority.PitchMinDeg)).Append("..").Append(DebugNumber(ShipTurretAuthority.PitchMaxDeg));
            AppendSweepFloors(text, side, layout);
            AppendSweepContacts(text, "allowed", allowedPoses, allowed);
            AppendSweepContacts(text, "below the floor", belowFloorPoses, belowFloor);
            return LogDebugResult(text.ToString());
        }

        /// <summary>The proxies of <paramref name="gun"/> that turn with it (<see cref="SweepProxyNames"/>), in recipe order.</summary>
        private static List<BoxCollider> SweepBoxes(TurretGun gun)
        {
            var boxes = new List<BoxCollider>(SweepProxyNames.Length);
            BoxCollider[] proxies = gun.Proxies;
            for (int i = 0; i < proxies.Length; i++)
            {
                if (proxies[i] != null && Array.IndexOf(SweepProxyNames, SweepProxyName(proxies[i])) >= 0)
                    boxes.Add(proxies[i]);
            }

            return boxes;
        }

        // One pose through the gun's own aim path, then every turning proxy's world box against the scene.
        private static void SweepPose(TurretGun gun, float yaw, float pitch, List<BoxCollider> boxes, List<string> contacts)
        {
            gun.VisualYaw = yaw;
            gun.VisualPitch = pitch;
            ApplyAim(gun);
            Physics.SyncTransforms();
            for (int b = 0; b < boxes.Count; b++)
            {
                BoxCollider box = boxes[b];
                Transform node = box.transform;
                Vector3 scale = node.lossyScale;
                Vector3 half = Vector3.Scale(box.size * 0.5f, new Vector3(Mathf.Abs(scale.x), Mathf.Abs(scale.y), Mathf.Abs(scale.z)));
                int count = Physics.OverlapBoxNonAlloc(node.TransformPoint(box.center), half, SweepHits, node.rotation, ~0, QueryTriggerInteraction.Ignore);
                for (int i = 0; i < count; i++)
                {
                    Collider hit = SweepHits[i];
                    if (hit == null || IsShotIgnored(hit) || Array.IndexOf(SweepIgnoredLayers, LayerMask.LayerToName(hit.gameObject.layer)) >= 0)
                        continue;
                    contacts.Add(DebugNumber(yaw) + "/" + DebugNumber(pitch) + " " + SweepProxyName(box) + " " + hit.name
                        + "@" + SweepLayerName(hit.gameObject.layer));
                }
            }
        }

        // from, from + step, ... below to, then to itself.
        private static List<float> SweepValues(float from, float to, float step)
        {
            var values = new List<float>();
            for (int i = 0; ; i++)
            {
                float value = from + i * step;
                if (value >= to - 1e-3f)
                    break;
                values.Add(value);
            }

            values.Add(to);
            return values;
        }

        private static void AppendSweepFloors(StringBuilder text, TurretSide side, ShipLayoutType layout)
        {
            TurretPitchFloor[] floors = TurretWallMount.PitchFloors;
            for (int i = 0; i < floors.Length; i++)
            {
                if (floors[i].Side != side || floors[i].Layout != layout)
                    continue;
                text.Append(", floor ").Append(DebugNumber(floors[i].MinPitchDeg))
                    .Append(" for yaw > ").Append(DebugNumber(floors[i].YawAboveDeg));
                if (!float.IsPositiveInfinity(floors[i].YawUpToDeg))
                    text.Append(" up to ").Append(DebugNumber(floors[i].YawUpToDeg));
            }
        }

        private static void AppendSweepContacts(StringBuilder text, string label, int poses, List<string> contacts)
        {
            text.Append('\n').Append(label).Append(": poses=").Append(poses).Append(" contacts=").Append(contacts.Count);
            if (contacts.Count == 0)
            {
                text.Append(poses > 0 ? " clear" : string.Empty);
                return;
            }

            int shown = Math.Min(contacts.Count, SweepContactLineCap);
            for (int i = 0; i < shown; i++)
                text.Append("\n  ").Append(contacts[i]);
            if (contacts.Count > shown)
                text.Append("\n  ... ").Append(contacts.Count - shown).Append(" more");
        }

        private static string SweepProxyName(BoxCollider box)
        {
            string name = box.gameObject.name;
            return name.StartsWith(ShipTurretRigContract.ColliderProxyPrefix, StringComparison.Ordinal)
                ? name.Substring(ShipTurretRigContract.ColliderProxyPrefix.Length)
                : name;
        }

        private static string SweepLayerName(int layer)
        {
            string name = LayerMask.LayerToName(layer);
            return string.IsNullOrEmpty(name) ? layer.ToString(CultureInfo.InvariantCulture) : name;
        }

        // The yaw/pitch (degrees, unclamped) that put the gun's forward (Muzzle.forward) along the line PitchPivot -> target. The
        // pose is gun forward = frame * yawRest * Ry(yaw) * pitchRest * Rx(-pitch) * f, with frame = the YawPivot's parent and
        // f = the muzzle's forward in PitchPivot space: pitch comes from the y component (the yaw turn keeps it), yaw from the
        // horizontal angle; of the two pitch roots the one nearer 0 wins. The pitch pivot may sit off the yaw axis, so the
        // solve repeats from where that yaw would carry it.
        private static bool TrySolveAim(TurretGun gun, Vector3 worldTarget, out float yawDeg, out float pitchDeg)
        {
            yawDeg = 0f;
            pitchDeg = 0f;
            Transform frame = gun.YawPivot.parent;
            Quaternion frameRotation = frame != null ? frame.rotation : Quaternion.identity;
            Vector3 pivotOffset = gun.PitchPivot.position - gun.YawPivot.position;
            Quaternion yawNow = gun.YawPivot.rotation;
            Vector3 f = gun.Muzzle.localRotation * Vector3.forward;
            float y0 = (gun.PitchRestRotation * new Vector3(f.x, 0f, 0f)).y;
            float y1 = (gun.PitchRestRotation * new Vector3(0f, f.y, f.z)).y;
            float y2 = (gun.PitchRestRotation * new Vector3(0f, f.z, -f.y)).y;
            float r = Mathf.Sqrt(y1 * y1 + y2 * y2);
            if (r < 1e-6f)
                return false;
            float phi = Mathf.Atan2(y2, y1);

            for (int pass = 0; pass < 4; pass++)
            {
                Quaternion yawThen = frameRotation * gun.YawRestRotation * Quaternion.Euler(0f, yawDeg, 0f);
                Vector3 pitchPivot = gun.YawPivot.position + yawThen * (Quaternion.Inverse(yawNow) * pivotOffset);
                Vector3 direction = Quaternion.Inverse(frameRotation) * (worldTarget - pitchPivot);
                if (direction.sqrMagnitude < 1e-10f)
                    return false;

                Vector3 u = Quaternion.Inverse(gun.YawRestRotation) * direction.normalized;
                float spread = Mathf.Acos(Mathf.Clamp((u.y - y0) / r, -1f, 1f));
                float p1 = Mathf.DeltaAngle(0f, (phi + spread) * Mathf.Rad2Deg);
                float p2 = Mathf.DeltaAngle(0f, (phi - spread) * Mathf.Rad2Deg);
                pitchDeg = Mathf.Abs(p1) <= Mathf.Abs(p2) ? p1 : p2;

                Vector3 w = gun.PitchRestRotation * (Quaternion.Euler(-pitchDeg, 0f, 0f) * f);
                float yaw = Mathf.Atan2(u.x, u.z) - Mathf.Atan2(w.x, w.z);
                yawDeg = Mathf.DeltaAngle(0f, yaw * Mathf.Rad2Deg);
            }

            return true;
        }

        /// <summary>
        /// <paramref name="side"/>'s unclamped yaw and pitch toward a world point, from its live pivots (the console's
        /// debug aim). False while that gun is not spawned or the point has no solution.
        /// </summary>
        internal static bool TrySolveAim(TurretSide side, Vector3 worldTarget, out float yawDeg, out float pitchDeg)
        {
            yawDeg = 0f;
            pitchDeg = 0f;
            TurretGun gun = GunOrNull(side);
            if (gun == null || !gun.IsSpawned || gun.YawPivot == null || gun.PitchPivot == null || gun.Muzzle == null)
                return false;
            return TrySolveAim(gun, worldTarget, out yawDeg, out pitchDeg);
        }

        /// <summary>Debug: the first enabled console, or null.</summary>
        private static TurretConsole DebugConsole()
        {
            return TurretConsole.Enabled.Count > 0 ? TurretConsole.Enabled[0] : null;
        }

        internal static void DebugSetScanlines(bool on)
        {
            TurretConsole console = DebugConsole();
            if (console == null)
            {
                LogDebugAction("Debug: scanlines refused: no console");
                return;
            }

            LogDebugAction(console.DebugSetScanlines(on)
                ? "Debug: scanlines " + (on ? "on" : "off")
                : "Debug: scanlines refused: overlay not built (flag " + (on ? "on" : "off") + ")");
        }

        internal static void DebugSetScanlineKeyword(string keyword, bool on)
        {
            TurretConsole console = DebugConsole();
            if (console == null)
            {
                LogDebugAction("Debug: scanline keyword refused: no console");
                return;
            }

            LogDebugAction(console.DebugSetScanlineKeyword(keyword, on)
                ? "Debug: scanline keyword " + keyword + " " + (on ? "enabled" : "disabled")
                : "Debug: scanline keyword " + keyword + " refused: no scanline material");
        }

        internal static void DebugSetScanlineFloat(string property, float value)
        {
            TurretConsole console = DebugConsole();
            if (console == null)
            {
                LogDebugAction("Debug: scanline float refused: no console");
                return;
            }

            if (console.DebugSetScanlineFloat(property, value))
            {
                LogDebugAction("Debug: scanline float " + property + "="
                    + value.ToString("0.####", CultureInfo.InvariantCulture));
                return;
            }

            ModuleLog.ShipSystems.LogWarning(LogPrefix + "Debug: scanline float " + property
                + " not set: no scanline material or property absent.");
            LogDebugAction("Debug: scanline float " + property + " refused: absent");
        }

        internal static string DebugDescribeScreen()
        {
            TurretConsole console = DebugConsole();
            string dump = console != null ? console.DebugDescribeScreen() : "no console";
            LogDebugAction("Debug: describe screen:\n" + dump);
            return dump;
        }

        private static string DebugPosition(Vector3 position)
        {
            return "(" + position.x.ToString("0.####", CultureInfo.InvariantCulture)
                + ", " + position.y.ToString("0.####", CultureInfo.InvariantCulture)
                + ", " + position.z.ToString("0.####", CultureInfo.InvariantCulture) + ")";
        }

        private static string DebugWorld(Transform node)
        {
            return node != null ? DebugPosition(node.position) : "none";
        }

        private static string DebugPose(TurretWallPose pose)
        {
            return DebugPosition(new Vector3(pose.X, pose.Y, pose.Z)) + " yaw=" + DebugNumber(pose.YawDeg);
        }

        private static string DebugAim(float yawDeg, float pitchDeg)
        {
            return "(" + DebugNumber(yawDeg) + ", " + DebugNumber(pitchDeg) + ")";
        }

        private static string DebugNumber(float value)
        {
            return value.ToString("0.###", CultureInfo.InvariantCulture);
        }

        private static string DebugClient(ulong clientId)
        {
            return clientId == NoOperator ? "none" : clientId.ToString(CultureInfo.InvariantCulture);
        }

        private static void LogDebugAction(string message)
        {
            _lastDebugAction = LogPrefix + message;
            ModuleLog.ShipSystems.LogInfo(_lastDebugAction);
        }

        private static string LogDebugResult(string message)
        {
            LogDebugAction(message);
            return message;
        }
    }
}
