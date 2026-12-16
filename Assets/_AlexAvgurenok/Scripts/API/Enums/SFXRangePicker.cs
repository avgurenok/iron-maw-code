using System;
using System.Collections.Generic;
using System.Linq;
using Sirenix.OdinInspector;
using UnityEngine;

namespace Avgurenok.API
{
    /// <summary>
    /// Resolves a random SFXType from a [first, last] range, safe against new enum entries
    /// being inserted between them later. Range is walked by DECLARATION ORDER (numeric value
    /// sort), not by raw int subtraction — so a stray unrelated clip landing between two
    /// numeric values (e.g. Defrost0 sitting between DoorMetalKnock0 and HunterRandomSound3)
    /// never leaks in silently. Optional exclude list drops specific clips from any range;
    /// optional extra list adds single clips from anywhere (range may be None..None = extras only).
    /// </summary>
    [Serializable]
    [InlineProperty]
    public struct SFXRangePicker
    {
        // SFXTypeDrawer draws the dropdowns (searchable group tree); a ValueDropdown here would override it.
        [Tooltip("First SFXType of the range (inclusive).")]
        [SerializeField] private SFXType _first;

        [Tooltip("Last SFXType of the range (inclusive).")]
        [SerializeField] private SFXType _last;

        [Tooltip("Explicitly exclude these SFXTypes even if their value falls between first and last.")]
        [SerializeField] private SFXType[] _exclude;

        [Tooltip("Single sounds added to the pool on top of the range (any SFXType, any group). " +
                 "Leave first/last at None to use only this list.")]
        [SerializeField] private SFXType[] _extra;

#if UNITY_EDITOR
        [ShowInInspector, ReadOnly, PropertyOrder(10)]
        [Tooltip("Live preview, recalculated on every inspector repaint.")]
        private string ResolvedPreview => BuildResolvedPreview();
#endif

        private SFXType[] _cachedClips;
        private SFXType _lastPlayed;
        private bool _hasPlayedOnce;

        /// <summary>For code defaults (AudioTuning); inspector-authored pickers use the serialized fields.</summary>
        public SFXRangePicker(SFXType first, SFXType last, params SFXType[] exclude)
        {
            _first = first;
            _last = last;
            _exclude = exclude;
            _extra = null;
            _cachedClips = null;
            _lastPlayed = default;
            _hasPlayedOnce = false;
        }

        public SFXType GetRandomClip()
        {
            EnsureCacheBuilt();

            if (_cachedClips.Length == 0)
            {
                Debug.LogError($"[SFXRangePicker] Empty range {_first}..{_last} — check bounds/exclude list.");
                return SFXType.None;
            }

            return _cachedClips[UnityEngine.Random.Range(0, _cachedClips.Length)];
        }

        /// <summary>
        /// Same as GetRandomClip(), but guaranteed to never return the same clip twice in a row.
        /// Ignored (falls back to plain GetRandomClip()) when the resolved pool has 2 or fewer
        /// clips — with only 1, no-repeat is impossible; with 2, "not the last one" would make
        /// the picker fully deterministic, which defeats the point of it being random at all.
        /// Picker owns its own "last played" state, so callers don't need their own field for it.
        /// </summary>
        public SFXType GetRandomClipNoRepeat()
        {
            EnsureCacheBuilt();

            if (_cachedClips.Length == 0)
            {
                Debug.LogError($"[SFXRangePicker] Empty range {_first}..{_last} — check bounds/exclude list.");
                return SFXType.None;
            }

            if (_cachedClips.Length <= 2)
            {
                _lastPlayed = _cachedClips[UnityEngine.Random.Range(0, _cachedClips.Length)];
                _hasPlayedOnce = true;
                return _lastPlayed;
            }

            SFXType clip = PickExcluding(_hasPlayedOnce ? _lastPlayed : (SFXType?)null);
            _lastPlayed = clip;
            _hasPlayedOnce = true;
            return clip;
        }

        // 🎯 O(1), no retry loop: pick among the N-1 clips that aren't the excluded one directly.
        private SFXType PickExcluding(SFXType? excluded)
        {
            if (excluded == null)
            {
                return _cachedClips[UnityEngine.Random.Range(0, _cachedClips.Length)];
            }

            int excludedIndex = Array.IndexOf(_cachedClips, excluded.Value);
            if (excludedIndex < 0)
            {
                return _cachedClips[UnityEngine.Random.Range(0, _cachedClips.Length)];
            }

            int pick = UnityEngine.Random.Range(0, _cachedClips.Length - 1);
            if (pick >= excludedIndex)
            {
                pick++;
            }

            return _cachedClips[pick];
        }

        private void EnsureCacheBuilt()
        {
            // Length 0 counts as unbuilt: a serializer pass can leave a non-null empty array here,
            // which would otherwise be trusted forever and report "empty range" on every call.
            if (_cachedClips != null && _cachedClips.Length > 0) return;
            _cachedClips = ResolveRange();

            if (_cachedClips.Length == 0)
                Debug.LogError($"[SFXRangePicker] No SFXType members in range {_first}..{_last} after exclude filter.");
        }

        private SFXType[] ResolveRange()
        {
            int min = (int)_first;
            int max = (int)_last;
            if (min > max) (min, max) = (max, min);

            var excludeSet = _exclude != null && _exclude.Length > 0
                ? new HashSet<SFXType>(_exclude)
                : null;

            // None never plays: it is the "unset" bound (None..None = range off) and may sit inside a range.
            IEnumerable<SFXType> range = Enum.GetValues(typeof(SFXType))
                .Cast<SFXType>()
                .Where(clip => clip != SFXType.None && (int)clip >= min && (int)clip <= max)
                .Where(clip => excludeSet == null || !excludeSet.Contains(clip))
                .OrderBy(clip => (int)clip);

            if (_extra == null || _extra.Length == 0) return range.ToArray();
            return range.Concat(_extra.Where(clip => clip != SFXType.None)).Distinct().ToArray();
        }

#if UNITY_EDITOR
        public void EditorInvalidateCache() => _cachedClips = null;

        private string BuildResolvedPreview()
        {
            var resolved = ResolveRange();
            if (resolved.Length == 0) return "⚠ EMPTY — check bounds/exclude";
            return $"{resolved.Length} clip(s): {string.Join(", ", resolved)}";
        }

        [Button("🔍 Log Resolved Range To Console"), PropertyOrder(11)]
        private void EditorValidateRange()
        {
            EditorInvalidateCache();
            var resolved = ResolveRange();

            if (resolved.Length == 0)
            {
                Debug.LogError($"[SFXRangePicker] Range {_first}..{_last} resolves to EMPTY after exclude filter.");
                return;
            }

            string list = string.Join("\n", resolved.Select(c => $"  • {c} ({(int)c})"));
            Debug.Log($"[SFXRangePicker] {_first}..{_last} → {resolved.Length} clip(s):\n{list}");
        }
#endif
    }
}