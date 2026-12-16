using System;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Plays HeldActionClipSO timelines for one held item, on every machine. Local and deterministic: the owner starts it
    /// on input, observers on the item's start RPC, and the same time gives the same pose, beat and tremor everywhere.
    /// Ending or aborting fades back to the usual hold from the pose it stopped at. HeldItemBase applies the first-person
    /// pose (ResolveHoldPose); PlayerBodyAnimator reads TryGetPose for the observed body.
    /// The editor preview (HeldActionPreview) overrides any runner that owns the previewed clip.
    /// </summary>
    public sealed class HeldActionRunner
    {
        private readonly HeldActionClipSO[] _clips;

        private HeldActionClipSO _clip;
        private float _time;
        private bool _playing;
        private float _returnWeight; // 1 -> 0 after an end/abort, the pose frozen at _time

        public HeldActionRunner(params HeldActionClipSO[] clips) => _clips = clips ?? Array.Empty<HeldActionClipSO>();

        public HeldActionClipSO Clip => _clip;
        public bool IsPlaying => _playing;
        public float Time => _time;
        public float Duration => _clip != null ? _clip.Duration : 0f;
        public float Progress01 => _clip != null && _clip.Duration > 0f ? Mathf.Clamp01(_time / _clip.Duration) : 0f;

        /// <summary>Starts a clip from startTime (an observer may pass a known delay).</summary>
        public void Play(HeldActionClipSO clip, float startTime = 0f)
        {
            if (clip == null)
            {
                Debug.LogError("[HeldAction] Play with no clip.");
                return;
            }
            _clip = clip;
            _time = Mathf.Max(0f, startTime);
            _playing = true;
            _returnWeight = 0f;
        }

        /// <summary>Abort: back to the usual hold from the current pose (instant: snap there).</summary>
        public void Stop(bool instant = false)
        {
            if (!_playing && _returnWeight <= 0f) return;
            _playing = false;
            _returnWeight = instant || _clip == null ? 0f : 1f;
        }

        /// <summary>
        /// Advances the timeline; onBeat(beat, iteration) fires for every key reached this frame. True on the frame the
        /// timeline completes (the return starts then).
        /// </summary>
        public bool Tick(float deltaTime, Action<string, int> onBeat = null)
        {
            if (_clip == null) return false;
            if (!_playing)
            {
                if (_returnWeight > 0f)
                    _returnWeight = Mathf.MoveTowards(_returnWeight, 0f, deltaTime / _clip.ReturnDuration);
                return false;
            }

            float previous = _time;
            _time += deltaTime;
            float duration = _clip.Duration;
            _clip.BeatsBetween(previous, Mathf.Min(_time, duration), onBeat);
            if (_time < duration) return false;

            _time = duration;
            _playing = false;
            _returnWeight = 1f;
            return true;
        }

        /// <summary>Clip, time and weight of the pose to show now (preview first); false = the usual hold.</summary>
        public bool TryGetPose(out HeldActionClipSO clip, out float time, out float weight)
        {
            if (HeldActionPreview.TryGet(_clips, out clip, out time))
            {
                weight = 1f;
                return true;
            }
            clip = _clip;
            time = _time;
            weight = _playing ? 1f : _returnWeight;
            return clip != null && weight > 0f;
        }

        /// <summary>First-person pose in CameraRoot space over the item's usual hold (HeldItemBase.ResolveHoldPose).</summary>
        public void ApplyFirstPerson(ref Vector3 position, ref Quaternion rotation, ref float swayScale)
        {
            if (!TryGetPose(out HeldActionClipSO clip, out float time, out float weight)) return;
            clip.Sample(time, out int from, out int to, out float s, out float linear, out float tremor);
            if (to < 0) return;

            Vector3 restPosition = position;
            Quaternion restRotation = rotation;
            float restSway = swayScale;
            Resolve(clip.Key(from), restPosition, restRotation, restSway, out Vector3 p0, out Quaternion r0, out float w0);
            Resolve(clip.Key(to), restPosition, restRotation, restSway, out Vector3 p1, out Quaternion r1, out float w1);

            // First-person fine tuning (all neutral by default): own easing and a mid-move detour for the move into 'to'.
            Eases(clip, from, to, s, linear, out float sPosition, out float sRotation);
            Vector3 detour = Vector3.zero;
            Quaternion detourTurn = Quaternion.identity;
            HeldActionKey toKey = clip.Key(to);
            if (toKey != null && !toKey.firstPerson.rest && from != to)
            {
                float bulge = Mathf.Sin(Mathf.PI * linear);
                detour = toKey.firstPerson.arc * bulge;
                if (toKey.firstPerson.arcEuler != Vector3.zero) detourTurn = Quaternion.Euler(toKey.firstPerson.arcEuler * bulge);
            }
            HeldActionKey fromKey = clip.Key(from);
            float extraFrom = fromKey != null && !fromKey.firstPerson.rest ? fromKey.firstPerson.tremorExtra : 0f;
            float extraTo = toKey != null && !toKey.firstPerson.rest ? toKey.firstPerson.tremorExtra : 0f;
            tremor += Mathf.Lerp(extraFrom, extraTo, linear);

            Vector3 pose = Vector3.LerpUnclamped(p0, p1, sPosition) + detour
                + HeldActionClipSO.Tremor(time, tremor, clip.TremorHz);
            position = Vector3.LerpUnclamped(restPosition, pose, weight);
            rotation = Quaternion.SlerpUnclamped(restRotation,
                Quaternion.SlerpUnclamped(r0, r1, sRotation) * detourTurn, weight);
            swayScale = Mathf.Lerp(restSway, Mathf.LerpUnclamped(w0, w1, s), weight);
        }

        /// <summary>Easing of the move into 'to': shared by default, the key's own position/rotation ease when ownEase is on.</summary>
        private static void Eases(HeldActionClipSO clip, int from, int to, float s, float linear, out float position, out float rotation)
        {
            position = rotation = s;
            HeldActionKey key = clip.Key(to);
            if (key == null || key.firstPerson.rest || from == to || !key.firstPerson.ownEase) return;
            position = HeldActionClipSO.Ease(key.firstPerson.positionEase, key.firstPerson.positionCurve, linear);
            rotation = HeldActionClipSO.Ease(key.firstPerson.rotationEase, key.firstPerson.rotationCurve, linear);
        }

        /// <summary>The right hand apart from the item (first person): the clone's hand sits on the grip of the item WITHOUT these.</summary>
        public struct FirstPersonHand
        {
            public Vector3 ItemShift;      // item slid in the fingers, CameraRoot axes (world: rotate by the camera)
            public Quaternion ItemTurn;    // item turned in the fingers, item axes
            public Vector3 HandShift;      // palm moved from the grip, CameraRoot axes
            public Quaternion HandTurn;    // extra wrist turn, relative to the item
            public Vector3 Elbow;          // body-local elbow hint (the default when no key sets one)
            public bool LeftOwned;         // the clip drives the left hand in first person (HasFirstPersonLeft)
            public bool HasLeft;
            public float LeftWeight;
            public Vector3 LeftPalm;       // CameraRoot space
            public Quaternion LeftHand;    // CameraRoot axes
            public Vector3 LeftElbow;      // body local
        }

        /// <summary>First-person hand detail of the pose showing now; false = nothing (usual hands).</summary>
        public bool TryGetFirstPersonHand(Vector3 defaultElbow, Vector3 defaultLeftElbow, out FirstPersonHand hand)
        {
            hand = new FirstPersonHand
            {
                ItemTurn = Quaternion.identity, HandTurn = Quaternion.identity, Elbow = defaultElbow,
                LeftHand = Quaternion.identity, LeftElbow = defaultLeftElbow,
            };
            if (!TryGetPose(out HeldActionClipSO clip, out float time, out float weight)) return false;
            clip.Sample(time, out int from, out int to, out float s, out float linear, out float _);
            if (to < 0) return false;
            Eases(clip, from, to, s, linear, out float sPosition, out float sRotation);
            hand.LeftOwned = clip.HasFirstPersonLeft;

            ReadDetail(clip.Key(from), defaultElbow, defaultLeftElbow, out Detail a);
            ReadDetail(clip.Key(to), defaultElbow, defaultLeftElbow, out Detail b);

            hand.ItemShift = Vector3.LerpUnclamped(a.ItemShift, b.ItemShift, sPosition) * weight;
            hand.HandShift = Vector3.LerpUnclamped(a.HandShift, b.HandShift, sPosition) * weight;
            hand.ItemTurn = Quaternion.SlerpUnclamped(Quaternion.identity, Quaternion.SlerpUnclamped(a.ItemTurn, b.ItemTurn, sRotation), weight);
            hand.HandTurn = Quaternion.SlerpUnclamped(Quaternion.identity, Quaternion.SlerpUnclamped(a.HandTurn, b.HandTurn, sRotation), weight);
            hand.Elbow = Vector3.Lerp(defaultElbow, Vector3.LerpUnclamped(a.Elbow, b.Elbow, s), weight);

            // Left hand: a key without it has weight 0, so it eases in from where the other key puts it.
            float leftWeight = Mathf.Clamp01(Mathf.LerpUnclamped(a.LeftWeight, b.LeftWeight, s)) * weight;
            if (leftWeight > 0f)
            {
                Detail leftFrom = a.LeftWeight > 0f ? a : b;
                Detail leftTo = b.LeftWeight > 0f ? b : a;
                hand.HasLeft = true;
                hand.LeftWeight = leftWeight;
                hand.LeftPalm = Vector3.LerpUnclamped(leftFrom.LeftPalm, leftTo.LeftPalm, s);
                hand.LeftHand = Quaternion.SlerpUnclamped(leftFrom.LeftHand, leftTo.LeftHand, s);
                hand.LeftElbow = Vector3.LerpUnclamped(leftFrom.LeftElbow, leftTo.LeftElbow, s);
            }
            return true;
        }

        private struct Detail
        {
            public Vector3 ItemShift, HandShift, Elbow, LeftPalm, LeftElbow;
            public Quaternion ItemTurn, HandTurn, LeftHand;
            public float LeftWeight;
        }

        private static void ReadDetail(HeldActionKey key, Vector3 defaultElbow, Vector3 defaultLeftElbow, out Detail d)
        {
            d = new Detail
            {
                ItemTurn = Quaternion.identity, HandTurn = Quaternion.identity, LeftHand = Quaternion.identity,
                Elbow = defaultElbow, LeftElbow = defaultLeftElbow,
            };
            if (key == null || key.firstPerson.rest) return;
            HeldActionFirstPerson fp = key.firstPerson;
            d.ItemShift = fp.itemShift;
            d.HandShift = fp.handShift;
            d.ItemTurn = Quaternion.Euler(fp.itemTurn);
            d.HandTurn = Quaternion.Euler(fp.handEuler);
            if (fp.elbowHint != Vector3.zero) d.Elbow = fp.elbowHint;
            d.LeftWeight = fp.leftWeight;
            d.LeftPalm = fp.leftPosition;
            d.LeftHand = Quaternion.Euler(fp.leftHandEuler);
            if (fp.leftElbowHint != Vector3.zero) d.LeftElbow = fp.leftElbowHint;
        }

        private static void Resolve(HeldActionKey key, Vector3 restPosition, Quaternion restRotation, float restSway,
            out Vector3 position, out Quaternion rotation, out float sway)
        {
            if (key == null || key.firstPerson.rest)
            {
                position = restPosition;
                rotation = restRotation;
                sway = restSway;
                return;
            }
            position = key.firstPerson.position + key.firstPerson.itemShift;
            rotation = restRotation * Quaternion.Euler(key.firstPerson.euler) * Quaternion.Euler(key.firstPerson.itemTurn);
            sway = key.firstPerson.sway;
        }
    }

    /// <summary>
    /// Editor tuning: shows a clip at a fixed time (scrub) or looping on every item in this process that owns it, the
    /// viewmodel and observed bodies alike. Set by the clip's inspector in Play Mode; inert in builds.
    /// </summary>
    [AutoStaticsCleanup]
    public static partial class HeldActionPreview
    {
        public static HeldActionClipSO Clip;
        public static bool Loop;
        public static float Time;
        /// <summary>Pause between loop passes (s).</summary>
        public static float LoopPause;

        public static bool TryGet(HeldActionClipSO[] owned, out HeldActionClipSO clip, out float time)
        {
            clip = null;
            time = 0f;
#if UNITY_EDITOR
            if (Clip == null || Array.IndexOf(owned, Clip) < 0) return false;
            clip = Clip;
            float duration = Clip.Duration;
            time = Loop ? Mathf.Repeat(UnityEngine.Time.time, duration + Mathf.Max(0f, LoopPause)) : Time;
            time = Mathf.Min(time, duration);
            return true;
#else
            return false;
#endif
        }
    }
}
