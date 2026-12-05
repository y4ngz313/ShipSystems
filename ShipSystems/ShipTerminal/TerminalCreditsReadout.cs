using TMPro;
using UnityEngine.UI;

namespace Y4NGZCompany.ShipSystems.ShipTerminal
{
    /// <summary>Hides vanilla's duplicate balance only while a custom frame owns the screen.</summary>
    internal static class TerminalCreditsReadout
    {
        private static TMP_Text _readout;
        private static bool _wasEnabled;
        private static Graphic _backing;
        private static bool _backingWasEnabled;

        internal static void Hide(Terminal terminal)
        {
            TMP_Text readout = terminal != null ? terminal.topRightText : null;
            if (readout == null)
            {
                Restore();
                return;
            }

            if (_readout != readout)
            {
                Restore();
                _readout = readout;
                _wasEnabled = readout.enabled;
                var parent = readout.transform.parent;
                _backing = parent != null ? parent.GetComponent<Graphic>() : null;
                if (_backing != null)
                    _backingWasEnabled = _backing.enabled;
            }
            readout.enabled = false;
            if (_backing != null)
                _backing.enabled = false;
        }

        internal static void Restore()
        {
            if (_readout != null)
                _readout.enabled = _wasEnabled;
            if (_backing != null)
                _backing.enabled = _backingWasEnabled;
            _readout = null;
            _backing = null;
        }
    }
}
