namespace Y4NGZCompany.ShipSystems.Layout
{
    internal static class TwoStoryRoofPost
    {
        public const string PostPath = "ShipModels2b/ShipLightsPost";
        // Upstream 2 Story Ship raises the roof post one storey (Setup.cs:1291-1294).
        public const float StoreyHeightMeters = 5f;

        public static float LocalRaiseFor(ShipLayoutType layout)
        {
            return layout == ShipLayoutType.TwoStory || layout == ShipLayoutType.WiderAndTwoStory
                ? StoreyHeightMeters
                : 0f;
        }
    }

    internal sealed class TwoStoryRoofPostBaseline
    {
        private object _post;
        private float _x;
        private float _y;
        private float _z;

        public bool HasBaseline => _post != null;

        public void Observe(object post, float x, float y, float z)
        {
            if (ReferenceEquals(_post, post))
                return;

            _post = post;
            _x = x;
            _y = y;
            _z = z;
        }

        public void TargetFor(ShipLayoutType layout, out float x, out float y, out float z)
        {
            x = _x;
            y = _y + TwoStoryRoofPost.LocalRaiseFor(layout);
            z = _z;
        }
    }
}
