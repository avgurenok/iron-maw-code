using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// What the owner's first-person clone (FirstPersonBody) borrows from the networked body: the arm tuning, the hand
    /// frames measured on the same rig, the item grip, the carry hug solver, and the pocket anchors following the clone.
    /// </summary>
    public partial class PlayerBodyAnimator
    {
        internal Vector3 ElbowHintLocal => _elbowHintLocal;
        internal Vector3 CarryElbowHintLocal => _carryElbowHintLocal;
        internal Vector3 LeftElbowHintLocal => _leftElbowHintLocal;
        internal float HandPositionWeight => _handPositionWeight;
        internal float MaxReachFactor => _maxReach;
        internal Quaternion HoldHandFrame => Quaternion.LookRotation(_holdKnuckles, _holdPalm);
        internal Quaternion RightHandFrameInBone => _handFrameInBone;
        internal Vector3 RightPalmFromWrist => _palmFromWrist;
        internal bool IsFrozen => _frozenState != null && _frozenState.IsFrozen;

        /// <summary>
        /// The item's grip point and frame in the world right now (its HandGrip child, else the default offset on the
        /// item root). Same grip the observed bodies use.
        /// </summary>
        internal void GetGripWorld(HeldItemBase item, out Vector3 point, out Quaternion frame)
        {
            ResolveGrip(item);
            if (_gripIsExplicit)
            {
                point = _gripTransform.position;
                frame = _gripTransform.rotation;
            }
            else
            {
                point = item.transform.TransformPoint(_defaultGripOffset);
                frame = item.transform.rotation;
            }
        }

        /// <summary>Left wrist goal and rotation for a palm point and hand frame (world), reach-clamped like the held action's.</summary>
        internal void SolveLeftGoal(Vector3 palm, Quaternion frame, Vector3 leftShoulder, float leftArmLength,
            out Vector3 wrist, out Quaternion rotation)
        {
            rotation = frame * Quaternion.Inverse(_leftHandFrameInBone);
            wrist = palm - rotation * _leftPalmFromWrist;
            wrist = leftShoulder + Vector3.ClampMagnitude(wrist - leftShoulder, leftArmLength * _maxReach);
        }

        /// <summary>
        /// Owner with a visible clone: pocket anchors (not the ear mount) follow the CLONE's bones every frame, smooth,
        /// instead of the 12 Hz networked body. Called by the clone after its update.
        /// </summary>
        internal void FollowCloneBones(Animator cloneAnimator)
        {
            for (int i = 0; i < _boneAnchors.Length; i++)
            {
                ref BoneAnchor entry = ref _boneAnchors[i];
                if (entry.Anchor == null || !entry.HasTarget || entry.Bone == HumanBodyBones.Head) continue;
                Transform bone = cloneAnimator.GetBoneTransform(entry.Bone);
                if (bone == null) continue;
                Quaternion frame = bone.rotation * entry.BoneToBodyAxes;
                entry.Anchor.SetPositionAndRotation(bone.position + frame * entry.OffsetInBodyAxes, frame * entry.RotationInBodyAxes);
            }
        }

        /// <summary>True when the owner's pocket anchors are driven by the clone (the 12 Hz blend must stand down).</summary>
        internal bool PocketsFollowClone => FirstPerson != null && FirstPerson.IsVisible;
    }
}
