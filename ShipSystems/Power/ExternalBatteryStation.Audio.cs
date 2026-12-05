using UnityEngine;
using Y4NGZCompany.ShipSystems.Layout;
using Y4NGZCore.Diagnostics;
using Y4NGZCore.Modules.Net;

namespace Y4NGZCompany.ShipSystems.Power
{
    internal sealed partial class ExternalBatteryStation
    {
        private const float WorkingLoopBaseVolume = 0.08f;
        private const float BrokenLoopVolume = 0.08f;
        private const float SabotageAlarmVolume = 0.9f;
        // The host's alarm ends this long after the last accepted hit once no attacker is tracked.
        private const float SabotageAlarmQuietSeconds = 5f;
        // A client follows the host's stop; this only ends an alarm whose stop never arrived.
        private const float ClientAlarmBackstopSeconds = 30f;
        private static readonly AnimationCurve ShipCueRolloff = new AnimationCurve(
            new Keyframe(0f, 1f),
            new Keyframe(4f / 60f, 1f),
            new Keyframe(20f / 60f, 0.65f),
            new Keyframe(40f / 60f, 0.3f),
            new Keyframe(50f / 60f, 0.12f),
            new Keyframe(1f, 0f));
        private AudioSource _sabotageAlarmSource;
        private bool _sabotageAlarmRequested;
        private bool _sabotageAlarmStarted;
        private bool _sabotageAlarmBlocked;
        private string _sabotageAlarmReason;
        private float _sabotageAlarmLastHitAt;

        internal Transform AudioRoot => _root != null && _root.activeInHierarchy ? _root.transform : null;

        internal void StartSabotageAlarm(string reason)
        {
            if (_sabotageAlarmBlocked || _controller.BatteryBroken || !_controller.ShipPowerOnline ||
                !IsShipLandedForAlarm())
                return;

            // Every accepted hit restarts the expiry window, a hit on a ringing alarm too.
            _sabotageAlarmLastHitAt = Time.unscaledTime;
            if (_sabotageAlarmRequested)
                return;

            _sabotageAlarmRequested = true;
            _sabotageAlarmReason = reason;
            _controller.RequestBatteryAudioClips();
            TickSabotageAlarm();
        }

        internal void StopSabotageAlarm(string reason)
        {
            // The failure event can beat its power snapshot to a client. Latch the stop so
            // later hit feedback or a late clip load cannot restart this outage's alarm.
            _sabotageAlarmBlocked = true;
            _sabotageAlarmRequested = false;
            if (_sabotageAlarmSource != null)
                _sabotageAlarmSource.Stop();
            if (_sabotageAlarmStarted)
                ModuleLog.ShipSystems.LogInfo($"[LGUShipSystems.BatteryAudio] Alarm stop reason={reason}");
            _sabotageAlarmStarted = false;
            _sabotageAlarmReason = null;
        }

        /// <summary>
        /// Ends the alarm without the outage latch, so a later real hit can start it again.
        /// The host's stop reaches every client; a client's stop stays local.
        /// </summary>
        internal void EndSabotageAlarm(string reason)
        {
            if (!_sabotageAlarmRequested && !_sabotageAlarmStarted)
                return;

            _sabotageAlarmRequested = false;
            if (_sabotageAlarmSource != null)
                _sabotageAlarmSource.Stop();
            if (_sabotageAlarmStarted)
                ModuleLog.ShipSystems.LogInfo($"[LGUShipSystems.BatteryAudio] Alarm stop reason={reason}");
            _sabotageAlarmStarted = false;
            _sabotageAlarmReason = null;
            _controller.BroadcastBatteryAlarmStop();
        }

        internal void ResetBatteryAudio(string reason)
        {
            StopSabotageAlarm(reason);
            _sabotageAlarmBlocked = false;
            if (_workingLoopSource != null) _workingLoopSource.Stop();
            if (_brokenLoopSource != null) _brokenLoopSource.Stop();
            _workingLoopDuckUntil = 0f;
        }

        private void DisposeBatteryAudio()
        {
            // A visual rebuild must neither replay an interrupted alarm nor re-arm an outage.
            // An idle station can still accept its first hit after being rebuilt.
            if (_sabotageAlarmRequested || _sabotageAlarmStarted)
                StopSabotageAlarm("teardown");
            if (_workingLoopSource != null) _workingLoopSource.Stop();
            if (_brokenLoopSource != null) _brokenLoopSource.Stop();
            _sabotageAlarmSource = null;
        }

        private void TickSabotageAlarm()
        {
            if (!_sabotageAlarmRequested)
                return;
            if (_controller.BatteryBroken || !_controller.ShipPowerOnline)
            {
                StopSabotageAlarm(_controller.BatteryBroken ? "broken-state" : "power-offline");
                return;
            }
            // Departure and the expiry end a pending request as well as a ringing alarm.
            if (!IsShipLandedForAlarm())
            {
                EndSabotageAlarm("departure");
                return;
            }
            if (IsSabotageAlarmExpired(out string expiredReason))
            {
                EndSabotageAlarm(expiredReason);
                return;
            }
            if (_root == null || !_root.activeInHierarchy)
            {
                if (_sabotageAlarmStarted)
                    StopSabotageAlarm("root-unavailable");
                return;
            }

            // The loader only assigns the clip. Playback consults the live request after
            // every yield, never a callback captured before break/restore/reset/teardown.
            AudioClip clip = _controller.BatteryAlarmClip;
            if (_sabotageAlarmStarted || clip == null)
                return;

            PrepareAlarmAudio();
            _sabotageAlarmSource.clip = clip;
            _sabotageAlarmSource.Play();
            _sabotageAlarmStarted = true;
            ModuleLog.ShipSystems.LogInfo($"[LGUShipSystems.BatteryAudio] Alarm start reason={_sabotageAlarmReason}");
        }

        /// <summary>
        /// The host ends a quiet alarm only while no attacker is tracked, so a long swing gap
        /// never silences an attack in progress. A client has no attacker list: it waits for the host's
        /// stop and ends on its own only after <see cref="ClientAlarmBackstopSeconds"/> without a hit.
        /// </summary>
        private bool IsSabotageAlarmExpired(out string reason)
        {
            float sinceLastHit = Time.unscaledTime - _sabotageAlarmLastHitAt;
            if (NetworkRole.IsServerOrNotListening())
            {
                reason = "quiet";
                return !HasTrackedAttackers && sinceLastHit >= SabotageAlarmQuietSeconds;
            }

            reason = "backstop";
            return sinceLastHit >= ClientAlarmBackstopSeconds;
        }

        private static bool IsShipLandedForAlarm()
        {
            StartOfRound s = StartOfRound.Instance;
            return s != null && s.shipHasLanded && !s.inShipPhase && !s.shipIsLeaving;
        }

        private void PrepareAlarmAudio()
        {
            if (_sabotageAlarmSource != null || _root == null) return;
            GameObject go = new GameObject("BatterySabotageAlarm");
            go.transform.SetParent(_root.transform, false);
            _sabotageAlarmSource = go.AddComponent<AudioSource>();
            ConfigureShipCueSource(_sabotageAlarmSource);
            _sabotageAlarmSource.loop = true;
            _sabotageAlarmSource.volume = SabotageAlarmVolume;
        }

        private void PrepareWorkingAudio()
        {
            if (_workingLoopSource == null && _root != null)
                _workingLoopSource = CreateLoopSource(_root.transform, "BatteryWorkingLoopAudio", null, WorkingLoopBaseVolume);
        }

        private void PrepareBrokenAudio()
        {
            if (_brokenLoopSource == null && _root != null)
                _brokenLoopSource = CreateLoopSource(_root.transform, "BrokenBatteryLoopAudio", null, BrokenLoopVolume);
        }

        internal static void ConfigureShipCueSource(AudioSource source)
        {
            source.playOnAwake = false;
            source.spatialBlend = 1f;
            source.dopplerLevel = 0f;
            source.rolloffMode = AudioRolloffMode.Custom;
            source.minDistance = 4f;
            source.maxDistance = 60f;
            source.SetCustomCurve(AudioSourceCurveType.CustomRolloff, ShipCueRolloff);
        }

        // Quiet spatial loops: hum on the working station, crackle on the broken
        // drop. Hit feedback ducks the working loop via DuckWorkingLoop.
        private void TickBatteryLoops()
        {
            TickSabotageAlarm();
            if (_root == null)
                return;

            if (!_batteryAudioRequested)
            {
                _batteryAudioRequested = true;
                _controller.RequestBatteryAudioClips();
            }

            bool working = !_controller.BatteryBroken && _controller.ShipPowerOnline;
            TickWorkingArcs(working);

            StartOfRound ship = StartOfRound.Instance;
            bool landed = ship != null && ship.shipHasLanded && !ship.inShipPhase;
            if (!landed)
            {
                if (_workingLoopSource != null) _workingLoopSource.Stop();
                if (_brokenLoopSource != null) _brokenLoopSource.Stop();
                return;
            }
            AudioClip workingClip = _controller.BatteryWorkingLoopClip;
            if (workingClip != null)
            {
                PrepareWorkingAudio();
                if (_workingLoopSource.clip != workingClip)
                    _workingLoopSource.clip = workingClip;

                if (working && !_workingLoopSource.isPlaying)
                    _workingLoopSource.Play();
                else if (!working && _workingLoopSource.isPlaying)
                    _workingLoopSource.Stop();

                if (_workingLoopSource.isPlaying)
                {
                    bool ducked = Time.unscaledTime < _workingLoopDuckUntil;
                    float target = ducked ? WorkingLoopBaseVolume * 0.3f : WorkingLoopBaseVolume;
                    _workingLoopSource.volume = ducked
                        ? target
                        : Mathf.MoveTowards(_workingLoopSource.volume, target, Time.unscaledDeltaTime * 0.5f);
                }
            }

            AudioClip brokenClip = _controller.BatteryBrokenLoopClip;
            if (_brokenBatteryDrop != null && brokenClip != null)
            {
                PrepareBrokenAudio();
                if (_brokenLoopSource.transform.parent != _brokenBatteryDrop.transform)
                    _brokenLoopSource.transform.SetParent(_brokenBatteryDrop.transform, false);
                if (_brokenLoopSource.clip != brokenClip)
                    _brokenLoopSource.clip = brokenClip;
            }
            if (_brokenLoopSource != null)
            {
                bool broken = _controller.BatteryBroken && _brokenBatteryDrop != null && brokenClip != null;
                if (broken && !_brokenLoopSource.isPlaying) _brokenLoopSource.Play();
                else if (!broken && _brokenLoopSource.isPlaying) _brokenLoopSource.Stop();
            }
        }

        internal void DuckWorkingLoop(float seconds)
        {
            _workingLoopDuckUntil = Time.unscaledTime + Mathf.Max(0.2f, seconds);
        }

        private static AudioSource CreateLoopSource(Transform parent, string name, AudioClip clip, float volume)
        {
            GameObject go = new GameObject(name);
            go.transform.SetParent(parent, false);
            AudioSource source = go.AddComponent<AudioSource>();
            source.clip = clip;
            source.loop = true;
            source.playOnAwake = false;
            source.spatialBlend = 1f;
            source.dopplerLevel = 0f;
            source.rolloffMode = AudioRolloffMode.Linear;
            source.minDistance = 1.2f;
            source.maxDistance = 10f;
            source.volume = volume;
            return source;
        }

    }
}
