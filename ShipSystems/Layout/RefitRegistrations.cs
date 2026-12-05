using System;
using System.Collections.Generic;

namespace Y4NGZCompany.ShipSystems.Layout
{
    internal sealed class RefitRegistrations
    {
        private readonly List<KeyValuePair<string, Action>> _releases = new List<KeyValuePair<string, Action>>();

        public int Count => _releases.Count;

        public void Add(string name, Action release)
        {
            if (release != null)
                _releases.Add(new KeyValuePair<string, Action>(name, release));
        }

        public int ReleaseAll(Action<string, Exception> onError = null)
        {
            int released = 0;
            while (_releases.Count > 0)
            {
                int index = _releases.Count - 1;
                KeyValuePair<string, Action> entry = _releases[index];
                _releases.RemoveAt(index);
                released++;
                try
                {
                    entry.Value();
                }
                catch (Exception ex)
                {
                    try
                    {
                        onError?.Invoke(entry.Key, ex);
                    }
                    catch
                    {
                        // A diagnostic failure must not keep registrations alive.
                    }
                }
            }

            return released;
        }
    }
}
