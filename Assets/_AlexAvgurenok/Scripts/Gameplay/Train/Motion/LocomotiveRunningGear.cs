using System;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Locomotive running gear (Cowcatcher): wheels, crank pins, coupling rods and main rods.
    /// Each bogie rolls independently from its own pivot's travel, so on curves bogies drift out of
    /// phase like a real Mallet. Right-side cranks lead the left by 90° (no shared dead center).
    /// The main rod is rigid: its root rides the driver pin and its tip slides along a body-fixed
    /// guide clamped inside PistonSkirt, so it never pokes out of the cylinder.
    /// All radii/lengths come from the prefab pose; only tread radii are authored
    /// (measured: leading 0.500 m, drivers 0.849 m, flange 0.530/0.900).
    /// </summary>
    [DefaultExecutionOrder(80)] // After TrainRigidCarFollower (-500): body and bogie poses for this frame are set.
    public class LocomotiveRunningGear : MonoBehaviour
    {
        [Serializable]
        public class Side
        {
            [Tooltip("Crank lead for this side, degrees. Right side = +90 relative to left.")]
            public float PhaseLeadDegrees;
            [Tooltip("Crank pins, one per wheelset, in the same order as the bogie's Wheelsets.")]
            public Transform[] CrankPins = Array.Empty<Transform>();
            [Tooltip("Coupling rod: translates with the driver pin without rotating.")]
            public Transform CouplingRod;
            [Tooltip("Main rod: root on the driver pin, tip in the crosshead.")]
            public Transform MainRod;
            [Tooltip("Crosshead point in the cylinder skirt (main rod tip position in the prefab pose).")]
            public Transform Crosshead;
            [Tooltip("Cylinder skirt; its bounds limit crosshead travel.")]
            public Renderer PistonSkirt;

            [NonSerialized] public Vector3[] PinRestPos;      // pin parent space
            [NonSerialized] public Quaternion[] PinRestRot;
            [NonSerialized] public Vector3[] PinAxle;         // wheel axle center, pin parent space
            [NonSerialized] public Vector3[] PinAxisParent;   // rotation axis, pin parent space
            [NonSerialized] public Vector3[] PinAxisLocal;    // rotation axis, pin local space
            [NonSerialized] public Vector3 CouplingRestPos, MainRodRestPos;
            [NonSerialized] public Quaternion MainRodRestRot;
            [NonSerialized] public Vector3 MainRodRestDir;    // root -> crosshead, rod parent space
            [NonSerialized] public float MainRodLength;
            [NonSerialized] public Vector3 CrossheadRest;     // crosshead parent space (body)
            [NonSerialized] public Vector3 SlideDir;          // guide axis, crosshead parent space
            [NonSerialized] public float SlideMin, SlideMax;  // allowed travel along the guide, m from prefab pose
            [NonSerialized] public bool Ready;
        }

        [Serializable]
        public class Bogie
        {
            public string Name;
            [Tooltip("Bogie pivot; distance traveled is measured from its movement.")]
            public Transform Pivot;
            [Tooltip("Tread radius (rail head contact point), m.")]
            public float TreadRadius = 0.849f;
            [Tooltip("Initial crank phase of this bogie, degrees.")]
            public float PhaseOffsetDegrees;
            [Tooltip("Driver wheelset index (coupling and main rods attach to its pin).")]
            public int DriverIndex = 1;
            public Transform[] Wheelsets = Array.Empty<Transform>();
            public Side[] Sides = Array.Empty<Side>();

            [NonSerialized] public Quaternion[] WheelRestRot;
            [NonSerialized] public Vector3 LastPivotPos;
            [NonSerialized] public float AngleDegrees;
            [NonSerialized] public float SpeedMps;
        }

        [SerializeField] private Bogie[] _bogies = Array.Empty<Bogie>();

        [Tooltip("Margin inside the cylinder skirt at each end of crosshead travel, m.")]
        [SerializeField] private float _skirtMargin = 0.15f;

        [Tooltip("If a bogie jumps farther than this in one frame (teleport/resync), the wheels don't spin.")]
        [SerializeField] private float _maxStepMeters = 5f;

        public int BogieCount => _bogies.Length;
        public float GetBogieAngle(int i) => _bogies[i].AngleDegrees;
        public float GetBogieSpeed(int i) => _bogies[i].SpeedMps;

        private void Awake()
        {
            foreach (Bogie bogie in _bogies)
            {
                if (bogie.Pivot == null || bogie.TreadRadius <= 0f)
                {
                    Debug.LogError($"[{nameof(LocomotiveRunningGear)}] '{name}': bogie '{bogie.Name}' has no pivot / radius.", this);
                    continue;
                }

                bogie.WheelRestRot = new Quaternion[bogie.Wheelsets.Length];
                for (int w = 0; w < bogie.Wheelsets.Length; w++)
                    bogie.WheelRestRot[w] = bogie.Wheelsets[w].localRotation;

                bogie.LastPivotPos = bogie.Pivot.position;
                bogie.AngleDegrees = bogie.PhaseOffsetDegrees;

                foreach (Side side in bogie.Sides) CacheSide(bogie, side);
            }
        }

        private void CacheSide(Bogie bogie, Side side)
        {
            int n = side.CrankPins.Length;
            if (n != bogie.Wheelsets.Length)
            {
                Debug.LogError($"[{nameof(LocomotiveRunningGear)}] '{name}/{bogie.Name}': {n} crank pins for {bogie.Wheelsets.Length} wheelsets.", this);
                return;
            }

            side.PinRestPos = new Vector3[n];
            side.PinRestRot = new Quaternion[n];
            side.PinAxle = new Vector3[n];
            side.PinAxisParent = new Vector3[n];
            side.PinAxisLocal = new Vector3[n];
            for (int i = 0; i < n; i++)
            {
                Transform pin = side.CrankPins[i];
                Transform wheel = bogie.Wheelsets[i];
                Transform parent = pin.parent;
                Vector3 axleWorld = wheel.TransformDirection(Vector3.right).normalized;

                side.PinRestPos[i] = pin.localPosition;
                side.PinRestRot[i] = pin.localRotation;
                side.PinAxisParent[i] = parent.InverseTransformDirection(axleWorld).normalized;
                side.PinAxisLocal[i] = pin.InverseTransformDirection(axleWorld).normalized;

                // Axle center = pin projected onto the wheel axis (the pin sits outboard on X).
                Vector3 pinToAxle = wheel.position - pin.position;
                Vector3 axleCenterAtPin = pin.position + pinToAxle - axleWorld * Vector3.Dot(pinToAxle, axleWorld);
                side.PinAxle[i] = parent.InverseTransformPoint(axleCenterAtPin);
            }

            if (side.CouplingRod != null) side.CouplingRestPos = side.CouplingRod.localPosition;

            if (side.MainRod != null && side.Crosshead != null)
            {
                Transform rod = side.MainRod;
                Transform body = side.Crosshead.parent;
                Vector3 toCrosshead = side.Crosshead.position - rod.position;

                side.MainRodRestPos = rod.localPosition;
                side.MainRodRestRot = rod.localRotation;
                side.MainRodRestDir = rod.parent.InverseTransformDirection(toCrosshead);
                side.MainRodLength = toCrosshead.magnitude;
                side.CrossheadRest = side.Crosshead.localPosition;

                // Guide runs along the body's (root's) longitudinal axis at crosshead height.
                Vector3 slideWorld = transform.forward;
                side.SlideDir = body.InverseTransformDirection(slideWorld).normalized;

                side.SlideMin = float.NegativeInfinity;
                side.SlideMax = float.PositiveInfinity;
                if (side.PistonSkirt != null)
                {
                    Bounds b = side.PistonSkirt.bounds; // body is unrotated in the prefab pose, so the AABB is the skirt's extent
                    float c = Vector3.Dot(b.center - side.Crosshead.position, slideWorld);
                    float e = Mathf.Abs(b.extents.x * slideWorld.x) + Mathf.Abs(b.extents.y * slideWorld.y) + Mathf.Abs(b.extents.z * slideWorld.z);
                    side.SlideMin = c - e + _skirtMargin;
                    side.SlideMax = c + e - _skirtMargin;
                }
            }

            side.Ready = true;
        }

        private void LateUpdate()
        {
            float dt = Time.deltaTime;
            Vector3 forward = transform.forward;

            foreach (Bogie bogie in _bogies)
            {
                if (bogie.WheelRestRot == null) continue;

                // Each pivot's own arc, signed along the body's heading; bogies travel different paths on curves.
                Vector3 delta = bogie.Pivot.position - bogie.LastPivotPos;
                bogie.LastPivotPos = bogie.Pivot.position;
                float step = delta.magnitude * Mathf.Sign(Vector3.Dot(delta, forward));
                if (Mathf.Abs(step) > _maxStepMeters) step = 0f;

                // The root moves on network ticks, not every frame, so the readable speed is smoothed.
                if (dt > 0f) bogie.SpeedMps = Mathf.Lerp(bogie.SpeedMps, step / dt, 1f - Mathf.Exp(-dt * 8f));
                bogie.AngleDegrees = Mathf.Repeat(bogie.AngleDegrees + step / bogie.TreadRadius * Mathf.Rad2Deg, 360f);

                Pose(bogie);
            }
        }

        // Positive angle about the wheel's local X = rim top moves forward = rolling forward.
        private void Pose(Bogie bogie)
        {
            for (int w = 0; w < bogie.Wheelsets.Length; w++)
                bogie.Wheelsets[w].localRotation = bogie.WheelRestRot[w] * Quaternion.AngleAxis(bogie.AngleDegrees, Vector3.right);

            foreach (Side side in bogie.Sides)
            {
                if (!side.Ready) continue;

                // Pin is rigid on the wheel (prefab pose = angle 0), plus this side's lead.
                float crank = bogie.AngleDegrees + side.PhaseLeadDegrees;
                Vector3 driverDelta = Vector3.zero;

                for (int i = 0; i < side.CrankPins.Length; i++)
                {
                    Transform pin = side.CrankPins[i];
                    Quaternion spin = Quaternion.AngleAxis(crank, side.PinAxisParent[i]);
                    Vector3 pos = side.PinAxle[i] + spin * (side.PinRestPos[i] - side.PinAxle[i]);
                    pin.localPosition = pos;
                    pin.localRotation = side.PinRestRot[i] * Quaternion.AngleAxis(crank, side.PinAxisLocal[i]);
                    if (i == bogie.DriverIndex) driverDelta = pos - side.PinRestPos[i];
                }

                // Coupling rod: all pins share a phase, so it is a pure translation (same parent as pins).
                if (side.CouplingRod != null)
                    side.CouplingRod.localPosition = side.CouplingRestPos + driverDelta;

                if (side.MainRod != null && side.Crosshead != null)
                    PoseMainRod(side, driverDelta);
            }
        }

        private void PoseMainRod(Side side, Vector3 driverDelta)
        {
            Transform rod = side.MainRod;
            rod.localPosition = side.MainRodRestPos + driverDelta;
            rod.localRotation = side.MainRodRestRot;

            Transform body = side.Crosshead.parent;
            Vector3 s0 = body.TransformPoint(side.CrossheadRest);
            Vector3 f = body.TransformDirection(side.SlideDir).normalized;
            Vector3 root = rod.position;

            // Solve |s0 + t*f - root| = L, taking the forward root (crosshead is always ahead of the pin).
            Vector3 d = s0 - root;
            float b = Vector3.Dot(d, f);
            float disc = b * b - d.sqrMagnitude + side.MainRodLength * side.MainRodLength;
            float t = disc >= 0f ? -b + Mathf.Sqrt(disc) : -b;
            t = Mathf.Clamp(t, side.SlideMin, side.SlideMax);

            Vector3 tip = s0 + f * t;
            Vector3 restDir = rod.parent.TransformDirection(side.MainRodRestDir);
            rod.rotation = Quaternion.FromToRotation(restDir, tip - root) * rod.rotation;
        }
    }
}
