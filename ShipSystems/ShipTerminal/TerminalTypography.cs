using System;

namespace Y4NGZCompany.ShipSystems.ShipTerminal
{
    /// <summary>Captures vanilla typography once while a custom terminal frame owns the screen.</summary>
    internal sealed class TerminalTypography
    {
        internal const float FontScale = 0.82f;
        internal const float LineSpacingOffset = -8f;

        private float _originalSize;
        private float _originalSpacing;
        private bool _applied;

        /// <summary>Applies compact typography once, without compounding it on later redraws.</summary>
        internal bool TryApply(float currentSize, float currentSpacing, out float size, out float spacing)
        {
            size = currentSize;
            spacing = currentSpacing;
            if (_applied)
                return false;

            _originalSize = currentSize;
            _originalSpacing = currentSpacing;
            _applied = true;
            size = currentSize > 0f ? Math.Max(8f, currentSize * FontScale) : currentSize;
            spacing = currentSpacing + LineSpacingOffset;
            return true;
        }

        /// <summary>Returns the captured vanilla values once and permits a fresh capture.</summary>
        internal bool TryRestore(out float size, out float spacing)
        {
            size = _originalSize;
            spacing = _originalSpacing;
            if (!_applied)
                return false;

            _applied = false;
            return true;
        }
    }
}
