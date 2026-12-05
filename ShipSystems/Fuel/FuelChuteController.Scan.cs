using Y4NGZCompany.Experience.UITheme;

namespace Y4NGZCompany.ShipSystems.Fuel
{
    internal sealed partial class FuelChuteController
    {
        private ScanNodeProperties _scan;

        private bool IsTankFull => _owner != null && _owner.Fuel >= _owner.FuelCapacity - .001f;

        private void BindScanNode(ScanNodeProperties scan)
        {
            if (ReferenceEquals(_scan, scan)) return;
            ScanNodeLabelOverrides.Clear(_scan);
            _scan = scan;
            if (_scan != null) ApplyScanText(_isOpen, IsTankFull);
        }

        private void ApplyScanText(bool isOpen, bool tankFull)
        {
            if (_scan == null) return;
            // Scan-node subtext gets no key substitution, so it stays key-neutral.
            string subtext = tankFull ? "Tank Full" : (isOpen ? "drop fuel into pit" : "interact to open");
            _scan.headerText = "FUEL CHUTE";
            _scan.subText = subtext;
            var label = new ScanNodeLabel("FUEL CHUTE", subtext, FuelPalette.Gold);
            if (!ScanNodeLabelOverrides.TryGet(_scan, out ScanNodeLabel current) || current != label)
                ScanNodeLabelOverrides.Set(_scan, label);
        }

        private void OnDestroy()
        {
            ScanNodeLabelOverrides.Clear(_scan);
        }
    }
}
