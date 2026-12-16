using Avgurenok.API;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Defines a climbable ladder in world space. The ladder (not the player) implements IInteractable,
    /// since the SphereCast hits the ladder's collider; Interact() hands off to the local
    /// LadderClimbController via IRuntimeRegistry. Works on a moving train because rung positions
    /// are resampled via TransformPoint every frame.
    /// </summary>
    public class LadderClimb : MonoBehaviour, IInteractable, IInteractionPrompt, IWorldMarkable, IGhostInteractable
    {
        [Header("Geometry")]
        [Tooltip("Total height of the ladder in metres, from bottom rung to top rung.")]
        [SerializeField] private float _totalHeight = 4f;

        [Tooltip("Number of rungs. Spacing = _totalHeight / (_rungCount - 1).")]
        [SerializeField, Min(2)] private int _rungCount = 8;

        [Header("Exit Offset")]
        [Tooltip("Vertical offset above the top rung when placing the player after a full climb.")]
        [SerializeField] private float _exitVerticalOffset = 0f;

        [Tooltip("Horizontal offset away from the wall after a full climb. Match platform depth.")]
        [SerializeField] private float _exitHorizontalOffset = 0.6f;

        [Header("Trigger")]
        [Tooltip("Collider the player's SphereCast hits. Auto-found in children if null.")]
        [SerializeField] private Collider _interactTrigger;

        [Tooltip("Extra margin added on every side of the generated trigger, in metres. Avoids pixel hunting.")]
        [SerializeField, Min(0f)] private float _triggerPadding = 0.15f;

        [Tooltip("Generated trigger size when there are no outline renderers: width and depth in metres.")]
        [SerializeField] private Vector2 _fallbackWidthDepth = new Vector2(0.6f, 0.2f);

        /// <summary>Ladders beat doors (5) and items (0).</summary>
        public int Priority => 10;

        [Header("Outline")]
        [Tooltip("Meshes to outline, both up close under the crosshair and from afar (WorldMarkDirector). " +
                 "Filled manually; there is no hierarchy auto-search.")]
        [SerializeField] private MeshRenderer[] _outlineRenderers = System.Array.Empty<MeshRenderer>();

        Renderer[] IHighlightable.GetOutlineRenderers() => _outlineRenderers;

        // Rides the train, so it's a moving candidate; hidden while it can't be interacted with.
        Vector3 IWorldMarkable.MarkPosition => transform.position;
        bool IWorldMarkable.HasStaticPosition => false;
        Renderer[] IWorldMarkable.MarkRenderers => _outlineRenderers;
        bool IWorldMarkable.WantsMarking => CanInteract;

        /// <summary>False while the ladder is occupied: prevents two players grabbing simultaneously.</summary>
        public bool CanInteract => !_isOccupied;

        string IInteractionPrompt.InteractionPrompt => ControlHints.Climb;

        /// <summary>A ghost climbs too (2.5x faster, LadderClimbController).</summary>
        GhostAction IGhostInteractable.GhostAction => GhostAction.None;

        public void Interact()
        {
            IRuntimeRegistry registry = ServiceLocator.Resolve<IRuntimeRegistry>();

            if (!registry.TryGetFirst<LadderClimbController>(out LadderClimbController controller))
            {
                Debug.LogWarning("[LadderClimb] Interact: no local LadderClimbController in registry.", this);
                return;
            }

            controller.BeginClimb(this);
        }

        private bool _isOccupied;

        /// <summary>Called by LadderClimbController on climb start/end to lock the ladder.</summary>
        public void SetOccupied(bool occupied) => _isOccupied = occupied;

        public int RungCount => _rungCount;
        public Vector3 WorldUpAxis => transform.up;
        public Vector3 WorldFacingNormal => transform.forward;

        public Vector3 GetRungWorldPosition(int index)
        {
            index = Mathf.Clamp(index, 0, _rungCount - 1);
            float t = (_rungCount > 1) ? (float)index / (_rungCount - 1) : 0f;
            return transform.TransformPoint(Vector3.up * (t * _totalHeight));
        }

        public int FindNearestRungIndex(Vector3 worldPos)
        {
            float spacing = (_rungCount > 1) ? _totalHeight / (_rungCount - 1) : _totalHeight;
            Vector3 localPos = transform.InverseTransformPoint(worldPos);
            float localY = Mathf.Clamp(localPos.y, 0f, _totalHeight);
            return Mathf.Clamp(Mathf.RoundToInt(localY / spacing), 0, _rungCount - 1);
        }

        public Vector3 GetExitPosition()
        {
            Vector3 topRung = GetRungWorldPosition(_rungCount - 1);
            return topRung
                + WorldUpAxis * _exitVerticalOffset
                + WorldFacingNormal * _exitHorizontalOffset;
        }

        private void OnEnable() => WorldMarkDirector.Join(this);

        private void OnDisable() => WorldMarkDirector.Leave(this);

        private void Awake()
        {
            if (_interactTrigger == null)
                _interactTrigger = GetComponentInChildren<Collider>();

            if (_interactTrigger == null)
                Debug.LogWarning($"[LadderClimb] '{name}': no trigger collider found.", this);
        }

        /// <summary>
        /// Fits a trigger BoxCollider on this object to the outline meshes (or the rung span if none),
        /// in local space so it follows the ladder's rotation, then pads it on every side.
        /// </summary>
        [Sirenix.OdinInspector.Button("Build Interact Trigger")]
        public BoxCollider BuildInteractTrigger()
        {
            Bounds local = new Bounds(Vector3.up * (_totalHeight * 0.5f),
                new Vector3(_fallbackWidthDepth.x, _totalHeight, _fallbackWidthDepth.y));

            bool hasMesh = false;
            foreach (MeshRenderer r in _outlineRenderers)
            {
                if (r == null || !r.TryGetComponent(out MeshFilter filter) || filter.sharedMesh == null) continue;

                // Mesh bounds corners -> world -> ladder local: exact for any relative rotation.
                Bounds mb = filter.sharedMesh.bounds;
                for (int i = 0; i < 8; i++)
                {
                    Vector3 corner = mb.center + Vector3.Scale(mb.extents,
                        new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1));
                    Vector3 p = transform.InverseTransformPoint(r.transform.TransformPoint(corner));
                    if (!hasMesh) { local = new Bounds(p, Vector3.zero); hasMesh = true; }
                    else local.Encapsulate(p);
                }
            }

            // Padding is in metres; convert to local units under a scaled transform.
            Vector3 scale = transform.lossyScale;
            Vector3 pad = new Vector3(
                _triggerPadding / Mathf.Max(Mathf.Abs(scale.x), 1e-4f),
                _triggerPadding / Mathf.Max(Mathf.Abs(scale.y), 1e-4f),
                _triggerPadding / Mathf.Max(Mathf.Abs(scale.z), 1e-4f));
            local.Expand(pad * 2f);

            BoxCollider box = _interactTrigger as BoxCollider;
            if (box == null || box.gameObject != gameObject)
                box = GetComponent<BoxCollider>();
#if UNITY_EDITOR
            if (box == null) box = UnityEditor.Undo.AddComponent<BoxCollider>(gameObject);
            else UnityEditor.Undo.RecordObject(box, "Build Ladder Trigger");
            UnityEditor.Undo.RecordObject(this, "Build Ladder Trigger");
#else
            if (box == null) box = gameObject.AddComponent<BoxCollider>();
#endif
            box.isTrigger = true;
            box.center = local.center;
            box.size = local.size;
            _interactTrigger = box;

            if (!hasMesh)
                Debug.LogWarning($"[LadderClimb] '{name}': no outline meshes, trigger sized from rung span.", this);
            return box;
        }

#if UNITY_EDITOR
        private void OnDrawGizmos() => DrawLadderGizmos(false);
        private void OnDrawGizmosSelected() => DrawLadderGizmos(true);

        private void DrawLadderGizmos(bool selected)
        {
            int count = Mathf.Max(2, _rungCount);
            for (int i = 0; i < count; i++)
            {
                float t = (count > 1) ? (float)i / (count - 1) : 0f;
                Vector3 world = transform.TransformPoint(Vector3.up * (t * _totalHeight));
                bool isTop = (i == count - 1);

                Gizmos.color = isTop ? Color.yellow : Color.green;
                DrawDisc(world, transform.forward, selected ? 0.25f : 0.18f);
                Gizmos.color = isTop ? new Color(1f, 0.85f, 0f) : new Color(0.2f, 0.9f, 0.2f);
                Gizmos.DrawSphere(world, 0.04f);
            }

            Vector3 mid = transform.TransformPoint(Vector3.up * (_totalHeight * 0.5f));
            Gizmos.color = Color.cyan; DrawArrow(mid, transform.forward, 0.5f);
            Gizmos.color = Color.red; DrawArrow(mid, -transform.forward, 0.35f);

            if (selected)
            {
                Vector3 exit = GetExitPosition();
                Vector3 top = transform.TransformPoint(Vector3.up * _totalHeight);
                Gizmos.color = new Color(1f, 0.5f, 0f);
                Gizmos.DrawWireSphere(exit, 0.15f);
                Gizmos.DrawLine(top, exit);
            }
        }

        private static void DrawDisc(Vector3 center, Vector3 normal, float radius)
        {
            Vector3 perp = Vector3.Cross(normal, Vector3.up);
            if (perp.sqrMagnitude < 0.001f) perp = Vector3.Cross(normal, Vector3.right);
            perp = perp.normalized * radius;
            const int seg = 16;
            Vector3 prev = center + perp;
            for (int s = 1; s <= seg; s++)
            {
                Vector3 next = center + Quaternion.AngleAxis(s * 360f / seg, normal) * perp;
                Gizmos.DrawLine(prev, next);
                prev = next;
            }
        }

        private static void DrawArrow(Vector3 origin, Vector3 dir, float length)
        {
            dir = dir.normalized;
            Vector3 tip = origin + dir * length;
            Gizmos.DrawLine(origin, tip);
            Vector3 perp = Vector3.Cross(dir, Vector3.up);
            if (perp.sqrMagnitude < 0.001f) perp = Vector3.Cross(dir, Vector3.right);
            perp = perp.normalized * (length * 0.25f);
            Gizmos.DrawLine(tip, tip - dir * (length * 0.3f) + perp);
            Gizmos.DrawLine(tip, tip - dir * (length * 0.3f) - perp);
        }
#endif
    }
}