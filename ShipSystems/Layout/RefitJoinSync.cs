namespace Y4NGZCompany.ShipSystems.Layout
{
    internal sealed class RefitJoinSync
    {
        public const float RequestIntervalSeconds = 2f;

        private float _nextRequest;

        public bool HasHostState { get; private set; }

        public bool ShouldRequest(float now)
        {
            if (!HasHostState && now >= _nextRequest)
            {
                _nextRequest = now + RequestIntervalSeconds;
                return true;
            }

            return false;
        }

        public void OnHostState()
        {
            HasHostState = true;
        }

        public void Reset()
        {
            HasHostState = false;
            _nextRequest = 0f;
        }
    }
}
