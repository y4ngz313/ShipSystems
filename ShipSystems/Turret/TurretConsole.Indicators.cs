using System;
using UnityEngine;

namespace Y4NGZCompany.ShipSystems.Turret
{
    /// <summary>
    /// #1560 S7a2 presentation: the three status LEDs (every peer, at most 10 Hz, written only when
    /// the packed state changes) and the accepted-shot mechanics (fire button press, grip recoil).
    /// #1760 W14-D: the LEDs show the selected gun's cooldown, and an accepted shot of either gun presses
    /// the one console's button.
    /// </summary>
    internal sealed partial class TurretConsole
    {
        private const int LedCount = 3;

        // The LED materials' authored emission (docs/assets/30-turret-console-asset.md:104-106), used
        // only when a shared material reads back black.
        private static readonly Color LedReadyFallback = new Color(0.10f, 0.80f, 0.12f, 1f);
        private static readonly Color LedCooldownFallback = new Color(0.85f, 0.38f, 0.04f, 1f);
        private static readonly Color LedFaultFallback = new Color(0.90f, 0.06f, 0.03f, 1f);

        private readonly Renderer[] _indRenderers = new Renderer[LedCount];
        private readonly MaterialPropertyBlock[] _indBlocks = new MaterialPropertyBlock[LedCount];
        private readonly Color[] _indOnColors = new Color[LedCount];
        private int _indBits = -1;

        private Action<ShotResult> _indShotHandler;
        private bool _indSubscribed;
        private float _indShotAt = float.NegativeInfinity;

        private Vector3 _indFireRestPosition;
        private Vector3 _indFirePressAxis;
        private Quaternion _indGripLeftRest;
        private Quaternion _indGripRightRest;
        private bool _indAnimating;

        private void InitializeIndicators()
        {
            _indRenderers[0] = LedReady;
            _indRenderers[1] = LedCooldown;
            _indRenderers[2] = LedFault;
            _indOnColors[0] = ReadAuthoredEmission(LedReady, LedReadyFallback);
            _indOnColors[1] = ReadAuthoredEmission(LedCooldown, LedCooldownFallback);
            _indOnColors[2] = ReadAuthoredEmission(LedFault, LedFaultFallback);
            for (int i = 0; i < LedCount; i++)
                _indBlocks[i] = _indRenderers[i] != null ? new MaterialPropertyBlock() : null;
            _indBits = -1;

            if (FireButton != null)
            {
                _indFireRestPosition = FireButton.localPosition;
                // The cap presses along its own -Y; localPosition lives in the parent's space, so rotate
                // the axis by the cap's rest rotation and convert metres to parent units.
                Transform parent = FireButton.parent;
                float parentScale = parent != null ? Mathf.Abs(parent.lossyScale.y) : 1f;
                if (parentScale < 1e-6f)
                    parentScale = 1f;
                _indFirePressAxis = FireButton.localRotation * Vector3.down / parentScale;
            }

            if (GripLeft != null)
                _indGripLeftRest = GripLeft.localRotation;
            if (GripRight != null)
                _indGripRightRest = GripRight.localRotation;

            _indAnimating = false;
            _indShotAt = float.NegativeInfinity;

            if (_indShotHandler == null)
                _indShotHandler = OnShotResolvedPresentation;
            if (!_indSubscribed)
            {
                ShipTurretApi.ShotResolved += _indShotHandler;
                _indSubscribed = true;
            }
        }

        private static Color ReadAuthoredEmission(Renderer led, Color fallback)
        {
            if (led == null)
                return fallback;
            Material shared = led.sharedMaterial;
            if (shared == null || !shared.HasProperty(EmissiveColorId))
                return fallback;

            Color authored = shared.GetColor(EmissiveColorId);
            return authored.r + authored.g + authored.b < 0.01f ? fallback : authored;
        }

        /// <summary>Handlers only record: S7a1 raises ShotResolved synchronously on the host.</summary>
        private void OnShotResolvedPresentation(ShotResult result)
        {
            if (result.Accepted)
                _indShotAt = Time.time;
        }

        private void TickIndicators(bool poll)
        {
            if (!poll)
                return;

            TurretConsoleLeds leds = TurretConsoleRules.ResolveLeds(
                ShipTurretApi.IsUnlocked, ShipTurretApi.IsAvailable, ShipTurretApi.CooldownRemaining);
            int bits = leds.Bits;
            if (bits == _indBits)
                return;

            int changed = _indBits < 0 ? (1 << LedCount) - 1 : bits ^ _indBits;
            _indBits = bits;
            for (int i = 0; i < LedCount; i++)
            {
                if ((changed & (1 << i)) != 0)
                    WriteLed(i, (bits & (1 << i)) != 0);
            }
        }

        private void WriteLed(int index, bool on)
        {
            Renderer led = _indRenderers[index];
            MaterialPropertyBlock block = _indBlocks[index];
            if (led == null || block == null)
                return;

            block.SetColor(EmissiveColorId, on ? _indOnColors[index] : Color.black);
            led.SetPropertyBlock(block);
        }

        private void TickShotAnimation()
        {
            float since = Time.time - _indShotAt;
            float depth = TurretConsoleRules.FireButtonDepth(since);
            float recoil = TurretConsoleRules.GripRecoil(since);
            if (depth > 0f || recoil > 0f)
            {
                _indAnimating = true;
                ApplyShotPose(depth, recoil);
            }
            else if (_indAnimating)
            {
                _indAnimating = false;
                ApplyShotPose(0f, 0f);
            }
        }

        private void ApplyShotPose(float depthMetres, float recoilDegrees)
        {
            if (FireButton != null)
                FireButton.localPosition = _indFireRestPosition + _indFirePressAxis * depthMetres;

            // Pitch back: about each grip's own X from its rest rotation (positive tips the grip top toward the operator).
            Quaternion recoil = Quaternion.Euler(recoilDegrees, 0f, 0f);
            if (GripLeft != null)
                GripLeft.localRotation = _indGripLeftRest * recoil;
            if (GripRight != null)
                GripRight.localRotation = _indGripRightRest * recoil;
        }

        private void ShutdownIndicators()
        {
            if (_indSubscribed && _indShotHandler != null)
                ShipTurretApi.ShotResolved -= _indShotHandler;
            _indSubscribed = false;

            if (_indAnimating)
            {
                _indAnimating = false;
                ApplyShotPose(0f, 0f);
            }
        }
    }
}
