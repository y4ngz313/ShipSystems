using System;
using UnityEngine;
using UnityEngine.AI;
using Y4NGZCompany.Bootstrap;

namespace Y4NGZCompany.ShipSystems.Power
{
    internal sealed class BatterySabotagePosition
    {
        internal readonly struct ProbeStats
        {
            internal readonly int ProbesCast;
            internal readonly int FloorHitsAcceptedByNormal;
            internal readonly int NavMeshSampleMisses;
            internal readonly int StoreyRejects;
            internal readonly int ReachRejects;
            internal readonly int CandidatesKept;
            internal readonly int RejectedInsideShip;
            internal readonly Vector3 Outward;

            internal ProbeStats(int probesCast, int floorHitsAcceptedByNormal, int navMeshSampleMisses,
                int storeyRejects, int reachRejects, int candidatesKept, int rejectedInsideShip, Vector3 outward)
            {
                ProbesCast = probesCast;
                FloorHitsAcceptedByNormal = floorHitsAcceptedByNormal;
                NavMeshSampleMisses = navMeshSampleMisses;
                StoreyRejects = storeyRejects;
                ReachRejects = reachRejects;
                CandidatesKept = candidatesKept;
                RejectedInsideShip = rejectedInsideShip;
                Outward = outward;
            }
        }

        internal const int ProbesPerFrame = 6;
        private RaycastHit[] _floorHits = new RaycastHit[32];
        private Vector3[] _candidates = new Vector3[32];
        private Transform _battery;
        private Transform _loggedBattery;
        private Vector3 _lastLoggedStand;
        private Vector3 _socket;
        private Vector3 _outward;
        private Vector3 _frontTarget;
        private Bounds _room;
        private float _frontDistance;
        private int _mask;
        private int _probe;
        private int _candidateCount;
        private int _probesCast;
        private int _floorHitsAcceptedByNormal;
        private int _navMeshSampleMisses;
        private int _storeyRejects;
        private int _reachRejects;

        internal bool Pending { get; private set; }
        internal bool Found { get; private set; }
        internal Vector3 Stand { get; private set; }
        internal ProbeStats Stats { get; private set; }

        internal void Reset()
        {
            Pending = false;
            Found = false;
            Stats = default;
        }

        internal void Begin(Transform battery, Vector3 socket, Vector3 fallbackOutward, float socketToBayFront,
            bool hasRoomBounds, Bounds room)
        {
            Reset();
            Stand = socket - Vector3.up * 1.1f;
            if (!hasRoomBounds)
                return;
            _battery = battery;
            _socket = socket;
            _room = room;
            _outward = BatteryExteriorPlacement.OutwardDirection(room, socket, fallbackOutward);
            _frontDistance = BatteryExteriorPlacement.FrontStandDistance(room, socket, _outward, socketToBayFront);
            _frontTarget = socket + _outward * _frontDistance;
            _candidateCount = _probesCast = _floorHitsAcceptedByNormal = _navMeshSampleMisses = _storeyRejects = _reachRejects = 0;
            _mask = StartOfRound.Instance != null ? StartOfRound.Instance.collidersAndRoomMaskAndDefault : Physics.DefaultRaycastLayers;
            _probe = -1;
            Pending = true;
        }

        // Keep the original front-first, then two rings of eight probe order. Nothing is
        // published until all probes finish, and even a full-buffer retry consumes the budget.
        internal void Advance(int probeBudget = ProbesPerFrame)
        {
            if (!Pending) return;
            int casts = 0;
            while (Pending && _probe < 16 && casts < probeBudget)
            {
                Vector3 origin = _probe < 0
                    ? _frontTarget
                    : _socket + Quaternion.Euler(0f, (_probe % 8) * 45f, 0f) * _outward * (.8f + (_probe / 8) * .6f);
                origin += Vector3.up * .25f;
                casts++;
                _probesCast++;
                int hitCount = Physics.RaycastNonAlloc(origin, Vector3.down, _floorHits, 3f, _mask, QueryTriggerInteraction.Ignore);
                if (hitCount == _floorHits.Length)
                {
                    Array.Resize(ref _floorHits, _floorHits.Length * 2);
                    continue;
                }
                _probe++;
                for (int i = 0; i < hitCount; i++)
                {
                    RaycastHit floor = _floorHits[i];
                    if (floor.normal.y < .65f) continue;
                    _floorHitsAcceptedByNormal++;
                    if (floor.transform.IsChildOf(_battery)) continue;
                    if (!NavMesh.SamplePosition(floor.point, out var nav, .6f, NavMesh.AllAreas))
                    {
                        _navMeshSampleMisses++;
                        continue;
                    }
                    if (Mathf.Abs(nav.position.y - floor.point.y) > .35f)
                    {
                        _storeyRejects++;
                        continue;
                    }
                    if (Vector3.Distance(nav.position + Vector3.up * 1.35f, _socket) > 2.4f)
                    {
                        _reachRejects++;
                        continue;
                    }
                    if (_candidateCount == _candidates.Length)
                        Array.Resize(ref _candidates, _candidates.Length * 2);
                    _candidates[_candidateCount++] = nav.position;
                }
            }

            Stats = new ProbeStats(_probesCast, _floorHitsAcceptedByNormal, _navMeshSampleMisses,
                _storeyRejects, _reachRejects, _candidateCount, 0, _outward);
            if (!Pending || _probe < 16)
                return;
            Pending = false;
            Found = BatteryExteriorPlacement.TryChooseStand(_candidates, _candidateCount, _room, _frontTarget,
                out Vector3 stand, out int rejectedInsideShip);
            Stand = stand;
            Stats = new ProbeStats(_probesCast, _floorHitsAcceptedByNormal, _navMeshSampleMisses,
                _storeyRejects, _reachRejects, _candidateCount, rejectedInsideShip, _outward);
            if (Found && (_loggedBattery != _battery || (stand - _lastLoggedStand).sqrMagnitude > .25f * .25f))
            {
                _loggedBattery = _battery;
                _lastLoggedStand = stand;
                float fromFront = Mathf.Sqrt(BatteryExteriorPlacement.HorizontalDistanceSquared(stand, _frontTarget));
                ShipSystemsBootstrap.Log?.LogInfo(
                    $"[LGUShipSystems.BatterySabotage] Sabotage stand chosen: stand={stand}, insideShipRoom={BatteryExteriorPlacement.IsInsideShipRoom(_room, stand)}, outward={_outward}, candidates={_candidateCount}, rejectedInsideShip={rejectedInsideShip}, front={_frontDistance:0.000}, fromFront={fromFront:0.000}.");
            }
        }
    }
}
