using System;
using System.Collections;
using System.Collections.Generic;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// A built station in the world. Root sits on the track axis at the rear facade, +Z is travel direction.
    /// Holds the plan and gates so StationDirector never touches individual modules.
    ///
    /// Parts (StationParts) load and unload independently, each under its own root: StationDirector asks for
    /// the parts the current phase needs (RequireParts) and the site streams missing ones in and destroys the rest.
    /// </summary>
    [DisallowMultipleComponent]
    public partial class StationSite : MonoBehaviour
    {
        /// <summary>Every enabled site, independent of the train and StationDirector (the snow shelters read it).</summary>
        [AutoStaticsCleanup]
        private static readonly List<StationSite> Active = new();
        public static IReadOnlyList<StationSite> ActiveSites => Active;

        private void OnEnable() => Active.Add(this);
        private void OnDisable() => Active.Remove(this);

        private void OnDestroy()
        {
            if (_paletteMaterial == null) return;
            AtlasMaterialAliases.Unregister(_paletteMaterial);
            Destroy(_paletteMaterial);
            Destroy(_paletteTexture);
        }

        /// <summary>Color look of a station plan; false for the start station or a kit without a palette.</summary>
        public static bool TryResolveLook(StationKitSO kit, StationPlan plan, out StationLook look)
        {
            StationPaletteSO palette = kit != null ? kit.Palette : null;
            if (palette == null || plan == null || plan.ColorSeed == 0) { look = default; return false; }
            look = palette.Resolve(plan.ColorSeed);
            return true;
        }

        /// <summary>This station's look plus the interior fog albedo derived from it; false = keep the baked station look.</summary>
        public bool TryGetFogAlbedo(Color baseline, out Color albedo)
        {
            albedo = baseline;
            if (!TryResolveLook(_kit, Plan, out StationLook look)) return false;
            albedo = _kit.Palette.FogAlbedo(baseline, look);
            return true;
        }

        private Material _paletteMaterial;
        private Texture2D _paletteTexture;
        private bool _paletteResolved;

        /// <summary>Swap the kit atlas material for this station's recolored clone (created on first use).</summary>
        internal void ApplyPalette(Transform root)
        {
            StationPaletteSO palette = _kit != null ? _kit.Palette : null;
            if (root == null || palette == null || Plan.ColorSeed == 0) return;
            if (!_paletteResolved)
            {
                _paletteResolved = true;
                _paletteMaterial = palette.Create(Plan.ColorSeed, $"Station{Index}", out _paletteTexture);
                if (_paletteMaterial != null) AtlasMaterialAliases.Register(_paletteMaterial, palette.SourceMaterial);
            }
            if (_paletteMaterial == null) return;

            Material source = palette.SourceMaterial;
            foreach (Renderer r in root.GetComponentsInChildren<Renderer>(true))
            {
                Material[] mats = r.sharedMaterials;
                bool changed = false;
                for (int i = 0; i < mats.Length; i++)
                    if (mats[i] == source) { mats[i] = _paletteMaterial; changed = true; }
                if (changed) r.sharedMaterials = mats;
            }
        }

        private static readonly StationParts[] PartOrder = { StationParts.Interior, StationParts.EntryShell, StationParts.ExitShell };
        private const float ContainsBottom = -3f;
        private const float ContainsTopMargin = 2f;
        // Snow shelter reaches far below the floor: the altar well shaft (AltarWell, 240 m) is part of the station, with margin.
        private const float SnowShelterBottom = -300f;

        private StationKitSO _kit;
        private float _frameBudgetMs = 3f;
        private Func<Vector3, bool> _isLand;
        private Transform _entryRoot, _interiorRoot, _exitRoot;
        private StationParts _built;
        private StationParts _wanted;
        private Coroutine _building;
        private bool _rearHidden;

        public int Index { get; private set; }
        public StationKind Kind { get; private set; }
        public StationPlan Plan { get; private set; }
        public StationGate EntryGate { get; private set; }
        public StationGate ExitGate { get; private set; }

        /// <summary>The first build finished (later part loads don't reset it).</summary>
        public bool IsComplete { get; private set; }
        public StationParts BuiltParts => _built;

        public bool HasEntry => Kind == StationKind.Intermediate;

        /// <summary>Entry portal: the facade line at station Z = 0, the outer mouth of the entry tunnels.</summary>
        public Vector3 PortalWorld => transform.TransformPoint(Vector3.zero);
        public Vector3 EntryDoorWorld => transform.TransformPoint(new Vector3(0f, 0f, HasEntry ? Plan.EntryDoorZ : 0f));
        public Vector3 ExitDoorWorld => transform.TransformPoint(new Vector3(0f, 0f, Plan.ExitDoorZ));

        public void Setup(int index, StationKind kind, StationPlan plan, StationKitSO kit, float frameBudgetMs, Func<Vector3, bool> isLand)
        {
            _isLand = isLand;
            Index = index;
            Kind = kind;
            Plan = plan;
            _kit = kit;
            _frameBudgetMs = frameBudgetMs;
        }

        public bool HasParts(StationParts parts) => (_built & parts) == parts;

        /// <summary>World point on flat land (not bank or ice). True when the site has no coast.</summary>
        public bool IsLandAt(Vector3 world) => _isLand == null || _isLand(world);

        /// <summary>Root for a part's objects (created on demand, identity pose under the site).</summary>
        public Transform PartRoot(StationParts part)
        {
            ref Transform root = ref RootRef(part);
            if (root == null)
            {
                root = new GameObject($"Part_{part}").transform;
                root.SetParent(transform, false);
            }
            return root;
        }

        public void RegisterGate(StationGate gate)
        {
            if (gate.Side == StationGateSide.Entry) EntryGate = gate;
            else if (gate.Side == StationGateSide.Exit) ExitGate = gate;
        }

        /// <summary>The first build put these parts in place.</summary>
        public void MarkComplete(StationParts parts)
        {
            _built |= parts;
            _wanted = _built;
            IsComplete = true;
        }

        /// <summary>
        /// Keep exactly these parts: unwanted ones go at once (deactivated now, destroyed over frames),
        /// missing ones stream in within the frame budget. Cheap to call every frame.
        /// </summary>
        public void RequireParts(StationParts wanted)
        {
            if (!IsComplete || !Application.isPlaying) return;
            _wanted = wanted;

            foreach (StationParts part in PartOrder)
                if ((wanted & part) == 0 && (_built & part) != 0) Unload(part);

            if ((wanted & ~_built) != 0 && _building == null)
                _building = StartCoroutine(BuildMissing());
        }

        /// <summary>
        /// Stop drawing the rear (entry) facade: nobody sees it from inside once the leg behind is unloaded.
        /// Colliders, barrier and gate (its own renderers) stay.
        /// </summary>
        public void SetRearFacadeHidden(bool hidden)
        {
            if (_rearHidden == hidden) return;
            _rearHidden = hidden;
            ApplyRearHidden();
        }

        private void ApplyRearHidden()
        {
            if (_entryRoot == null) return;
            foreach (Renderer r in _entryRoot.GetComponentsInChildren<Renderer>(true))
            {
                if (r.GetComponentInParent<StationGate>(true) != null) continue;
                r.enabled = !_rearHidden;
            }
            foreach (StationFacadeExtension ext in _entryRoot.GetComponentsInChildren<StationFacadeExtension>(true))
                ext.SetHidden(_rearHidden);
        }

        private IEnumerator BuildMissing()
        {
            var budget = new StreamingBudget(_frameBudgetMs);
            foreach (StationParts part in PartOrder)
            {
                if ((_wanted & part) == 0 || (_built & part) != 0) continue;
                IEnumerator build = StationBuilder.BuildParts(_kit, Plan, this, part, budget);
                while (build.MoveNext()) yield return build.Current;
                ApplyPalette(PartRoot(part));
                _built |= part;
                if (part == StationParts.EntryShell && _rearHidden) ApplyRearHidden();
                // Asked to drop it while it was streaming in.
                if ((_wanted & part) == 0) Unload(part);
            }
            _building = null;
            if ((_wanted & ~_built) != 0) _building = StartCoroutine(BuildMissing());
        }

        private void Unload(StationParts part)
        {
            _built &= ~part;
            if (part == StationParts.EntryShell) EntryGate = null;
            if (part == StationParts.ExitShell) ExitGate = null;

            ref Transform root = ref RootRef(part);
            if (root == null) return;
            root.gameObject.SetActive(false);
            StartCoroutine(DestroySpread(root.gameObject));
            root = null;
        }

        private static IEnumerator DestroySpread(GameObject root)
        {
            // A hall is hundreds of objects; destroying them in one frame spikes.
            const int perFrame = 64;
            while (root != null && root.transform.childCount > 0)
            {
                int n = Mathf.Min(perFrame, root.transform.childCount);
                for (int i = 0; i < n; i++)
                    Destroy(root.transform.GetChild(root.transform.childCount - 1 - i).gameObject);
                yield return null;
            }
            if (root != null) Destroy(root);
        }

        private ref Transform RootRef(StationParts part)
        {
            switch (part)
            {
                case StationParts.EntryShell: return ref _entryRoot;
                case StationParts.ExitShell: return ref _exitRoot;
                default: return ref _interiorRoot;
            }
        }

        /// <summary>
        /// Whether a point is inside the station box (facade width, rear to front facade, floor to top with margin).
        /// Coarse, but exactly what warmth needs for "under the station roof".
        /// </summary>
        public bool Contains(Vector3 worldPosition)
        {
            if (Plan == null) return false;
            Vector3 local = transform.InverseTransformPoint(worldPosition);
            return Mathf.Abs(local.x) <= Plan.FacadeHalfWidth
                && local.z >= 0f && local.z <= Plan.Depth
                && local.y >= ContainsBottom && local.y <= Plan.FacadeHeight + ContainsTopMargin;
        }

        /// <summary>
        /// World space to the snow shelter box normalized to |p| &lt;= 1, for shaders (PSXSnowfall shelters): the Contains
        /// box extended down through the altar well shaft, so no flake shows inside the well.
        /// </summary>
        public Matrix4x4 ContainsWorldToBox()
        {
            float top = Plan.FacadeHeight + ContainsTopMargin;
            var center = new Vector3(0f, (SnowShelterBottom + top) * 0.5f, Plan.Depth * 0.5f);
            var half = new Vector3(Plan.FacadeHalfWidth, (top - SnowShelterBottom) * 0.5f, Plan.Depth * 0.5f);
            return (transform.localToWorldMatrix * Matrix4x4.TRS(center, Quaternion.identity, half)).inverse;
        }
    }
}
