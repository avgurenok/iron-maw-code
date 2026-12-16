using System;
using System.Collections.Generic;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    public enum HeldActionEase : byte
    {
        Smooth,  // smoothstep: controlled, clinical
        EaseIn,  // accelerates: a thrust, a jab
        EaseOut, // decelerates: a reach that settles
        Linear,
        Back,    // overshoots a little and settles: a snappy hit
        Custom,  // the key's own curve
    }

    /// <summary>Where a third-person key's grip point and axes come from.</summary>
    public enum HeldActionAnchor : byte
    {
        Rest,   // the item's usual hold off the right shoulder (fields ignored)
        Body,   // right shoulder, body yaw axes (+ pitch follow)
        Chest,  // chest bone after the look bend, body yaw axes (+ pitch follow)
        Head,   // head bone after the look bend, turns with the head: lips, face, neck
        Target, // the action's target point (a teammate's chest), axes aimed from the right shoulder at it
    }

    [Serializable]
    public struct HeldActionFirstPerson
    {
        [Tooltip("Keep the item's usual in-hand pose (the fields below are ignored).")]
        public bool rest;
        [Tooltip("Item root in CameraRoot space (m): x right, y up, z forward. The usual hold is the item's _holdOffset.")]
        public Vector3 position;
        [Tooltip("Item rotation in CameraRoot space (deg), relative to its authored hold rotation (0 = as held).")]
        public Vector3 euler;
        [Tooltip("Sway and bob left at this pose: 1 = free hand, 0 = locked to the camera.")]
        [Range(0f, 1f)] public float sway;

        // Fine tuning, first person only. Every default (zero / off) leaves the pose exactly as it was.
        [Tooltip("Fine tuning: the move INTO this key gets its own position/rotation easing instead of the key's shared ease (the third person keeps the shared one).")]
        public bool ownEase;
        [Tooltip("Own ease: how the item travels (position).")]
        public HeldActionEase positionEase;
        [Tooltip("Own ease, Custom: 0..1 time to 0..1 progress for the position (may overshoot).")]
        public AnimationCurve positionCurve;
        [Tooltip("Own ease: how the item turns (rotation). Lets the turn lead or lag behind the travel.")]
        public HeldActionEase rotationEase;
        [Tooltip("Own ease, Custom: 0..1 time to 0..1 progress for the rotation (may overshoot).")]
        public AnimationCurve rotationCurve;
        [Tooltip("Detour mid-move into this key (m, CameraRoot axes): peaks halfway, zero at both ends. Bends a straight path into an arc.")]
        public Vector3 arc;
        [Tooltip("Extra turn mid-move into this key (deg, same axes as euler): peaks halfway, zero at both ends. A wrist flick.")]
        public Vector3 arcEuler;
        [Tooltip("Extra hand tremor at this key in the first person only (m), added to the key's tremor.")]
        [Min(0f)] public float tremorExtra;

        // Item and hands apart, like the third person's Item / Hand blocks. The hand holds the pose above (position/euler);
        // the item may slide and turn in the fingers. Zero = as before. Not blended over rest keys.
        [Tooltip("Item slid in the fingers from the pose above (m, CameraRoot axes); the right hand stays where it was.")]
        public Vector3 itemShift;
        [Tooltip("Item turned in the fingers (deg, item axes, pivot = item root); the right hand keeps the pose above.")]
        public Vector3 itemTurn;
        [Tooltip("Right palm moved from the item's grip (m, CameraRoot axes); the item stays.")]
        public Vector3 handShift;
        [Tooltip("Extra right wrist turn relative to the item (deg); 0 = the usual grip.")]
        public Vector3 handEuler;
        [Tooltip("Right elbow hint (m, body local); zero = the usual hint.")]
        public Vector3 elbowHint;

        [Tooltip("Left hand IK weight at this key. Once any key of the clip has it above 0, the clone's left hand follows these first-person keys instead of the third-person ones.")]
        [Range(0f, 1f)] public float leftWeight;
        [Tooltip("Left palm point (m, CameraRoot axes, from the camera).")]
        public Vector3 leftPosition;
        [Tooltip("Left hand in CameraRoot axes (deg): 0 = knuckles forward, palm up.")]
        public Vector3 leftHandEuler;
        [Tooltip("Left elbow hint (m, body local); zero = the usual left hint.")]
        public Vector3 leftElbowHint;
    }

    [Serializable]
    public struct HeldActionThirdPerson
    {
        public HeldActionAnchor anchor;
        [Tooltip("Grip (palm) point from the anchor (m), anchor axes: x right, y up, z forward. Target: from the target point.")]
        public Vector3 position;
        [Tooltip("Item (grip) rotation in anchor axes (deg). The hand turns with it: it holds the item.")]
        public Vector3 itemEuler;
        [Tooltip("Item slid in the fingers from the grip (m), anchor axes; the hand stays (a filter on the lips).")]
        public Vector3 itemShift;
        [Tooltip("Item turned in the fingers (deg), item axes; the hand keeps itemEuler.")]
        public Vector3 itemTurn;
        [Tooltip("Extra wrist turn relative to the item (deg); 0 = the usual grip.")]
        public Vector3 handEuler;
        [Tooltip("Right elbow hint, body local (m); zero = the usual hint.")]
        public Vector3 elbowHint;
        [Tooltip("Body/Chest anchors: 0 = axes level with the body, 1 = tilt fully with the look pitch.")]
        [Range(0f, 1f)] public float pitchFollow;

        [Tooltip("Left hand IK weight at this key (0 = left arm keeps its animation).")]
        [Range(0f, 1f)] public float leftWeight;
        [Tooltip("Left palm point from the anchor (m), anchor axes.")]
        public Vector3 leftPosition;
        [Tooltip("Left hand in anchor axes (deg): 0 = knuckles forward, palm up (a forearm offered for a shot).")]
        public Vector3 leftHandEuler;
        [Tooltip("Left elbow hint, body local (m); zero = the usual left hint.")]
        public Vector3 leftElbowHint;
    }

    [Serializable]
    public class HeldActionKey
    {
        [Tooltip("Label in the inspector and logs.")]
        public string name;
        [Tooltip("Seconds to move here from the previous key (or from the usual hold for the first key).")]
        [Min(0f)] public float move = 0.3f;
        public HeldActionEase ease;
        [Tooltip("Ease == Custom: 0..1 time to 0..1 progress (may overshoot).")]
        public AnimationCurve curve = AnimationCurve.EaseInOut(0f, 0f, 1f, 1f);
        [Tooltip("Seconds to stay at this pose after reaching it.")]
        [Min(0f)] public float hold;
        [Tooltip("Hand tremor amplitude at this key (m), blended from the previous key. Same on every machine.")]
        [Min(0f)] public float tremor;
        [Tooltip("Event sent to the item when this pose is reached (the item maps names to sound, FX, damage). Empty = none.")]
        public string beat;
        [Tooltip("Seconds BEFORE reaching this pose the beat fires (0 = on arrival), e.g. a slash lands mid-sweep. Capped at the move start.")]
        [Min(0f)] public float beatEarly;
        public HeldActionFirstPerson firstPerson;
        public HeldActionThirdPerson thirdPerson;
    }

    /// <summary>
    /// A procedural held-item action (a shot, a cut, a puff) as data: key poses for the first-person viewmodel and for
    /// observed third-person bodies, with timing, easing, tremor, a repeated range and beats. A pure function of the time
    /// since the start, so every machine replays it from a start/abort message (HeldActionRunner). Values tuned in Play
    /// Mode stay in the asset. Key 0 starts from the item's usual hold; after the last key the runner returns to it.
    /// </summary>
    [CreateAssetMenu(fileName = "HeldAction", menuName = "IRON MAW/Items/Held Action Clip")]
    public class HeldActionClipSO : ScriptableObject
    {
        [SerializeField] private List<HeldActionKey> _keys = new();

        [Header("Repeat (puffs, saw strokes)")]
        [Tooltip("First key of the repeated range; -1 = no repeat.")]
        [SerializeField] private int _repeatFrom = -1;
        [Tooltip("Last key of the repeated range (inclusive).")]
        [SerializeField] private int _repeatTo = -1;
        [SerializeField, Min(1)] private int _repeatCount = 1;

        [Header("Return and tremor")]
        [Tooltip("Seconds back to the usual hold after the last key or an abort.")]
        [SerializeField, Min(0.01f)] private float _returnDuration = 0.3f;
        [Tooltip("Tremor frequency (Hz).")]
        [SerializeField, Min(0.1f)] private float _tremorHz = 9f;

        public struct Segment
        {
            public int From;      // key index, -1 = the usual hold
            public int To;        // key index
            public float Start;   // seconds
            public float Move;
            public float Hold;
            public int Iteration; // pass through the repeated range (0 outside it)
            public float Arrive => Start + Move;
            public float End => Start + Move + Hold;
        }

        private readonly List<Segment> _segments = new();
        private int _builtVersion = -1;
        private int _version;
        private float _duration;

        public IReadOnlyList<HeldActionKey> Keys => _keys;
        public float ReturnDuration => _returnDuration;
        public float TremorHz => _tremorHz;

        /// <summary>Seconds from the start to the last key's end (the return is not included).</summary>
        public float Duration
        {
            get
            {
                Build();
                return _duration;
            }
        }

        public IReadOnlyList<Segment> Segments
        {
            get
            {
                Build();
                return _segments;
            }
        }

        /// <summary>Any key drives the first-person left hand (the clone then ignores the third-person left keys).</summary>
        public bool HasFirstPersonLeft
        {
            get
            {
                foreach (HeldActionKey key in _keys)
                    if (!key.firstPerson.rest && key.firstPerson.leftWeight > 0f) return true;
                return false;
            }
        }

        public HeldActionKey Key(int index) => index >= 0 && index < _keys.Count ? _keys[index] : null;

        /// <summary>
        /// Pose at time t: blend s from key 'from' (-1 = usual hold) to key 'to' (-1 = usual hold, before the start).
        /// Past the end: the last key, fully. Tremor is blended along.
        /// </summary>
        public void Sample(float t, out int from, out int to, out float s, out float tremor)
            => Sample(t, out from, out to, out s, out _, out tremor);

        /// <summary>Sample plus 'linear': the raw 0..1 move progress before easing (1 while holding).</summary>
        public void Sample(float t, out int from, out int to, out float s, out float linear, out float tremor)
        {
            Build();
            linear = 0f;
            from = -1;
            to = -1;
            s = 0f;
            tremor = 0f;
            if (_segments.Count == 0 || t <= 0f) return;

            for (int i = 0; i < _segments.Count; i++)
            {
                Segment seg = _segments[i];
                if (t >= seg.End && i < _segments.Count - 1) continue;
                HeldActionKey target = _keys[seg.To];
                float previousTremor = seg.From >= 0 ? _keys[seg.From].tremor : 0f;
                if (t < seg.Arrive && seg.Move > 0f)
                {
                    from = seg.From;
                    to = seg.To;
                    linear = Mathf.Clamp01((t - seg.Start) / seg.Move);
                    s = Ease(target, linear);
                    tremor = Mathf.Lerp(previousTremor, target.tremor, linear);
                    return;
                }
                from = seg.To;
                to = seg.To;
                s = 1f;
                linear = 1f;
                tremor = target.tremor;
                return;
            }
        }

        /// <summary>Time the n-th occurrence (0-based) of a beat is reached; -1 when the clip has no such beat.</summary>
        public float BeatTime(string beat, int occurrence = 0)
        {
            Build();
            foreach (Segment seg in _segments)
            {
                if (_keys[seg.To].beat != beat) continue;
                if (occurrence-- == 0) return BeatAt(seg);
            }
            return -1f;
        }

        /// <summary>When a segment's beat fires: on arrival, or beatEarly before it (never before the move starts).</summary>
        public float BeatAt(Segment seg) => Mathf.Max(seg.Start, seg.Arrive - _keys[seg.To].beatEarly);

        /// <summary>How many times the clip reaches the given beat (repeats included).</summary>
        public int CountBeats(string beat)
        {
            Build();
            int count = 0;
            foreach (Segment seg in _segments)
                if (_keys[seg.To].beat == beat) count++;
            return count;
        }

        /// <summary>Invokes onBeat(beat, iteration) for every beat reached in (from, to].</summary>
        public void BeatsBetween(float from, float to, Action<string, int> onBeat)
        {
            if (onBeat == null || to <= from) return;
            Build();
            foreach (Segment seg in _segments)
            {
                string beat = _keys[seg.To].beat;
                if (string.IsNullOrEmpty(beat)) continue;
                float at = BeatAt(seg);
                if (at > from && at <= to) onBeat(beat, seg.Iteration);
            }
        }

        public static Vector3 Tremor(float t, float amplitude, float hz)
        {
            if (amplitude <= 0f) return Vector3.zero;
            float x = t * hz;
            return new Vector3(Mathf.PerlinNoise(x, 0.13f) - 0.5f, Mathf.PerlinNoise(x, 7.71f) - 0.5f,
                Mathf.PerlinNoise(x, 3.37f) - 0.5f) * (2f * amplitude);
        }

        private static float Ease(HeldActionKey key, float t) => Ease(key.ease, key.curve, t);

        public static float Ease(HeldActionEase ease, AnimationCurve curve, float t)
        {
            switch (ease)
            {
                case HeldActionEase.EaseIn: return t * t;
                case HeldActionEase.EaseOut: return 1f - (1f - t) * (1f - t);
                case HeldActionEase.Linear: return t;
                case HeldActionEase.Back:
                {
                    const float c = 1.70158f;
                    float u = t - 1f;
                    return 1f + (c + 1f) * u * u * u + c * u * u;
                }
                case HeldActionEase.Custom: return curve != null && curve.length > 0 ? curve.Evaluate(t) : t;
                default: return t * t * (3f - 2f * t);
            }
        }

        private void OnValidate()
        {
            _version++;
            if (_repeatTo < _repeatFrom) _repeatTo = _repeatFrom;
        }

        private void Build()
        {
            if (_builtVersion == _version && _segments.Count > 0) return;
            _builtVersion = _version;
            _segments.Clear();

            bool repeat = _repeatFrom >= 0 && _repeatFrom < _keys.Count && _repeatTo >= _repeatFrom && _repeatTo < _keys.Count;
            float time = 0f;
            int previous = -1;
            for (int i = 0; i < _keys.Count; i++)
            {
                if (repeat && i == _repeatFrom)
                {
                    for (int pass = 0; pass < _repeatCount; pass++)
                        for (int k = _repeatFrom; k <= _repeatTo; k++)
                            Append(ref previous, k, pass, ref time);
                    i = _repeatTo;
                    continue;
                }
                Append(ref previous, i, 0, ref time);
            }
            _duration = time;
        }

        private void Append(ref int previous, int key, int iteration, ref float time)
        {
            HeldActionKey k = _keys[key];
            var seg = new Segment
            {
                From = previous, To = key, Start = time, Move = Mathf.Max(0f, k.move), Hold = Mathf.Max(0f, k.hold),
                Iteration = iteration,
            };
            _segments.Add(seg);
            time = seg.End;
            previous = key;
        }
    }
}
