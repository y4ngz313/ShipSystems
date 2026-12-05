namespace Y4NGZCompany.ShipSystems.Upgrades.ShipCameras
{
    internal static class ShipCameraMounts
    {
        // Measured against vanilla HangarShip/ShipHull panels, with the plate back
        // face 15 mm clear. Root +Z points out; the swivel gives roughly 30 degrees
        // down despite the sloped side panels. Left/right are viewed from the door
        // looking into the ship (+X). These are ship-root-local poses.
        internal static readonly Mount[] All =
        {
            new Mount("SHIP DOOR", (-7.551876f, 3f, -9.099232f), (0f, -87.066507f, 0f), (30f, 20f, 0f)),
            new Mount("SHIP REAR", (11.296872f, 3.3f, -5.5f), (0f, 90f, 0f), (30f, 0f, 0f)),
            new Mount("SHIP LEFT", (4.395189f, 3.302852f, -2.839003f), (-10.959491f, -19.067510f, 0f), (40.959491f, -30f, 0f)),
            new Mount("SHIP RIGHT", (-3.5f, 3.302295f, -9.701332f), (-8.799781f, 180f, 0f), (38.799781f, -30f, 0f)),
        };

        internal readonly struct Mount
        {
            internal readonly string Label;
            internal readonly (float X, float Y, float Z) LocalPosition;
            internal readonly (float X, float Y, float Z) LocalEulerAngles;
            internal readonly (float X, float Y, float Z) SwivelLocalEulerAngles;

            internal Mount(string label, (float X, float Y, float Z) localPosition,
                (float X, float Y, float Z) localEulerAngles, (float X, float Y, float Z) swivelLocalEulerAngles)
            {
                Label = label;
                LocalPosition = localPosition;
                LocalEulerAngles = localEulerAngles;
                SwivelLocalEulerAngles = swivelLocalEulerAngles;
            }
        }
    }
}
