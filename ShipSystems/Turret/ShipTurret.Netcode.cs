using System;
using System.Collections.Generic;
using System.Globalization;
using GameNetcodeStuff;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;
using Y4NGZCompany.Bootstrap;
using Y4NGZCompany.ShipSystems.Layout;
using Y4NGZCore.Diagnostics;
using Y4NGZCore.Modules.Environment;
using Y4NGZCore.Modules.Net;

namespace Y4NGZCompany.ShipSystems.Turret
{
    internal static partial class ShipTurret
    {
        // Wire (all ReliableSequenced, protocol revision 13): OperatorRequest, Aim and ShotRequest client->host; State,
        // AimState and ShotResult host->client(s). Each payload's layout and validation live in TurretWire.
        internal const string MsgOperatorRequest = "Y4NGZShipSystems.TurretOperatorRequest";
        internal const string MsgAim = "Y4NGZShipSystems.TurretAim";
        internal const string MsgShotRequest = "Y4NGZShipSystems.TurretShotRequest";
        internal const string MsgState = "Y4NGZShipSystems.TurretState";
        internal const string MsgAimState = "Y4NGZShipSystems.TurretAimState";
        internal const string MsgShotResult = "Y4NGZShipSystems.TurretShotResult";

        private const int TurretHitId = 4107;
        private const float ShotResultLogDelaySeconds = 0.5f;
        private const float ShotSummaryLogIntervalSeconds = 2f;
        private const string LogPrefix = "[ShipSystems.Turret] ";
        // The blast's line of sight starts this far off the struck surface.
        private const float BlastLineOfSightLiftMetres = 0.15f;
        // The most enemies one blast damages (each once).
        private const int BlastEnemyCapacity = 16;
        // The most shells in flight on one peer. Two guns at the 1 s minimum cooldown keep at most ten up over
        // the 4 s fuse.
        private const int ShellCapacity = 12;

        private static readonly RaycastHit[] ShotHits = new RaycastHit[48];
        private static readonly RaycastHit[] ShotSphereHits = new RaycastHit[96];
        private static readonly Collider[] ShotOverlaps = new Collider[32];
        // The host blast's enemy pass: the colliders in its radius, a line-of-sight ray's hits, and the
        // enemies found with each one's nearest hitbox and its distance.
        private static readonly Collider[] BlastOverlaps = new Collider[256];
        private static readonly RaycastHit[] BlastSightHits = new RaycastHit[32];
        private static readonly EnemyAI[] BlastEnemies = new EnemyAI[BlastEnemyCapacity];
        private static readonly Collider[] BlastEnemyColliders = new Collider[BlastEnemyCapacity];
        private static readonly float[] BlastEnemyDistances = new float[BlastEnemyCapacity];
        private static readonly ITurretMuzzle HostMuzzle = new PivotMuzzle();
        // This peer's shells in flight, ticked from Tick.
        private static readonly ShellFlight[] Shells = new ShellFlight[ShellCapacity];

        // Host shot log: the enemies the last blast hit, whose result lines are due at
        // _shotResultLogAt, and the throttled summary of shells that hit no enemy.
        private static readonly EnemyAI[] ShotResultEnemies = new EnemyAI[BlastEnemyCapacity];
        private static int _shotResultEnemyCount;
        private static float _shotResultLogAt;
        private static float _nextShotSummaryLogAt;
        private static int _shotsBurstSinceSummary;
        private static int _shotsNoneSinceSummary;

        /// <summary>The turret's six handlers, appended to <c>ShipCommandController</c>'s latch.</summary>
        internal static readonly NamedMessageHandler[] NetworkHandlers =
        {
            new NamedMessageHandler(MsgOperatorRequest, OnReceiveOperatorRequest),
            new NamedMessageHandler(MsgAim, OnReceiveAim),
            new NamedMessageHandler(MsgShotRequest, OnReceiveShotRequest),
            new NamedMessageHandler(MsgState, OnReceiveState),
            new NamedMessageHandler(MsgAimState, OnReceiveAimState),
            new NamedMessageHandler(MsgShotResult, OnReceiveShotResult),
        };

        /// <summary>Host: the late-join snapshot, sent right after the refit state reply.</summary>
        internal static void SendStateTo(ulong clientId)
        {
            if (!NetworkRole.IsListeningServer())
                return;
            SendState(clientId, NoOperator);
        }

        internal static bool TryClaimOperator()
        {
            if (!IsUnlocked || !IsSpawned || !HasLiveConsole() || !LocalPlayerAlive())
                return false;

            ulong local = LocalClientId();
            if (local == NoOperator || (_operator != NoOperator && _operator != local))
                return false;

            if (NetworkRole.IsListeningServer())
            {
                // Set first: the host decides its own claim synchronously and answers it here.
                _localClaimIntent = true;
                _pendingClaims++;
                HostClaim(local, _localSide);
                return true;
            }
            if (!SendOperatorRequest(TurretOperatorOp.Claim, _localSide))
                return false;
            _localClaimIntent = true;
            _pendingClaims++;
            return true;
        }

        /// <summary>
        /// Gives the turret back, or cancels a claim still awaiting the host: claim and release
        /// travel in order on one ReliableSequenced channel, so the host accepts, then releases.
        /// </summary>
        internal static void ReleaseOperator()
        {
            bool hadIntent = _localClaimIntent;
            _localClaimIntent = false;
            if (!LocalIsOperator && !hadIntent)
                return;

            for (int i = 0; i < Guns.Length; i++)
            {
                Guns[i].LocalAimDirty = false;
                ReleaseView(Guns[i]);
            }
            SendRelease();
        }

        private static void SendRelease()
        {
            if (NetworkRole.IsListeningServer())
                HostRelease(LocalClientId());
            else
                SendOperatorRequest(TurretOperatorOp.Release, TurretSide.Port);
        }

        /// <summary>Fires the selected gun: the host decides; false while it cannot fire or a shot is still pending.</summary>
        internal static bool RequestShot()
        {
            float now = Time.realtimeSinceStartup;
            TurretSide side = _localSide;
            TurretGun gun = Guns[(int)side];
            if (!LocalOperating || !IsAvailable || !gun.IsSpawned || gun.CooldownRemaining > 0f || now < gun.ShotPendingUntil)
                return false;

            // Set first: the host resolves its own shot synchronously and clears it.
            gun.ShotPendingUntil = now + ShotPendingSeconds;
            if (NetworkRole.IsListeningServer())
            {
                HostShoot(LocalClientId(), side, gun.LocalYaw, gun.LocalPitch);
                return true;
            }

            var request = new TurretShotRequestWire(side, gun.LocalYaw, gun.LocalPitch);
            using (var writer = new FastBufferWriter(TurretWire.ShotRequestBytes, Allocator.Temp))
            {
                var wire = new NgoWireWriter(writer);
                TurretWire.Write(ref wire, in request);
                if (SendToServer(MsgShotRequest, writer))
                    return true;
            }
            gun.ShotPendingUntil = 0f;
            return false;
        }

        private static void SendAim(TurretSide side, float yaw, float pitch)
        {
            if (NetworkRole.IsListeningServer())
            {
                HostAim(LocalClientId(), side, yaw, pitch);
                return;
            }

            var aim = new TurretAimWire(side, yaw, pitch);
            using (var writer = new FastBufferWriter(TurretWire.AimBytes, Allocator.Temp))
            {
                var wire = new NgoWireWriter(writer);
                TurretWire.Write(ref wire, in aim);
                SendToServer(MsgAim, writer);
            }
        }

        /// <summary>The local claimant's gun choice; the host answers with a <c>TurretState</c> when it changes.</summary>
        private static bool SendSelect(TurretSide side)
        {
            if (!NetworkRole.IsListeningServer())
                return SendOperatorRequest(TurretOperatorOp.Select, side);

            HostSelect(LocalClientId(), side);
            return true;
        }

        private static bool SendOperatorRequest(TurretOperatorOp op, TurretSide side)
        {
            var request = new TurretOperatorRequestWire(op, side);
            using (var writer = new FastBufferWriter(TurretWire.OperatorRequestBytes, Allocator.Temp))
            {
                var wire = new NgoWireWriter(writer);
                TurretWire.Write(ref wire, in request);
                return SendToServer(MsgOperatorRequest, writer);
            }
        }

        // ---- Host ----

        private static void HostClaim(ulong sender, TurretSide side)
        {
            TurretShipFacts ship = BuildShipFacts();
            TurretSenderFacts who = BuildSenderFacts(FindPlayerByClientId(sender));
            TurretClaimReason reason = Authority.TryClaim(sender, in ship, in who, ShipTurretConfig.ConsoleReachMetres, side);
            if (reason == TurretClaimReason.Accepted)
            {
                ModuleLog.ShipSystems.LogInfo($"{LogPrefix}Client {sender} operates the turret ({TurretSides.Tag(side)}).");
                PublishState(sender);
                return;
            }

            LogVerbose($"Claim by client {sender} refused: {reason}.");
            ReplyState(sender);
        }

        private static void HostRelease(ulong sender)
        {
            if (!Authority.TryRelease(sender))
                return;
            ModuleLog.ShipSystems.LogInfo($"{LogPrefix}Client {sender} released the turret.");
            PublishState(NoOperator);
        }

        /// <summary>Host lifecycle: the operator left, died or walked away, the ship returned to orbit, or the turret despawned.</summary>
        private static void HostForceRelease()
        {
            ulong released = Authority.OperatorClientId;
            if (!Authority.ForceRelease())
                return;
            ModuleLog.ShipSystems.LogInfo($"{LogPrefix}Client {released} lost the turret.");
            PublishState(NoOperator);
        }

        private static void HostAim(ulong sender, TurretSide side, float yaw, float pitch)
        {
            if (Authority.TryApplyAim(sender, side, yaw, pitch))
                Guns[(int)side].HostAimDirty = true;
        }

        /// <summary>The operator switches guns; every peer hears the new selection in a <c>TurretState</c>.</summary>
        private static void HostSelect(ulong sender, TurretSide side)
        {
            TurretSide before = Authority.SelectedSide;
            if (!Authority.TrySelect(sender, side) || Authority.SelectedSide == before)
                return;
            LogVerbose($"Client {sender} selected {TurretSides.Tag(side)}.");
            PublishState(NoOperator);
        }

        private static void HostShoot(ulong sender, TurretSide side, float yawHint, float pitchHint)
        {
            PlayerControllerB shooter = FindPlayerByClientId(sender);
            TurretShipFacts ship = BuildShipFacts();
            TurretSenderFacts who = BuildSenderFacts(shooter);
            var settings = new TurretSettings
            {
                CooldownSeconds = ShipTurretConfig.ShotCooldownSeconds,
                ReachMetres = ShipTurretConfig.ConsoleReachMetres,
            };
            float now = Time.realtimeSinceStartup;
            float yawBefore = Authority.Yaw(side);
            float pitchBefore = Authority.Pitch(side);

            TurretShotOutcome outcome = Authority.TryShoot(sender, side, yawHint, pitchHint, in ship, in who, settings, now, HostMuzzle);
            if (Authority.Yaw(side) != yawBefore || Authority.Pitch(side) != pitchBefore)
                Guns[(int)side].HostAimDirty = true;
            float cooldown = Authority.CooldownRemaining(side, now);

            if (outcome.Reason != ShipTurretShotReason.Accepted)
            {
                LogVerbose($"Shot by client {sender} from {TurretSides.Tag(side)} refused: {outcome.Reason}.");
                var refused = new TurretShotResultWire(sender, side, false, outcome.Reason, ShipTurretHitKind.None, Vector3.zero, Vector3.zero,
                    0d, 0f, Vector3.zero, Vector3.up, cooldown);
                if (sender == LocalClientId())
                    ApplyShotResult(in refused, null);
                else
                    SendShotResult(sender, in refused);
                return;
            }

            Vector3 origin = outcome.Origin;
            Vector3 direction = outcome.Direction;

            // Bundy noise bus. The host has just verified that the sender is the claimed operator,
            // alive and within Console Reach of a registered console anchor, so the shooter is
            // standing where the report says; it does not prove anyone is seated. The report carries
            // the operator's position, not the muzzle: the shot is how a listener learns where the
            // SHOOTER is.
            if (shooter != null)
            {
                Vector3 position = shooter.transform.position;
                EnvironmentalNoise.Report(
                    EnvironmentalNoiseKinds.ShipTurretFire, position.x, position.y, position.z, shooter.actualClientId);
            }

            // The shell flies on the host's physics at once; the result goes out now, so every peer's shell
            // leaves the muzzle with it, and the burst follows FlightSeconds later (TickShells).
            ShotImpact impact = SimulateShell(origin, direction, Physics.gravity);
            if (impact.Kind == ShipTurretHitKind.None)
                LogShotWithoutEnemy(now, burst: false, null, impact.FlightSeconds);

            var accepted = new TurretShotResultWire(sender, side, true, ShipTurretShotReason.Accepted, impact.Kind, origin, direction,
                ServerTimeNow(), impact.FlightSeconds, impact.Point, impact.Normal, cooldown);
            SendShotResult(null, in accepted);
            ApplyShotResult(in accepted, impact.Collider);
        }

        private static void HostTick(float now)
        {
            bool inShipPhase = InShipPhase();
            bool returnedToOrbit = inShipPhase && !_lastInShipPhase;
            _lastInShipPhase = inShipPhase;
            if (returnedToOrbit || OperatorGone())
                HostForceRelease();

            for (int i = 0; i < Guns.Length; i++)
            {
                TurretGun gun = Guns[i];
                if (!gun.HostAimDirty || now < gun.NextAimBroadcastAt)
                    continue;
                gun.HostAimDirty = false;
                gun.NextAimBroadcastAt = now + AimSendIntervalSeconds;
                BroadcastAimState(gun.Side);
            }

            if (_shotResultEnemyCount > 0 && now >= _shotResultLogAt)
                LogShotResult();
        }

        private static bool OperatorGone()
        {
            ulong operatorClientId = Authority.OperatorClientId;
            if (operatorClientId == NoOperator)
                return false;

            NetworkManager nm = NetworkManager.Singleton;
            if (nm == null || !nm.ConnectedClients.ContainsKey(operatorClientId))
                return true;
            TurretSenderFacts facts = BuildSenderFacts(FindPlayerByClientId(operatorClientId));
            return ShipTurretAuthority.ShouldRelease(in facts, ShipTurretConfig.ConsoleReachMetres);
        }

        private static TurretShipFacts BuildShipFacts()
        {
            ShipSystemsController controller = ShipSystemsController.Instance;
            return new TurretShipFacts
            {
                Level = _level,
                Spawned = IsSpawned,
                PowerOnline = ShipSystemsApi.IsShipPowerOnline(),
                Emergency = controller != null && controller.EmergencyProtocolActive,
                InShipPhase = InShipPhase(),
            };
        }

        private static TurretSenderFacts BuildSenderFacts(PlayerControllerB player)
        {
            PruneConsoles();
            var who = new TurretSenderFacts
            {
                Alive = IsAlive(player),
                HasConsole = Consoles.Count > 0,
                ConsoleDistance = float.PositiveInfinity,
            };
            if (player == null)
                return who;

            Vector3 position = player.transform.position;
            for (int i = 0; i < Consoles.Count; i++)
                who.ConsoleDistance = Math.Min(who.ConsoleDistance, Vector3.Distance(position, Consoles[i].position));
            return who;
        }

        /// <summary>
        /// The player a transport client id controls: vanilla's ClientPlayerList slot when that
        /// player carries the id, else a controlled player with that actualClientId. playerClientId
        /// is a slot index, never a transport id, so it is never matched.
        /// </summary>
        private static PlayerControllerB FindPlayerByClientId(ulong clientId)
        {
            StartOfRound round = StartOfRound.Instance;
            PlayerControllerB[] players = round != null ? round.allPlayerScripts : null;
            if (players == null)
                return null;

            if (round.ClientPlayerList != null
                && round.ClientPlayerList.TryGetValue(clientId, out int slot)
                && slot >= 0 && slot < players.Length)
            {
                PlayerControllerB mapped = players[slot];
                if (mapped != null && mapped.actualClientId == clientId)
                    return mapped;
            }

            for (int i = 0; i < players.Length; i++)
            {
                PlayerControllerB player = players[i];
                if (player != null && player.isPlayerControlled && player.actualClientId == clientId)
                    return player;
            }

            return null;
        }

        /// <summary>
        /// Host: where and when the shell from <paramref name="origin"/> along <paramref name="direction"/> first
        /// strikes. A live enemy touching the muzzle is struck at once. Otherwise the arc
        /// (<see cref="ShipTurretShell.PositionAt"/>) is swept step by step up to its lifetime
        /// (<see cref="ShipTurretShell.LifetimeSeconds"/>), each step by <see cref="TryStrikeSegment"/>; the first step that
        /// strikes ends the flight. A shell that strikes nothing ends at its lifetime without a burst (Kind None).
        /// </summary>
        private static ShotImpact SimulateShell(Vector3 origin, Vector3 direction, Vector3 gravity)
        {
            if (TryFindOverlapEnemy(origin, direction, out _, out Collider touchingCollider, out Vector3 touchPoint))
                return new ShotImpact(ShipTurretHitKind.Enemy, touchPoint, -direction, 0f, touchingCollider);

            Collider muzzleWorld = FindMuzzleInsideWorld(origin);
            float lifetime = ShipTurretShell.LifetimeSeconds(direction, gravity);
            Vector3 start = origin;
            for (int i = 0; ; i++)
            {
                float t0 = ShipTurretShell.StepTime(i, lifetime);
                if (t0 >= lifetime)
                    break;

                float t1 = ShipTurretShell.StepTime(i + 1, lifetime);
                Vector3 end = ShipTurretShell.PositionAt(origin, direction, gravity, t1);
                if (TryStrikeSegment(start, end, t0, t1, i == 0 ? muzzleWorld : null, out ShotImpact impact))
                    return impact;
                start = end;
            }

            Vector3 fuse = ShipTurretShell.PositionAt(origin, direction, gravity, lifetime);
            return new ShotImpact(ShipTurretHitKind.None, fuse, Vector3.up, lifetime, null);
        }

        /// <summary>
        /// Host: what the shell strikes on one step of its arc, <paramref name="start"/> (flight time
        /// <paramref name="t0"/>) to <paramref name="end"/> (<paramref name="t1"/>): a ray along the step
        /// finds the nearest world hit (triggers that are not live enemy hitboxes skipped, dead enemies' solids counted)
        /// and the nearest live enemy on the line; a <see cref="ShipTurretShotPolicy.EnemyShotRadius"/> sphere sweep adds
        /// only live enemy hitboxes, so a shell passing near the ground or a wall does not burst on it. A muzzle inside
        /// solid world (<paramref name="muzzleWorld"/>, first step only) is a world hit at distance 0, and
        /// <see cref="ShipTurretShotPolicy.Resolve"/> picks between them. The impact time is interpolated by the hit's
        /// distance along the step.
        /// </summary>
        private static bool TryStrikeSegment(Vector3 start, Vector3 end, float t0, float t1, Collider muzzleWorld, out ShotImpact impact)
        {
            impact = default;
            Vector3 segment = end - start;
            float length = segment.magnitude;
            bool moves = length > 1e-4f;
            Vector3 along = moves ? segment / length : Vector3.zero;
            Vector3 back = moves ? -along : Vector3.up;

            RaycastHit firstWorldHit = default;
            bool hasWorldHit = false;
            RaycastHit firstEnemyHit = default;
            EnemyAI firstEnemy = null;
            if (moves)
            {
                int rayCount = Physics.RaycastNonAlloc(start, along, ShotHits, length, ~0, QueryTriggerInteraction.Collide);
                ConsiderShotHits(ShotHits, rayCount, ref hasWorldHit, ref firstWorldHit, ref firstEnemyHit, ref firstEnemy, liveEnemiesOnly: false);

                int sphereCount = Physics.SphereCastNonAlloc(start, ShipTurretShotPolicy.EnemyShotRadius, along, ShotSphereHits, length, ~0, QueryTriggerInteraction.Collide);
                ConsiderShotHits(ShotSphereHits, sphereCount, ref hasWorldHit, ref firstWorldHit, ref firstEnemyHit, ref firstEnemy, liveEnemiesOnly: true);
            }

            // A muzzle inside solid world is the nearest world hit there can be (distance 0).
            bool worldHit = muzzleWorld != null || hasWorldHit;
            float worldDistance = muzzleWorld != null ? 0f : firstWorldHit.distance;
            ShipTurretHitKind kind = ShipTurretShotPolicy.Resolve(
                false, firstEnemy != null, firstEnemyHit.distance, worldHit, worldDistance);
            if (kind == ShipTurretHitKind.None)
                return false;

            if (kind == ShipTurretHitKind.World && muzzleWorld != null)
            {
                impact = new ShotImpact(kind, start, back, t0, muzzleWorld);
                return true;
            }

            RaycastHit hit = kind == ShipTurretHitKind.World ? firstWorldHit : firstEnemyHit;
            float fraction = moves ? Mathf.Clamp01(hit.distance / length) : 0f;
            // A sweep can report its contact without a point; the shell's own point at that distance stands in.
            Vector3 point = hit.point != Vector3.zero ? hit.point : start + along * hit.distance;
            Vector3 normal = hit.normal.sqrMagnitude > 0.001f ? hit.normal : back;
            impact = new ShotImpact(kind, point, normal, t0 + fraction * (t1 - t0), hit.collider);
            return true;
        }

        /// <summary>
        /// A solid (non-trigger) collider the muzzle sits in, within
        /// <see cref="ShipTurretShotPolicy.MuzzleInsideRadius"/>; null when none. The sweep's distance-0 entries are
        /// skipped, so this is how a barrel pushed into a wall still blocks. Solids merely beside the muzzle do not
        /// count; the ray catches solids ahead. The turret's own colliders, players and live enemies are skipped
        /// (TryFindOverlapEnemy owns enemies).
        /// </summary>
        private static Collider FindMuzzleInsideWorld(Vector3 origin)
        {
            Collider found = null;
            int count = Physics.OverlapSphereNonAlloc(origin, ShipTurretShotPolicy.MuzzleInsideRadius, ShotOverlaps, ~0, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < count; i++)
            {
                Collider collider = ShotOverlaps[i];
                ShotOverlaps[i] = null;
                if (found != null || collider == null || IsShotIgnored(collider))
                    continue;

                EnemyAI enemy = ResolveEnemyFromCollider(collider);
                if (enemy != null && !enemy.isEnemyDead)
                    continue;
                found = collider;
            }

            return found;
        }

        /// <summary>
        /// The nearest live enemy among <paramref name="hits"/> and, unless <paramref name="liveEnemiesOnly"/> (the sphere
        /// sweep), the nearest world hit.
        /// </summary>
        private static void ConsiderShotHits(
            RaycastHit[] hits,
            int count,
            ref bool hasWorldHit,
            ref RaycastHit firstWorldHit,
            ref RaycastHit firstEnemyHit,
            ref EnemyAI firstEnemy,
            bool liveEnemiesOnly)
        {
            if (hits == null || count <= 0)
                return;

            Array.Sort(hits, 0, count, RaycastHitDistanceComparer.Instance);
            for (int i = 0; i < count; i++)
            {
                RaycastHit hit = hits[i];
                hits[i] = default;
                Collider collider = hit.collider;
                if (collider == null) continue;
                // A sweep reports a collider that already overlaps its start at distance 0 with point
                // zero (vanilla ShotgunItem skips these too). TryFindOverlapEnemy owns enemies touching the muzzle,
                // FindMuzzleInsideWorld solids containing it.
                if (hit.distance <= 0f) continue;
                if (IsShotIgnored(collider)) continue;

                EnemyAI hitEnemy = ResolveEnemyFromCollider(collider);
                if (hitEnemy != null && !hitEnemy.isEnemyDead)
                {
                    if (firstEnemy == null || hit.distance < firstEnemyHit.distance)
                    {
                        firstEnemy = hitEnemy;
                        firstEnemyHit = hit;
                    }
                    continue;
                }

                // The sphere sweep reports live enemies only; the world comes from the ray alone.
                if (liveEnemiesOnly) continue;

                // A trigger counts only as a live enemy's hitbox. Any other trigger (reverb boxes, ship
                // bounds, scan nodes, interact volumes, a dead enemy's hitbox) never blocks a shot; vanilla occludes
                // with QueryTriggerInteraction.Ignore.
                if (collider.isTrigger) continue;

                if (!hasWorldHit || hit.distance < firstWorldHit.distance)
                {
                    hasWorldHit = true;
                    firstWorldHit = hit;
                }
            }
        }

        /// <summary>
        /// The nearest live enemy within <see cref="ShipTurretShotPolicy.EnemyShotRadius"/> of the muzzle
        /// whose nearest point is not behind it (<see cref="ShipTurretShotPolicy.IsOverlapAhead"/>). A ray never
        /// reports a collider that contains its origin and the sweep reports one without a point, so a giant
        /// engulfing the barrel is found only here. A collider that contains the muzzle has the muzzle as its
        /// nearest point.
        /// </summary>
        private static bool TryFindOverlapEnemy(Vector3 origin, Vector3 direction, out EnemyAI enemy, out Collider enemyCollider, out Vector3 point)
        {
            enemy = null;
            enemyCollider = null;
            point = origin;
            float bestDistanceSq = float.PositiveInfinity;

            int count = Physics.OverlapSphereNonAlloc(origin, ShipTurretShotPolicy.EnemyShotRadius, ShotOverlaps, ~0, QueryTriggerInteraction.Collide);
            for (int i = 0; i < count; i++)
            {
                Collider collider = ShotOverlaps[i];
                ShotOverlaps[i] = null;
                if (collider == null || IsShotIgnored(collider))
                    continue;

                EnemyAI candidate = ResolveEnemyFromCollider(collider);
                if (candidate == null || candidate.isEnemyDead)
                    continue;

                Vector3 closest = ClosestPointOn(collider, origin);
                Vector3 offset = closest - origin;
                if (!ShipTurretShotPolicy.IsOverlapAhead(Vector3.Dot(offset, direction)))
                    continue;

                float distanceSq = offset.sqrMagnitude;
                if (distanceSq < bestDistanceSq)
                {
                    bestDistanceSq = distanceSq;
                    enemy = candidate;
                    enemyCollider = collider;
                    point = closest;
                }
            }

            return enemy != null;
        }

        // Collider.ClosestPoint handles box, sphere, capsule and convex mesh colliders; any other shape uses its bounds.
        private static Vector3 ClosestPointOn(Collider collider, Vector3 position)
        {
            if (collider is BoxCollider || collider is SphereCollider || collider is CapsuleCollider
                || (collider is MeshCollider mesh && mesh.convex))
                return collider.ClosestPoint(position);
            return collider.bounds.ClosestPoint(position);
        }

        // Both guns' own colliders (everything under either mount) and players never stop a shot.
        private static bool IsShotIgnored(Collider collider)
        {
            Transform transform = collider.transform;
            for (int i = 0; i < Guns.Length; i++)
            {
                Transform mount = Guns[i].Mount;
                if (mount != null && transform.IsChildOf(mount))
                    return true;
            }

            return collider.GetComponentInParent<PlayerControllerB>() != null;
        }

        private static EnemyAI ResolveEnemyFromCollider(Collider collider)
        {
            if (collider == null)
                return null;

            EnemyAICollisionDetect detect = collider.GetComponent<EnemyAICollisionDetect>();
            if (detect == null)
                detect = collider.GetComponentInParent<EnemyAICollisionDetect>();
            if (detect != null && detect.mainScript != null)
                return detect.mainScript;

            return collider.GetComponentInParent<EnemyAI>();
        }

        /// <summary>
        /// Host: the blast's enemy damage, before every peer's vanilla explosion. Each live enemy with a hitbox
        /// within <see cref="ShipTurretBlast.RadiusMetres"/> of <paramref name="point"/> (the shot's enemy and ignore rules)
        /// counts once, at its nearest hitbox's distance; a solid between the burst, lifted off the struck surface along
        /// <paramref name="normal"/>, and that hitbox's centre blocks it (<see cref="IsBlastSightBlocked"/>).
        /// <see cref="ShipTurretBlast.EnemyDamage"/> decides the damage, dealt through <see cref="TryDamageEnemy"/>. Returns
        /// the enemies hit.
        /// </summary>
        private static int HostBlastEnemies(Vector3 point, Vector3 normal, float now)
        {
            int found = 0;
            int count = Physics.OverlapSphereNonAlloc(point, ShipTurretBlast.RadiusMetres, BlastOverlaps, ~0, QueryTriggerInteraction.Collide);
            for (int i = 0; i < count; i++)
            {
                Collider collider = BlastOverlaps[i];
                BlastOverlaps[i] = null;
                if (collider == null)
                    continue;
                EnemyAI enemy = ResolveEnemyFromCollider(collider);
                if (enemy == null || enemy.isEnemyDead || IsShotIgnored(collider))
                    continue;

                int slot = -1;
                for (int j = 0; j < found; j++)
                {
                    if (ReferenceEquals(BlastEnemies[j], enemy))
                    {
                        slot = j;
                        break;
                    }
                }
                if (slot < 0)
                {
                    if (found == BlastEnemies.Length)
                        continue;
                    slot = found++;
                    BlastEnemies[slot] = enemy;
                    BlastEnemyDistances[slot] = float.PositiveInfinity;
                }

                float distance = Vector3.Distance(point, collider.bounds.ClosestPoint(point));
                if (distance < BlastEnemyDistances[slot])
                {
                    BlastEnemyDistances[slot] = distance;
                    BlastEnemyColliders[slot] = collider;
                }
            }

            // The previous blast's result lines go out before this one's hit lines.
            if (_shotResultEnemyCount > 0)
                LogShotResult();

            Vector3 sightFrom = point + normal * BlastLineOfSightLiftMetres;
            int hits = 0;
            for (int i = 0; i < found; i++)
            {
                EnemyAI enemy = BlastEnemies[i];
                Collider nearest = BlastEnemyColliders[i];
                float distance = BlastEnemyDistances[i];
                BlastEnemies[i] = null;
                BlastEnemyColliders[i] = null;
                if (enemy == null || nearest == null)
                    continue;

                bool blocked = IsBlastSightBlocked(sightFrom, nearest.bounds.center, enemy.transform);
                int damage = ShipTurretBlast.EnemyDamage(distance, blocked);
                if (damage <= 0)
                    continue;

                Vector3 away = enemy.transform.position - point;
                Vector3 direction = away.sqrMagnitude > 1e-6f ? away.normalized : -normal;
                if (TryDamageEnemy(enemy, damage, direction, distance, now))
                    hits++;
            }

            return hits;
        }

        /// <summary>
        /// A solid on <c>StartOfRound.collidersAndRoomMaskAndDefault</c> (triggers ignored) between
        /// <paramref name="from"/> and <paramref name="to"/>. The turret's own colliders and players
        /// (<see cref="IsShotIgnored"/>) never block, nor do the target enemy's own colliders (under
        /// <paramref name="enemyRoot"/>), which the line ends inside.
        /// </summary>
        private static bool IsBlastSightBlocked(Vector3 from, Vector3 to, Transform enemyRoot)
        {
            StartOfRound round = StartOfRound.Instance;
            Vector3 offset = to - from;
            float distance = offset.magnitude;
            if (round == null || distance < 1e-4f)
                return false;

            int count = Physics.RaycastNonAlloc(from, offset / distance, BlastSightHits, distance, round.collidersAndRoomMaskAndDefault, QueryTriggerInteraction.Ignore);
            bool blocked = false;
            for (int i = 0; i < count; i++)
            {
                Collider collider = BlastSightHits[i].collider;
                BlastSightHits[i] = default;
                if (blocked || collider == null || IsShotIgnored(collider) || collider.transform.IsChildOf(enemyRoot))
                    continue;
                blocked = true;
            }

            return blocked;
        }

        /// <summary>
        /// Host: one networked hit through vanilla's <c>HitEnemyOnLocalClient</c>, the only damage entry; one per
        /// enemy a blast reaches, for its <paramref name="damage"/>. From the host playerWhoHit stays null:
        /// <c>HitEnemyServerRpc</c> then makes every peer run <c>HitEnemy</c> once, the enemy's owner included, and the owner
        /// applies the kill (ForestGiantAI kills only when <c>IsOwner</c>). A non-null remote operator would hit twice here
        /// and never on the operator's client; a host-local <c>HitEnemy</c> never reaches an owner on another client.
        /// </summary>
        private static bool TryDamageEnemy(EnemyAI enemy, int damage, Vector3 direction, float distance, float now)
        {
            if (enemy == null || enemy.isEnemyDead) return false;

            int hpBefore = enemy.enemyHP;
            try
            {
                enemy.HitEnemyOnLocalClient(damage, direction, null, playHitSFX: true, hitID: TurretHitId);
            }
            catch (Exception ex)
            {
                ModuleLog.ShipSystems.LogWarning($"{LogPrefix}Enemy damage failed on {DescribeEnemy(enemy)}: {ex.Message}");
                return false;
            }

            LogShotHitEnemy(enemy, hpBefore, damage, distance, now);
            return true;
        }

        /// <summary>Host: one line per enemy a blast hits; the result lines follow <see cref="ShotResultLogDelaySeconds"/> later from <see cref="HostTick"/>.</summary>
        private static void LogShotHitEnemy(EnemyAI enemy, int hpBefore, int damage, float distance, float now)
        {
            NetworkObject netObject = enemy.NetworkObject;
            string owner = netObject != null ? netObject.OwnerClientId.ToString(CultureInfo.InvariantCulture) : "?";
            bool canDie = enemy.enemyType != null && enemy.enemyType.canDie;
            ModuleLog.ShipSystems.LogInfo(
                $"{LogPrefix}Blast hit enemy={DescribeEnemy(enemy)} hpBefore={hpBefore} damage={damage} dist={FormatMetres(distance)}"
                + $" path=HitEnemyOnLocalClient owner={owner} canDie={canDie}");
            if (_shotResultEnemyCount < ShotResultEnemies.Length)
                ShotResultEnemies[_shotResultEnemyCount++] = enemy;
            _shotResultLogAt = now + ShotResultLogDelaySeconds;
        }

        /// <summary>Host: each enemy the last blast hit, once the hits' RPCs had time to land; nothing for one destroyed meanwhile.</summary>
        private static void LogShotResult()
        {
            for (int i = 0; i < _shotResultEnemyCount; i++)
            {
                EnemyAI enemy = ShotResultEnemies[i];
                ShotResultEnemies[i] = null;
                if (enemy == null)
                    continue;
                ModuleLog.ShipSystems.LogInfo($"{LogPrefix}Shot result enemy={DescribeEnemy(enemy)} hpAfter={enemy.enemyHP} dead={enemy.isEnemyDead}");
            }

            _shotResultEnemyCount = 0;
        }

        /// <summary>
        /// Host: shells that hit no enemy (a <paramref name="burst"/> that reached none, or the fuse), summed into one line at
        /// most every <see cref="ShotSummaryLogIntervalSeconds"/>.
        /// </summary>
        private static void LogShotWithoutEnemy(float now, bool burst, Collider struck, float flightSeconds)
        {
            if (burst)
                _shotsBurstSinceSummary++;
            else
                _shotsNoneSinceSummary++;
            if (now < _nextShotSummaryLogAt)
                return;

            _nextShotSummaryLogAt = now + ShotSummaryLogIntervalSeconds;
            string flight = flightSeconds.ToString("0.00", CultureInfo.InvariantCulture);
            string last = burst
                ? $"burst collider={(struck != null ? struck.name : "?")} flight={flight}s"
                : $"no impact before the fuse ({flight} s)";
            ModuleLog.ShipSystems.LogInfo(
                $"{LogPrefix}Shells without an enemy hit: burst={_shotsBurstSinceSummary} none={_shotsNoneSinceSummary}; last {last}");
            _shotsBurstSinceSummary = 0;
            _shotsNoneSinceSummary = 0;
        }

        // "<enemyName>#<NetworkObjectId>", the shot log's enemy key.
        private static string DescribeEnemy(EnemyAI enemy)
        {
            string name = enemy.enemyType != null ? enemy.enemyType.enemyName : enemy.name;
            NetworkObject netObject = enemy.NetworkObject;
            return netObject != null
                ? name + "#" + netObject.NetworkObjectId.ToString(CultureInfo.InvariantCulture)
                : name + "#?";
        }

        private static string FormatMetres(float metres)
        {
            return metres.ToString("0.00", CultureInfo.InvariantCulture);
        }

        // ---- Mirror (every peer; the host calls these directly for its own state) ----

        /// <summary>Host: sends the state to everyone and applies it here.</summary>
        private static void PublishState(ulong replyTo)
        {
            SendState(null, replyTo);
            ApplyHostState(replyTo);
        }

        /// <summary>Host: answers one claimant without changing anything.</summary>
        private static void ReplyState(ulong claimant)
        {
            if (claimant == LocalClientId())
                ApplyHostState(claimant);
            else
                SendState(claimant, claimant);
        }

        private static void ApplyHostState(ulong replyTo)
        {
            TurretStateWire state = HostState(replyTo, Time.realtimeSinceStartup);
            ApplyState(in state);
        }

        /// <summary>Host: the authoritative state as one <c>TurretState</c> answering <paramref name="replyTo"/>.</summary>
        private static TurretStateWire HostState(ulong replyTo, float now)
        {
            TurretGunWire port = HostGunState(TurretSide.Port, now);
            TurretGunWire starboard = HostGunState(TurretSide.Starboard, now);
            return new TurretStateWire(Authority.OperatorClientId, Authority.SelectedSide, in port, in starboard, replyTo);
        }

        private static TurretGunWire HostGunState(TurretSide side, float now)
        {
            return new TurretGunWire(Authority.Yaw(side), Authority.Pitch(side), Authority.CooldownRemaining(side, now));
        }

        private static void ApplyState(in TurretStateWire received)
        {
            TurretStateWire state = TurretPeerRules.Mirror(MountedLayout, in received);
            ulong local = LocalClientId();
            bool answersLocal = state.ReplyTo != NoOperator && state.ReplyTo == local;
            if (answersLocal && _pendingClaims > 0)
                _pendingClaims--;
            bool wasLocal = LocalIsOperator;
            bool wasOperating = LocalOperating;
            ulong previous = _operator;

            _operator = state.OperatorClientId;
            // The host's selection, for every other peer's display; never this peer's own _localSide.
            _hostSide = state.SelectedSide;
            // The first state after a join or reset snaps both models; later ones ease.
            bool snap = !_hasState;
            _hasState = true;
            ApplyGunState(Guns[(int)TurretSide.Port], in state.Port, snap);
            ApplyGunState(Guns[(int)TurretSide.Starboard], in state.Starboard, snap);

            bool isLocal = LocalIsOperator;
            // A refusal, a release or a force release ends this peer's claim, unless a newer
            // claim is still awaiting its answer.
            if (!isLocal && (wasLocal || answersLocal) && _pendingClaims == 0)
                _localClaimIntent = false;

            bool operating = LocalOperating;
            if (operating && !wasOperating)
            {
                // Both predictions continue from the host's aim; only the selected gun renders.
                for (int i = 0; i < Guns.Length; i++)
                {
                    TurretGun gun = Guns[i];
                    gun.LocalYaw = gun.TargetYaw;
                    gun.LocalPitch = gun.TargetPitch;
                    gun.LocalAimDirty = false;
                }

                EnsureView(Guns[(int)_localSide]);
            }
            else if (!operating && wasOperating)
            {
                for (int i = 0; i < Guns.Length; i++)
                {
                    Guns[i].LocalAimDirty = false;
                    ReleaseView(Guns[i]);
                }
            }

            if (previous != state.OperatorClientId || answersLocal)
                ShipTurretApi.RaiseOperatorChanged(state.OperatorClientId);
            // A late acceptance of a claim this peer cancelled goes straight back. Checked after
            // the event, so a subscriber that claims again keeps the turret, and the host's own
            // release (re-entering here) is raised after this change. The host ignores a release
            // from a non-operator, so a repeat is harmless.
            if (LocalIsOperator && !_localClaimIntent)
                SendRelease();
        }

        private static void ApplyGunState(TurretGun gun, in TurretGunWire state, bool snap)
        {
            gun.TargetYaw = state.Yaw;
            gun.TargetPitch = state.Pitch;
            gun.CooldownEndsAt = Time.realtimeSinceStartup + state.CooldownRemaining;
            if (!snap)
                return;
            gun.VisualYaw = state.Yaw;
            gun.VisualPitch = state.Pitch;
        }

        private static void ApplyAimState(in TurretAimStateWire received)
        {
            // The local operator keeps showing its own prediction for its gun (TickVisual); the target
            // still follows the host for Aim after a release or a gun switch.
            TurretAimStateWire aim = TurretPeerRules.Mirror(MountedLayout, in received);
            TurretGun gun = Guns[(int)aim.Side];
            gun.TargetYaw = aim.Yaw;
            gun.TargetPitch = aim.Pitch;
        }

        /// <summary>
        /// Every peer (the host directly): the gun's cooldown mirror and, for an accepted shot, the fire effects and its shell
        /// (<see cref="LaunchShell"/>). <paramref name="hostStruck"/> is the collider the host's shell struck, for the host
        /// log; null on clients.
        /// </summary>
        private static void ApplyShotResult(in TurretShotResultWire shot, Collider hostStruck)
        {
            TurretGun gun = Guns[(int)shot.Side];
            if (shot.Requester == LocalClientId())
                gun.ShotPendingUntil = 0f;
            gun.CooldownEndsAt = Time.realtimeSinceStartup + TurretPeerRules.Cooldown(shot.CooldownRemaining);

            if (shot.Accepted)
            {
                PlayFireAudio(gun);
                TriggerRecoil(gun);
                SpawnMuzzleEffects(shot.Origin, shot.Direction);
                LaunchShell(in shot, hostStruck);
            }

            ShipTurretApi.RaiseShotResolved(new ShotResult(shot.Accepted, shot.Reason, shot.HitKind, shot.BurstPoint, shot.Side));
        }

        // ---- Shells (every peer) ----

        /// <summary>
        /// Every peer: an accepted shot's shell. The host flies it from flight time 0; a client from the time it already flew
        /// on the host's clock (<see cref="ShipTurretShell.ElapsedOnArrival"/>), so each peer's burst lands when the host's
        /// does, give or take its clock estimate. Only the host runs the blast's enemy pass. Shells fly on the tick, so a peer
        /// whose guns are not built (its refit not applied yet, or a rebuild under way) gets one here
        /// (<see cref="EnsureShellTick"/>) and still bursts on time; with no ship root at all the shell is dropped, never
        /// parked to burst late.
        /// </summary>
        private static void LaunchShell(in TurretShotResultWire shot, Collider hostStruck)
        {
            if (!EnsureShellTick())
            {
                LogVerbose("Shell dropped: no ship root to fly it on.");
                return;
            }

            bool host = NetworkRole.IsListeningServer();
            float elapsed = host ? 0f : ShipTurretShell.ElapsedOnArrival(ServerTimeNow(), shot.LaunchServerTime, shot.FlightSeconds);
            float now = Time.time;
            int index = AcquireShellSlot();
            Shells[index] = new ShellFlight
            {
                Active = true,
                Origin = shot.Origin,
                Direction = shot.Direction,
                Gravity = Physics.gravity,
                LaunchedAt = now - elapsed,
                BurstAt = now + (shot.FlightSeconds - elapsed),
                Kind = shot.HitKind,
                BurstPoint = shot.BurstPoint,
                BurstNormal = shot.BurstNormal,
                HostBlast = host,
                HostStruck = host ? hostStruck : null,
                Streak = CreateShellStreak(),
            };
            UpdateShellStreak(in Shells[index], elapsed);
        }

        /// <summary>
        /// A free shell slot. When every slot flies (beyond <see cref="ShellCapacity"/>'s bound) the soonest-due shell ends
        /// now (bursting if it struck) and gives up its slot.
        /// </summary>
        private static int AcquireShellSlot()
        {
            int soonest = 0;
            for (int i = 0; i < Shells.Length; i++)
            {
                if (!Shells[i].Active)
                    return i;
                if (Shells[i].BurstAt < Shells[soonest].BurstAt)
                    soonest = i;
            }

            float early = Shells[soonest].BurstAt - Time.time;
            LogVerbose($"All {ShellCapacity} shell slots fly: the soonest-due shell (kind {Shells[soonest].Kind}) ends "
                + $"{early.ToString("0.00", CultureInfo.InvariantCulture)} s early.");
            FinishShell(soonest);
            return soonest;
        }

        /// <summary>
        /// Every peer, from <see cref="Tick"/> on <c>Time.time</c>: moves each shell's streak and ends each shell that is due
        /// (<see cref="FinishShell"/>). Back in orbit every shell is dropped without a burst: the guns fire only landed, so
        /// one still up there is stale.
        /// </summary>
        private static void TickShells(float now)
        {
            for (int i = 0; i < Shells.Length; i++)
            {
                if (!Shells[i].Active)
                    continue;
                if (InShipPhase())
                {
                    ClearShells();
                    return;
                }

                if (now >= Shells[i].BurstAt)
                    FinishShell(i);
                else
                    UpdateShellStreak(in Shells[i], now - Shells[i].LaunchedAt);
            }
        }

        /// <summary>Ends shell <paramref name="index"/>: its slot and streak go first, then a shell that struck bursts; a fuse-out ends silently.</summary>
        private static void FinishShell(int index)
        {
            ShellFlight shell = Shells[index];
            Shells[index] = default;
            DestroyShellStreak(shell.Streak);
            if (shell.Kind == ShipTurretHitKind.None)
                return;

            try
            {
                DetonateShell(in shell);
            }
            catch (Exception ex)
            {
                ModuleLog.ShipSystems.LogWarning($"{LogPrefix}Shell burst failed: {ex.Message}");
            }
        }

        /// <summary>Drops every shell on this peer without a burst: despawn, session reset, return to orbit.</summary>
        private static void ClearShells()
        {
            for (int i = 0; i < Shells.Length; i++)
            {
                DestroyShellStreak(Shells[i].Streak);
                Shells[i] = default;
            }
        }

        /// <summary>
        /// A shell's burst on this peer: on the host first the enemy pass (<see cref="HostBlastEnemies"/>), then on every peer
        /// vanilla's explosion (<see cref="SpawnVanillaExplosion"/>) and the burst dust. A failed enemy pass is logged and the
        /// explosion still runs, so the host's own player and the battery take the burst.
        /// </summary>
        private static void DetonateShell(in ShellFlight shell)
        {
            if (shell.HostBlast && NetworkRole.IsListeningServer())
            {
                float now = Time.realtimeSinceStartup;
                try
                {
                    if (HostBlastEnemies(shell.BurstPoint, shell.BurstNormal, now) == 0)
                        LogShotWithoutEnemy(now, burst: true, shell.HostStruck, shell.BurstAt - shell.LaunchedAt);
                }
                catch (Exception ex)
                {
                    ModuleLog.ShipSystems.LogWarning($"{LogPrefix}Shell enemy pass failed: {ex.Message}");
                }
            }

            SpawnVanillaExplosion(shell.BurstPoint);
            SpawnBurstDust(shell.BurstPoint, shell.BurstNormal);
        }

        /// <summary>
        /// Every peer: vanilla's explosion at the burst. It kills this peer's own player inside
        /// <see cref="ShipTurretBlast.PlayerKillRangeMetres"/> and deals <see cref="ShipTurretBlast.PlayerDamage"/> inside
        /// <see cref="ShipTurretBlast.PlayerDamageRangeMetres"/> (through vanilla, so armour mods see it), spawns the explosion
        /// prefab and shakes the camera, and on the host feeds the battery's explosion postfix. Vanilla's own enemy hit inside
        /// the call is suppressed (<see cref="ShipTurretBlastPatches"/>); its <c>HitFromExplosion</c> reactions stay. Skipped,
        /// with one verbose line naming what is missing, while the round's props container, the explosion prefab, the local
        /// player or the HUD is missing.
        /// </summary>
        private static void SpawnVanillaExplosion(Vector3 point)
        {
            RoundManager rounds = RoundManager.Instance;
            StartOfRound round = StartOfRound.Instance;
            GameNetworkManager game = GameNetworkManager.Instance;
            string missing = rounds == null || rounds.mapPropsContainer == null ? "round props container"
                : round == null || round.explosionPrefab == null ? "explosion prefab"
                : game == null || game.localPlayerController == null ? "local player"
                : HUDManager.Instance == null ? "HUD"
                : null;
            if (missing != null)
            {
                // Once per burst: each burst comes here once.
                LogVerbose($"Shell explosion skipped: no {missing}.");
                return;
            }

            ShipTurretBlast.SuppressVanillaEnemyHit = true;
            try
            {
                Landmine.SpawnExplosion(point, spawnExplosionEffect: true, killRange: ShipTurretBlast.PlayerKillRangeMetres,
                    damageRange: ShipTurretBlast.PlayerDamageRangeMetres, nonLethalDamage: ShipTurretBlast.PlayerDamage);
            }
            catch (Exception ex)
            {
                ModuleLog.ShipSystems.LogWarning($"{LogPrefix}Shell explosion failed: {ex.Message}");
            }
            finally
            {
                ShipTurretBlast.SuppressVanillaEnemyHit = false;
            }
        }

        /// <summary>The host's clock as this peer knows it (<c>NetworkManager.ServerTime</c>); 0 while not networked.</summary>
        private static double ServerTimeNow()
        {
            NetworkManager nm = NetworkManager.Singleton;
            return nm != null && nm.IsListening ? nm.ServerTime.Time : 0d;
        }

        // ---- Wire ----

        private static void SendState(ulong? target, ulong replyTo)
        {
            TurretStateWire state = HostState(replyTo, Time.realtimeSinceStartup);
            using (var writer = new FastBufferWriter(TurretWire.StateBytes, Allocator.Temp))
            {
                var wire = new NgoWireWriter(writer);
                TurretWire.Write(ref wire, in state);
                if (target.HasValue)
                    SendToClient(MsgState, target.Value, writer);
                else
                    SendToAll(MsgState, writer);
            }
        }

        private static void BroadcastAimState(TurretSide side)
        {
            var aim = new TurretAimStateWire(side, Authority.Yaw(side), Authority.Pitch(side));
            using (var writer = new FastBufferWriter(TurretWire.AimStateBytes, Allocator.Temp))
            {
                var wire = new NgoWireWriter(writer);
                TurretWire.Write(ref wire, in aim);
                SendToAll(MsgAimState, writer);
            }
            ApplyAimState(in aim);
        }

        private static void SendShotResult(ulong? target, in TurretShotResultWire shot)
        {
            using (var writer = new FastBufferWriter(TurretWire.ShotResultBytes, Allocator.Temp))
            {
                var wire = new NgoWireWriter(writer);
                TurretWire.Write(ref wire, in shot);
                if (target.HasValue)
                    SendToClient(MsgShotResult, target.Value, writer);
                else
                    SendToAll(MsgShotResult, writer);
            }
        }

        private static void OnReceiveOperatorRequest(ulong senderClientId, FastBufferReader reader)
        {
            if (!NetworkRole.IsListeningServer()) return;

            try
            {
                var wire = new NgoWireReader(reader);
                if (!TurretWire.TryRead(ref wire, out TurretOperatorRequestWire request))
                {
                    LogDropped("operator request", senderClientId);
                    return;
                }

                if (request.Op == TurretOperatorOp.Release)
                    HostRelease(senderClientId);
                else if (request.Op == TurretOperatorOp.Claim)
                    HostClaim(senderClientId, request.Side);
                else
                    HostSelect(senderClientId, request.Side);
            }
            catch (Exception ex)
            {
                ModuleLog.ShipSystems.LogWarning($"{LogPrefix}Malformed operator request from client {senderClientId}: {ex.Message}");
            }
        }

        private static void OnReceiveAim(ulong senderClientId, FastBufferReader reader)
        {
            if (!NetworkRole.IsListeningServer()) return;

            try
            {
                var wire = new NgoWireReader(reader);
                if (!TurretWire.TryRead(ref wire, out TurretAimWire aim))
                {
                    LogDropped("aim", senderClientId);
                    return;
                }

                HostAim(senderClientId, aim.Side, aim.Yaw, aim.Pitch);
            }
            catch (Exception ex)
            {
                ModuleLog.ShipSystems.LogWarning($"{LogPrefix}Malformed aim from client {senderClientId}: {ex.Message}");
            }
        }

        private static void OnReceiveShotRequest(ulong senderClientId, FastBufferReader reader)
        {
            if (!NetworkRole.IsListeningServer()) return;

            try
            {
                var wire = new NgoWireReader(reader);
                if (!TurretWire.TryRead(ref wire, out TurretShotRequestWire request))
                {
                    LogDropped("shot request", senderClientId);
                    return;
                }

                HostShoot(senderClientId, request.Side, request.YawHint, request.PitchHint);
            }
            catch (Exception ex)
            {
                ModuleLog.ShipSystems.LogWarning($"{LogPrefix}Malformed shot request from client {senderClientId}: {ex.Message}");
            }
        }

        private static void OnReceiveState(ulong senderClientId, FastBufferReader reader)
        {
            // The host applied its own state directly; its broadcast loops back and is ignored.
            if (NetworkRole.IsListeningServer() || !NamedMessages.IsServerMessage(senderClientId)) return;

            try
            {
                var wire = new NgoWireReader(reader);
                if (!TurretWire.TryRead(ref wire, out TurretStateWire state))
                {
                    LogDropped("turret state", senderClientId);
                    return;
                }

                ApplyState(in state);
            }
            catch (Exception ex)
            {
                ModuleLog.ShipSystems.LogWarning($"{LogPrefix}Malformed turret state from the host: {ex.Message}");
            }
        }

        private static void OnReceiveAimState(ulong senderClientId, FastBufferReader reader)
        {
            if (NetworkRole.IsListeningServer() || !NamedMessages.IsServerMessage(senderClientId)) return;

            try
            {
                var wire = new NgoWireReader(reader);
                if (!TurretWire.TryRead(ref wire, out TurretAimStateWire aim))
                {
                    LogDropped("turret aim", senderClientId);
                    return;
                }

                ApplyAimState(in aim);
            }
            catch (Exception ex)
            {
                ModuleLog.ShipSystems.LogWarning($"{LogPrefix}Malformed turret aim from the host: {ex.Message}");
            }
        }

        private static void OnReceiveShotResult(ulong senderClientId, FastBufferReader reader)
        {
            if (NetworkRole.IsListeningServer() || !NamedMessages.IsServerMessage(senderClientId)) return;

            try
            {
                var wire = new NgoWireReader(reader);
                if (!TurretWire.TryRead(ref wire, out TurretShotResultWire shot))
                {
                    LogDropped("shot result", senderClientId);
                    return;
                }

                ApplyShotResult(in shot, null);
            }
            catch (Exception ex)
            {
                ModuleLog.ShipSystems.LogWarning($"{LogPrefix}Malformed shot result from the host: {ex.Message}");
            }
        }

        // A payload TurretWire refuses (short, a side that names no gun, an unknown op, a field out of
        // range or not finite) is dropped before anything is indexed by it.
        private static void LogDropped(string message, ulong senderClientId)
        {
            ModuleLog.ShipSystems.LogWarning($"{LogPrefix}Dropped a malformed {message} from client {senderClientId}.");
        }

        private static void SendToAll(string messageName, FastBufferWriter writer)
        {
            NetworkManager nm = NetworkManager.Singleton;
            if (nm == null || !nm.IsListening || !nm.IsServer || nm.CustomMessagingManager == null) return;
            nm.CustomMessagingManager.SendNamedMessageToAll(messageName, writer, NetworkDelivery.ReliableSequenced);
        }

        private static void SendToClient(string messageName, ulong targetClientId, FastBufferWriter writer)
        {
            NetworkManager nm = NetworkManager.Singleton;
            if (nm == null || !nm.IsListening || !nm.IsServer || nm.CustomMessagingManager == null) return;
            nm.CustomMessagingManager.SendNamedMessage(messageName, targetClientId, writer, NetworkDelivery.ReliableSequenced);
        }

        private static bool SendToServer(string messageName, FastBufferWriter writer)
        {
            NetworkManager nm = NetworkManager.Singleton;
            if (nm == null || !nm.IsListening || nm.IsServer || !nm.IsConnectedClient || nm.CustomMessagingManager == null)
                return false;
            nm.CustomMessagingManager.SendNamedMessage(messageName, NetworkManager.ServerClientId, writer, NetworkDelivery.ReliableSequenced);
            return true;
        }

        private static void LogVerbose(string message)
        {
            if (ShipSystemsBootstrap.VerboseLogging != null && ShipSystemsBootstrap.VerboseLogging.Value)
                ModuleLog.ShipSystems.LogInfo(LogPrefix + message);
        }

        /// <summary>
        /// <see cref="TurretWire"/>'s writer over an NGO writer. A copy of the writer shares its buffer, so
        /// the caller sends the original after <see cref="TurretWire"/> wrote through this one.
        /// </summary>
        private struct NgoWireWriter : ITurretWireWriter
        {
            private FastBufferWriter _writer;

            public NgoWireWriter(FastBufferWriter writer)
            {
                _writer = writer;
            }

            public void WriteByte(byte value) => _writer.WriteValueSafe(value);

            public void WriteFloat(float value) => _writer.WriteValueSafe(value);

            public void WriteULong(ulong value) => _writer.WriteValueSafe(value);
        }

        /// <summary><see cref="TurretWire"/>'s reader over an NGO reader; a read past the payload is false.</summary>
        private struct NgoWireReader : ITurretWireReader
        {
            private FastBufferReader _reader;

            public NgoWireReader(FastBufferReader reader)
            {
                _reader = reader;
            }

            public bool TryReadByte(out byte value)
            {
                value = 0;
                if (!_reader.TryBeginRead(sizeof(byte)))
                    return false;
                _reader.ReadByte(out value);
                return true;
            }

            public bool TryReadFloat(out float value)
            {
                value = 0f;
                if (!_reader.TryBeginRead(sizeof(float)))
                    return false;
                _reader.ReadValue(out value);
                return true;
            }

            public bool TryReadULong(out ulong value)
            {
                value = 0UL;
                if (!_reader.TryBeginRead(sizeof(ulong)))
                    return false;
                _reader.ReadValue(out value);
                return true;
            }
        }

        /// <summary>What one host shell struck, where and when; Kind None is the fuse's end.</summary>
        private readonly struct ShotImpact
        {
            public readonly ShipTurretHitKind Kind;
            public readonly Vector3 Point;
            public readonly Vector3 Normal;
            public readonly float FlightSeconds;
            public readonly Collider Collider;

            public ShotImpact(ShipTurretHitKind kind, Vector3 point, Vector3 normal, float flightSeconds, Collider collider)
            {
                Kind = kind;
                Point = point;
                Normal = normal;
                FlightSeconds = flightSeconds;
                Collider = collider;
            }
        }

        /// <summary>One shell in flight on this peer, from its launch to its burst or its fuse.</summary>
        private struct ShellFlight
        {
            public bool Active;
            public Vector3 Origin;
            public Vector3 Direction;
            public Vector3 Gravity;
            // Local Time.time at flight time 0 and at the burst; a client's launch lies before its receipt.
            public float LaunchedAt;
            public float BurstAt;
            // None: the fuse ran out and nothing bursts.
            public ShipTurretHitKind Kind;
            public Vector3 BurstPoint;
            public Vector3 BurstNormal;
            // Host only: this peer runs the blast's enemy pass; the collider the shell struck, for the log.
            public bool HostBlast;
            public Collider HostStruck;
            public LineRenderer Streak;
        }

        /// <summary>
        /// The host's real muzzles: snaps the named gun's prefab pivots (on their rest pose, as <c>ApplyAim</c>) to the
        /// authoritative aim, then reads that gun's muzzle.
        /// </summary>
        private sealed class PivotMuzzle : ITurretMuzzle
        {
            public bool TryGetRay(TurretSide side, float yawDeg, float pitchDeg, out Vector3 origin, out Vector3 direction)
            {
                origin = default;
                direction = default;
                TurretGun gun = GunOrNull(side);
                if (gun == null || gun.YawPivot == null || gun.PitchPivot == null || gun.Muzzle == null)
                    return false;

                gun.YawPivot.localRotation = gun.YawRestRotation * Quaternion.Euler(0f, yawDeg, 0f);
                gun.PitchPivot.localRotation = gun.PitchRestRotation * Quaternion.Euler(-pitchDeg, 0f, 0f);
                origin = gun.Muzzle.position;
                direction = gun.Muzzle.forward;
                return true;
            }
        }

        private sealed class RaycastHitDistanceComparer : IComparer<RaycastHit>
        {
            internal static readonly RaycastHitDistanceComparer Instance = new RaycastHitDistanceComparer();
            public int Compare(RaycastHit a, RaycastHit b) => a.distance.CompareTo(b.distance);
        }
    }
}
