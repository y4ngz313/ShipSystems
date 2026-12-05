using System;
using System.Collections.Generic;
using GameNetcodeStuff;
using UnityEngine;
using Y4NGZCompany.Bootstrap;

namespace Y4NGZCompany.ShipSystems.Layout
{
    internal static partial class ShipLayoutManager
    {
        private static AssetBundle _widerBundle;
        private static AssetBundle _twoStoryBundle;
        private static bool _bundlesLoaded;
        private static bool _loggedWiderNotInstalled;
        private static bool _loggedTwoStoryNotInstalled;
        private static bool _warnedWiderLayoutUnavailable;
        private static bool _warnedTwoStoryLayoutUnavailable;
        private static readonly TwoStoryRoofPostBaseline RoofPostBaseline = new TwoStoryRoofPostBaseline();

        // Players whose CharacterController this pass disabled. Restoring is keyed off this
        // set rather than off isPlayerDead so a player who dies mid-refit still gets their
        // controller back, and a controller we never disabled is never force-enabled.
        private static readonly HashSet<PlayerControllerB> LayoutDisabledControllers =
            new HashSet<PlayerControllerB>();

        // ── Refit scope ─────────────────────────────────────────────────────
        // A refit runs the placement pass five times over ~6.7s, and each pass resolves
        // ~40 objects by name. A miss falls through to a whole-heap
        // Resources.FindObjectsOfTypeAll<Transform>() walk. The scope below resolves each
        // name at most once per pass, builds the heap index at most once per pass, and
        // emits a single summary line when the scope closes.
        private static readonly Dictionary<string, GameObject> PassResolvedObjects =
            new Dictionary<string, GameObject>(StringComparer.Ordinal);
        private static Dictionary<string, GameObject> _refitSceneIndex;
        private static GameObject _refitSceneIndexSample;
        private static int _refitSceneIndexFrame = -1;
        private static bool _refitScopeActive;
        private static bool _refitPassActive;
        private static int _refitPasses;
        private static int _refitLookups;
        private static int _refitPassCacheHits;
        private static int _refitSceneIndexBuilds;
        private static int _refitObjectsMoved;

        /// <summary>
        /// Opens the per-refit resolve scope. Scopes do NOT nest: a second call restarts the
        /// scope from zero and the earlier one's counters are discarded without a summary.
        /// There is only ever one refit in flight, so that is the honest contract.
        /// </summary>
        internal static void BeginRefitScope()
        {
            ResetRefitScopeState();
            _refitScopeActive = true;
            _refitPasses = 0;
            _refitLookups = 0;
            _refitPassCacheHits = 0;
            _refitSceneIndexBuilds = 0;
            _refitObjectsMoved = 0;
        }

        /// <summary>
        /// Closes the scope, drops the cached object references so nothing this refit
        /// resolved is kept alive, and emits one Info summary line.
        /// </summary>
        internal static void EndRefitScope()
        {
            if (!_refitScopeActive)
            {
                // Still clear: an abandoned scope must not leave caches behind.
                ResetRefitScopeState();
                return;
            }

            ShipLayoutBootstrap.Log?.LogInfo(
                $"[ShipLayout] Refit placement complete: passes={_refitPasses}, nameLookups={_refitLookups}, " +
                $"cached={_refitPassCacheHits}, heapScans={_refitSceneIndexBuilds}, objectsMoved={_refitObjectsMoved}.");

            ResetRefitScopeState();
        }

        /// <summary>
        /// Unconditional clear of every scope cache and flag, with no summary line.
        /// <para>
        /// <see cref="EndRefitScope"/> is called from a coroutine <c>finally</c>, and Unity
        /// does NOT run those when a coroutine is aborted (StopCoroutine, the owner destroyed,
        /// a scene unload). A disconnect during the ~6.7s placement window would otherwise
        /// leave the scope open with an index full of destroyed objects, and the next
        /// session's name lookups would resolve to them. So the disconnect patch, the
        /// ship-phase reset and the controller's OnDisable/OnDestroy all call this directly.
        /// </para>
        /// </summary>
        internal static void ResetRefitScopeState()
        {
            _refitScopeActive = false;
            _refitPassActive = false;
            _refitSceneIndex = null;
            _refitSceneIndexSample = null;
            _refitSceneIndexFrame = -1;
            PassResolvedObjects.Clear();
        }

        /// <summary>
        /// Starts one placement pass. Positive and negative name resolutions are cached for
        /// the duration of the pass only: the later passes exist precisely to pick up objects
        /// that appeared after the earlier ones, so a cross-pass negative cache would defeat
        /// the retry.
        /// </summary>
        private static void BeginRefitPass()
        {
            PassResolvedObjects.Clear();
            // The heap index is per-pass for the same reason the resolve cache is: a later
            // pass has to be able to see an object that appeared after the earlier one.
            InvalidateSceneIndex();
            _refitPassActive = true;
            if (_refitScopeActive)
                _refitPasses++;
        }

        private static void EndRefitPass()
        {
            _refitPassActive = false;
            PassResolvedObjects.Clear();
            InvalidateSceneIndex();
        }

        private static void InvalidateSceneIndex()
        {
            _refitSceneIndex = null;
            _refitSceneIndexSample = null;
            _refitSceneIndexFrame = -1;
        }

        private static void CountMovedObject()
        {
            if (_refitScopeActive)
                _refitObjectsMoved++;
        }

        /// <summary>
        /// The heap walk behind <see cref="FindSceneObjectByName"/>, indexed by name so it
        /// runs at most once per pass instead of once per missing name. It is deliberately
        /// NOT held across passes: an object created inactive after a pass's index was built
        /// is invisible to that index, and picking up exactly those late arrivals is why the
        /// later passes exist.
        /// </summary>
        private static Dictionary<string, GameObject> GetSceneIndex()
        {
            if (IsSceneIndexUsable())
                return _refitSceneIndex;

            var index = new Dictionary<string, GameObject>(StringComparer.Ordinal);
            GameObject sample = null;
            Transform[] all = Resources.FindObjectsOfTypeAll<Transform>();
            for (int i = 0; i < all.Length; i++)
            {
                Transform t = all[i];
                if (t == null) continue;
                GameObject go = t.gameObject;
                if (go == null || !go.scene.IsValid()) continue;
                if (index.ContainsKey(t.name)) continue;

                index[t.name] = go;
                if (sample == null)
                    sample = go;
            }

            _refitSceneIndexBuilds++;
            _refitSceneIndex = index;
            _refitSceneIndexSample = sample;
            _refitSceneIndexFrame = Time.frameCount;
            return index;
        }

        /// <summary>
        /// The index is frame-scoped rather than scope-scoped. A placement pass runs inside a
        /// single frame, so this still gives at most one heap walk per pass, and it also
        /// covers callers outside a refit scope, which would otherwise walk the heap once per
        /// missing name. It is additionally validated against a scene unload: a disconnect or
        /// reload destroys everything the index points at, so a cached index whose sample
        /// object is dead or whose scene is no longer loaded is rebuilt rather than handed
        /// back with destroyed references in it.
        /// </summary>
        private static bool IsSceneIndexUsable()
        {
            if (_refitSceneIndex == null || _refitSceneIndexFrame != Time.frameCount)
                return false;

            return _refitSceneIndexSample != null && _refitSceneIndexSample.scene.isLoaded;
        }

        internal static ShipLayoutType CurrentLayout { get; set; } = ShipLayoutType.Vanilla;

        /// <summary>
        /// The side of the Wider hull this machine built: Both when it built no Wider hull. Set
        /// wherever <see cref="CurrentLayout"/> is.
        /// </summary>
        internal static WiderShipSide CurrentWiderSide { get; set; } = WiderShipSide.Both;

        /// <summary>
        /// The layout a fixture on <paramref name="face"/> takes its place from on the hull this machine
        /// built: the Wider place on an extended face, the vanilla place on a face that is not.
        /// </summary>
        internal static ShipLayoutType FixtureLayout(HullFace face) =>
            WiderShipSideRules.FixtureLayout(CurrentLayout, CurrentWiderSide, face);

        internal static Material[] CachedLampMaterials { get; set; }
        internal static Material CachedBulbOnMat { get; set; }
        internal static Material CachedBulbOffMat { get; set; }
        internal static Material CachedCatwalkMaterial { get; set; }
    }
}
