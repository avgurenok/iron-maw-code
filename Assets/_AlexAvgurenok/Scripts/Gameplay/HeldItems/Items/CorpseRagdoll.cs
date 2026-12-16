using Unity.Scripting.LifecycleManagement;
using System.Collections.Generic;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Local corpse ragdoll. The pelvis is a kinematic anchor parented to the item root; other bones are
    /// Rigidbodies on CharacterJoints hanging off it. The network (or the carrier's hand) moves the root and
    /// each machine simulates the limbs locally, so it costs zero traffic.
    /// The pelvis is deliberately NOT jointed to the root: jointed bones kept tugging the capsule so it never
    /// came to rest, and TrainRelativeSync could not seat it nor sleep mode put it to sleep.
    /// While the item is dormant (sleep mode may disable colliders) bones freeze kinematically in place,
    /// otherwise they would fall through the floor; on wake they go limp again.
    /// </summary>
    [DefaultExecutionOrder(200)]
    public partial class CorpseRagdoll : MonoBehaviour
    {
        [SerializeField] private HeldItemBase _item;
        [SerializeField] private Rigidbody _anchorBone;
        [SerializeField] private Rigidbody[] _bones;

        [Header("Ground Grip")]
        [Tooltip("Friction of the root capsule and bone colliders. Without it corpses skate after a blow.")]
        [SerializeField] private float _friction = 1f;
        [Tooltip("Root capsule angular damping: a lying capsule otherwise rolls like a log.")]
        [SerializeField] private float _rootAngularDamping = 6f;
        [SerializeField] private float _rootLinearDamping = 0.6f;
        [SerializeField] private float _boneLinearDamping = 0.5f;

        private bool _frozen;
        private bool _poseLocked;

        // Train frame carry: limbs are world-space bodies, the root rides a car anchor. Without moving
        // the limbs with the car they trail behind at train speed and stretch the joints.
        private TrainRelativeSync _trainSync;
        private Transform _rideAnchor;
        private Vector3 _prevAnchorPos;
        private Quaternion _prevAnchorRot;
        [AutoStaticsCleanup]
        private static PhysicsMaterial _gripMaterial;

        /// <summary>Kinematic skeleton anchor (pelvis). PlayerCorpse poses it as a statue.</summary>
        public Transform AnchorBone => _anchorBone != null ? _anchorBone.transform : null;

        /// <summary>Death by heat loss: all bones become kinematic forever. Statues never thaw.</summary>
        public void LockPose()
        {
            _poseLocked = true;
            foreach (Rigidbody bone in _bones)
            {
                if (bone == null || bone == _anchorBone) continue;
                if (!bone.isKinematic)
                {
                    bone.linearVelocity = Vector3.zero;
                    bone.angularVelocity = Vector3.zero;
                }
                bone.isKinematic = true;
            }
        }

        private void Awake()
        {
            // Root capsule and bones overlap by design, as do hip/shoulder capsules; self-collision would jitter forever.
            var own = new List<Collider>(_item.GetComponents<Collider>());
            foreach (Rigidbody bone in _bones)
            {
                if (bone == null) continue;
                bone.solverIterations = 12;
                bone.linearDamping = Mathf.Max(bone.linearDamping, _boneLinearDamping);
                own.AddRange(bone.GetComponents<Collider>());
            }

            if (_gripMaterial == null)
                _gripMaterial = new PhysicsMaterial("CorpseGrip")
                {
                    staticFriction = _friction,
                    dynamicFriction = _friction,
                    bounciness = 0f,
                    frictionCombine = PhysicsMaterialCombine.Maximum,
                    bounceCombine = PhysicsMaterialCombine.Minimum,
                };
            foreach (Collider c in own)
                if (!c.isTrigger) c.sharedMaterial = _gripMaterial;

            if (_item.TryGetComponent(out Rigidbody root))
            {
                root.angularDamping = Mathf.Max(root.angularDamping, _rootAngularDamping);
                root.linearDamping = Mathf.Max(root.linearDamping, _rootLinearDamping);
            }
            _trainSync = _item.GetComponent<TrainRelativeSync>();
            for (int i = 0; i < own.Count; i++)
                for (int j = i + 1; j < own.Count; j++)
                    Physics.IgnoreCollision(own[i], own[j]);
        }

        private void FixedUpdate()
        {
            if (_poseLocked) return;
            CarryLimbsWithTrain();
            bool shouldFreeze = _item.IsDormant;
            if (shouldFreeze == _frozen) return;
            _frozen = shouldFreeze;

            foreach (Rigidbody bone in _bones)
            {
                if (bone == null || bone == _anchorBone) continue;
                if (shouldFreeze)
                {
                    bone.linearVelocity = Vector3.zero;
                    bone.angularVelocity = Vector3.zero;
                    bone.isKinematic = true;
                }
                else
                {
                    bone.isKinematic = false;
                    bone.WakeUp();
                }
            }
        }

        /// <summary>
        /// Applies the car anchor's per-step motion to every limb as a teleport, so limbs only simulate
        /// relative to the car. Velocities are rotated with the car too. Interpolation is off while riding:
        /// it would render limbs one physics step behind a root that moves several decimeters per step.
        /// </summary>
        private void CarryLimbsWithTrain()
        {
            Transform anchor = _trainSync != null && !_item.IsHeld.Value ? _trainSync.RidingAnchor : null;
            if (anchor != _rideAnchor)
            {
                bool riding = anchor != null;
                foreach (Rigidbody bone in _bones)
                    if (bone != null && bone != _anchorBone)
                        bone.interpolation = riding ? RigidbodyInterpolation.None : RigidbodyInterpolation.Interpolate;
                _rideAnchor = anchor;
                if (riding)
                {
                    _prevAnchorPos = anchor.position;
                    _prevAnchorRot = anchor.rotation;
                }
                return;
            }
            if (anchor == null) return;

            Vector3 anchorPos = anchor.position;
            Quaternion anchorRot = anchor.rotation;
            Quaternion rotDelta = anchorRot * Quaternion.Inverse(_prevAnchorRot);
            bool moved = (anchorPos - _prevAnchorPos).sqrMagnitude > 1e-10f || Quaternion.Angle(rotDelta, Quaternion.identity) > 0.001f;
            if (moved)
            {
                foreach (Rigidbody bone in _bones)
                {
                    if (bone == null || bone == _anchorBone || bone.isKinematic) continue;
                    bone.position = anchorPos + rotDelta * (bone.position - _prevAnchorPos);
                    bone.rotation = rotDelta * bone.rotation;
                    bone.linearVelocity = rotDelta * bone.linearVelocity;
                    bone.angularVelocity = rotDelta * bone.angularVelocity;
                }
            }
            _prevAnchorPos = anchorPos;
            _prevAnchorRot = anchorRot;
        }
    }
}
