using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Held actions (HeldActionClipSO via HeldItemBase.HeldAction) on the body: each key resolves to a grip point, item and
    /// hand frames, elbow hint and an optional left hand from its anchor (shoulder, chest, head, a target); the pose blends
    /// from the usual hold. Runs on every body in OnAnimatorIK (the owner's too, for its shadow and the Scene view).
    /// </summary>
    public partial class PlayerBodyAnimator
    {
        private struct ActionPose
        {
            public Vector3 Grip;     // hand grip point
            public Quaternion Item;  // hand grip frame
            public Vector3 ItemGrip; // the item's own grip point and frame (itemShift/itemTurn: slid in the fingers)
            public Quaternion ItemFrame;
            public Quaternion Hand;
            public Vector3 Elbow;
            public float LeftWeight;
            public Vector3 LeftPalm;
            public Quaternion LeftHand;
            public Vector3 LeftElbow;
        }

        /// <summary>The body frames a held action's anchors resolve against (the networked body's own, or the first-person clone's).</summary>
        internal struct ActionAnchors
        {
            public Transform Root;          // body root: the elbow hints are local to it
            public Quaternion Body;         // body yaw
            public float PitchDegrees;      // gaze pitch, + = down
            public Vector3 Shoulder;        // right shoulder
            public Vector3 Chest;           // chest after the look bend
            public Vector3 HeadPosition;    // head after the look bend
            public Quaternion HeadRotation; // head frame (body yaw * look turn)
        }

        private struct ActionLeft
        {
            public float Weight;
            public Vector3 Palm;
            public Quaternion Rotation;
            public Vector3 Elbow;
        }

        private const float ActionPitchClamp = 75f;

        // Left hand goal written in OnAnimatorIK, the bone turned after the update (as the right hand).
        private bool _actionLeftActive;
        private bool _hadActionLeft; // last IK pass had it: release the goal once
        private float _actionLeftWeight;
        private Quaternion _actionLeftRotation;
        private Vector3 _actionLeftPalm;

        /// <summary>The usual hold pose (from ComputeHoldPose) blended toward the item's held action, if one is showing.</summary>
        private void ApplyHeldAction(HeldItemBase item, Vector3 shoulder, ref Vector3 gripPoint, ref Quaternion gripFrame,
            ref Quaternion handFrame, ref Vector3 elbowHint, ref Vector3 itemGripPoint, ref Quaternion itemGripFrame)
        {
            HeldActionRunner runner = item.HeldAction;
            if (runner == null || !runner.TryGetPose(out HeldActionClipSO clip, out float time, out float weight)) return;
            clip.Sample(time, out int from, out int to, out float s, out float tremor);
            if (to < 0) return;

            var rest = new ActionPose
            {
                Grip = itemGripPoint, Item = itemGripFrame, Hand = handFrame, Elbow = elbowHint,
                ItemGrip = itemGripPoint, ItemFrame = itemGripFrame, LeftHand = Quaternion.identity,
            };
            // The hand holds the item: off the rest pose it keeps the usual grip relative to the item.
            Quaternion handInGrip = Quaternion.Inverse(gripFrame) * handFrame;

            HeadFrame(shoulder, out Vector3 headPosition, out Quaternion headRotation);
            var anchors = new ActionAnchors
            {
                Root = transform, Body = transform.rotation, PitchDegrees = _state.Pitch, Shoulder = shoulder,
                Chest = ChestPosition(shoulder), HeadPosition = headPosition, HeadRotation = headRotation,
            };
            ActionPose a = ResolveActionKey(item, clip.Key(from), rest, handInGrip, anchors);
            ActionPose b = ResolveActionKey(item, clip.Key(to), rest, handInGrip, anchors);
            Vector3 shake = transform.rotation * HeldActionClipSO.Tremor(time, tremor, clip.TremorHz);

            Vector3 grip = Vector3.LerpUnclamped(a.Grip, b.Grip, s) + shake;
            Vector3 itemGrip = Vector3.LerpUnclamped(a.ItemGrip, b.ItemGrip, s) + shake;
            gripPoint = Vector3.LerpUnclamped(rest.Grip, grip, weight);
            itemGripPoint = Vector3.LerpUnclamped(rest.ItemGrip, itemGrip, weight);
            gripFrame = Quaternion.SlerpUnclamped(rest.Item, Quaternion.SlerpUnclamped(a.Item, b.Item, s), weight);
            itemGripFrame = Quaternion.SlerpUnclamped(rest.ItemFrame, Quaternion.SlerpUnclamped(a.ItemFrame, b.ItemFrame, s), weight);
            handFrame = Quaternion.SlerpUnclamped(rest.Hand, Quaternion.SlerpUnclamped(a.Hand, b.Hand, s), weight);
            elbowHint = Vector3.Lerp(rest.Elbow, Vector3.LerpUnclamped(a.Elbow, b.Elbow, s), weight);

            // Left hand: a rest key has weight 0, so it eases in from where the other key puts it.
            if (_leftHand == null || !ComposeLeft(a, b, s, shake, weight, out ActionLeft left)) return;
            _actionLeftActive = true;
            _actionLeftWeight = left.Weight;
            _actionLeftPalm = left.Palm;
            _actionLeftRotation = left.Rotation;
            _actionLeftElbow = left.Elbow;
        }

        // Left hand of a held action between two keys: a rest key has weight 0, so it eases in from where the other key puts it.
        private bool ComposeLeft(in ActionPose a, in ActionPose b, float s, Vector3 shake, float weight, out ActionLeft left)
        {
            left = default;
            float leftWeight = Mathf.Clamp01(Mathf.LerpUnclamped(a.LeftWeight, b.LeftWeight, s)) * weight;
            if (leftWeight <= 0f) return false;
            ActionPose leftFrom = a.LeftWeight > 0f ? a : b;
            ActionPose leftTo = b.LeftWeight > 0f ? b : a;
            left.Weight = leftWeight;
            left.Palm = Vector3.LerpUnclamped(leftFrom.LeftPalm, leftTo.LeftPalm, s) + shake;
            left.Rotation = Quaternion.SlerpUnclamped(leftFrom.LeftHand, leftTo.LeftHand, s) * Quaternion.Inverse(_leftHandFrameInBone);
            left.Elbow = Vector3.LerpUnclamped(leftFrom.LeftElbow, leftTo.LeftElbow, s);
            return true;
        }

        /// <summary>
        /// The left hand of the item's running held action resolved against another body's frames (the owner's first-person
        /// clone): wrist goal (reach-clamped), wrist rotation, elbow goal and the key blend weight. False without a left hand.
        /// </summary>
        internal bool TryActionLeftHand(HeldItemBase item, in ActionAnchors anchors, Vector3 leftShoulder, float leftArmLength,
            out Vector3 wrist, out Quaternion rotation, out Vector3 elbow, out float weight)
        {
            wrist = elbow = default;
            rotation = Quaternion.identity;
            weight = 0f;
            HeldActionRunner runner = item.HeldAction;
            if (runner == null || !runner.TryGetPose(out HeldActionClipSO clip, out float time, out float poseWeight)) return false;
            clip.Sample(time, out int from, out int to, out float s, out float tremor);
            if (to < 0) return false;

            var rest = new ActionPose { Item = Quaternion.identity, Hand = Quaternion.identity, ItemFrame = Quaternion.identity, LeftHand = Quaternion.identity };
            ActionPose a = ResolveActionKey(item, clip.Key(from), rest, Quaternion.identity, anchors);
            ActionPose b = ResolveActionKey(item, clip.Key(to), rest, Quaternion.identity, anchors);
            Vector3 shake = anchors.Body * HeldActionClipSO.Tremor(time, tremor, clip.TremorHz);
            if (!ComposeLeft(a, b, s, shake, poseWeight, out ActionLeft left)) return false;

            wrist = left.Palm - left.Rotation * _leftPalmFromWrist;
            wrist = leftShoulder + Vector3.ClampMagnitude(wrist - leftShoulder, leftArmLength * _maxReach);
            rotation = left.Rotation;
            elbow = left.Elbow;
            weight = left.Weight;
            return true;
        }

        private Vector3 _actionLeftElbow;

        private ActionPose ResolveActionKey(HeldItemBase item, HeldActionKey key, in ActionPose rest, Quaternion handInGrip,
            in ActionAnchors anchors)
        {
            Vector3 shoulder = anchors.Shoulder;
            Transform root = anchors.Root;
            if (key == null || key.thirdPerson.anchor == HeldActionAnchor.Rest) return rest;
            HeldActionThirdPerson tp = key.thirdPerson;

            Quaternion body = anchors.Body;
            Quaternion pitch = Quaternion.Euler(Mathf.Clamp(anchors.PitchDegrees, -ActionPitchClamp, ActionPitchClamp) * tp.pitchFollow, 0f, 0f);
            Vector3 origin;
            Quaternion axes;
            switch (tp.anchor)
            {
                case HeldActionAnchor.Chest:
                    origin = anchors.Chest;
                    axes = body * pitch;
                    break;
                case HeldActionAnchor.Head:
                    origin = anchors.HeadPosition;
                    axes = anchors.HeadRotation;
                    break;
                case HeldActionAnchor.Target when item.TryGetHeldActionTarget(out Vector3 target):
                    origin = target;
                    Vector3 toTarget = target - shoulder;
                    axes = toTarget.sqrMagnitude > 1e-4f ? Quaternion.LookRotation(toTarget, Vector3.up) : body * pitch;
                    break;
                default: // Body, or Target without a target
                    origin = shoulder;
                    axes = body * pitch;
                    break;
            }

            Quaternion itemFrame = axes * Quaternion.Euler(tp.itemEuler);
            Vector3 grip = origin + axes * tp.position;
            Vector3 elbow = rest.Elbow;
            if (tp.elbowHint != Vector3.zero)
            {
                elbow = root.TransformPoint(tp.elbowHint);
                // Head anchor: the elbow swings with the head too (the hand stays at the lips when looking up/down).
                if (tp.anchor == HeldActionAnchor.Head)
                    elbow = shoulder + axes * Quaternion.Inverse(body) * (elbow - shoulder);
            }
            var pose = new ActionPose
            {
                Grip = grip,
                Item = itemFrame,
                ItemGrip = grip + axes * tp.itemShift,
                ItemFrame = itemFrame * Quaternion.Euler(tp.itemTurn),
                Hand = itemFrame * handInGrip * Quaternion.Euler(tp.handEuler),
                Elbow = elbow,
                LeftWeight = tp.leftWeight,
                LeftPalm = origin + axes * tp.leftPosition,
                LeftHand = axes * Quaternion.Euler(tp.leftHandEuler),
                LeftElbow = root.TransformPoint(tp.leftElbowHint == Vector3.zero ? _leftElbowHintLocal : tp.leftElbowHint),
            };
            return pose;
        }

        private Vector3 ChestPosition(Vector3 fallback)
        {
            if (_chest == null) return fallback;
            return _hasFinalHead ? transform.TransformPoint(_finalChestLocal) : _chest.position;
        }

        /// <summary>
        /// Head bone after the look-at bend of spine and neck. Here the head bone is still the animated pose without look-at
        /// (measured ~2 deg vs ~13 deg after the update), so the bend is the last tick's final head against this pre-look-at
        /// head. At a level gaze the bend is ~0 and a tuned pose is exact.
        /// </summary>
        private void HeadFrame(Vector3 fallback, out Vector3 position, out Quaternion rotation)
        {
            Quaternion bodyYaw = transform.rotation;
            if (_head == null)
            {
                position = fallback;
                rotation = bodyYaw;
                return;
            }
            Quaternion headTurn = Quaternion.identity;
            position = _head.position;
            if (_hasFinalHead)
            {
                Quaternion preInBody = Quaternion.Inverse(bodyYaw) * _head.rotation;
                Quaternion bend = _finalHeadInBody * Quaternion.Inverse(preInBody);
                headTurn = Quaternion.SlerpUnclamped(Quaternion.identity, bend, _headAnchorFollow);
                position = Vector3.LerpUnclamped(_head.position, transform.TransformPoint(_finalHeadLocal), _headAnchorFollow);
            }
            rotation = bodyYaw * headTurn;
        }

        /// <summary>Left hand IK for a held action; releases it the step after the action stops wanting it.</summary>
        private void ApplyActionLeftHand(bool hadLeft)
        {
            if (!_actionLeftActive)
            {
                if (!hadLeft) return;
                _animator.SetIKPositionWeight(AvatarIKGoal.LeftHand, 0f);
                _animator.SetIKRotationWeight(AvatarIKGoal.LeftHand, 0f);
                _animator.SetIKHintPositionWeight(AvatarIKHint.LeftElbow, 0f);
                return;
            }
            Vector3 wrist = _actionLeftPalm - _actionLeftRotation * _leftPalmFromWrist;
            Vector3 fromShoulder = wrist - _leftShoulder.position;
            wrist = _leftShoulder.position + Vector3.ClampMagnitude(fromShoulder, _leftArmLength * _maxReach);
            float w = _actionLeftWeight * _handWeight;
            _animator.SetIKPositionWeight(AvatarIKGoal.LeftHand, w * _handPositionWeight);
            _animator.SetIKRotationWeight(AvatarIKGoal.LeftHand, 0f);
            _animator.SetIKPosition(AvatarIKGoal.LeftHand, wrist);
            _animator.SetIKHintPositionWeight(AvatarIKHint.LeftElbow, w);
            _animator.SetIKHintPosition(AvatarIKHint.LeftElbow, _actionLeftElbow);
        }

        /// <summary>After the animator update: the left wrist turned directly (humanoid IK rotation twists it).</summary>
        private void TurnActionLeftHand()
        {
            if (_actionLeftActive && _leftHand != null)
                _leftHand.rotation = Quaternion.Slerp(_leftHand.rotation, _actionLeftRotation, _actionLeftWeight * _handWeight);
        }

#if UNITY_EDITOR
        /// <summary>
        /// Scene view tuning aid (ShowOwnBodyInSceneView): the own body poses its hand for the held item, but the item itself
        /// stays the first-person viewmodel. Draws it where observers see it, plus the left palm goal.
        /// </summary>
        private void OnDrawGizmos()
        {
            if (!Application.isPlaying || _sync == null || !_sync.IsLocalOwner || !_handIkActive) return;
            HeldItemBase item = _sync.ResolveHandItem();
            if (item == null) return;
            Gizmos.color = new Color(1f, 0.6f, 0.1f, 1f);
            Matrix4x4 itemAtBody = Matrix4x4.TRS(_remoteItemPosition, _remoteItemRotation, item.transform.lossyScale);
            Matrix4x4 worldToItem = item.transform.worldToLocalMatrix;
            foreach (MeshFilter mf in item.GetComponentsInChildren<MeshFilter>())
            {
                if (mf.sharedMesh == null) continue;
                Gizmos.matrix = itemAtBody * worldToItem * mf.transform.localToWorldMatrix;
                Gizmos.DrawWireMesh(mf.sharedMesh);
            }
            Gizmos.matrix = Matrix4x4.identity;
            Gizmos.DrawWireSphere(_handGoal, 0.02f);
            if (_actionLeftActive)
            {
                Gizmos.color = Color.cyan;
                Gizmos.DrawWireSphere(_actionLeftPalm, 0.02f);
            }
        }
#endif
    }
}
