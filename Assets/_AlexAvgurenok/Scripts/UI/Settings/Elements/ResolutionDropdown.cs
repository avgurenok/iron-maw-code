using Avgurenok.API;
using System.Collections.Generic;
using System.Linq;
using TMPro;
using UnityEngine;
using Avgurenok.Gameplay;

namespace Avgurenok.UI
{
    [RequireComponent(typeof(TMP_Dropdown))]
    public class ResolutionDropdown : SettingsUIElementBase, ISettingsUIDependent
    {
        [Tooltip("Optional: label explaining why the selection is locked.")]
        [SerializeField] private TMP_Text _lockedHint;

        private TMP_Dropdown _dropdown;
        private Vector2Int[] _available;

        protected override void OnInitialize()
        {
            _dropdown = GetComponent<TMP_Dropdown>();
            BuildResolutionList();

            _dropdown.ClearOptions();
            _dropdown.AddOptions(_available.Select(r => $"{r.x} x {r.y}").ToList());
            _dropdown.onValueChanged.AddListener(_ => RaiseUserChanged());

            if (_lockedHint != null) _lockedHint.gameObject.SetActive(false);
        }

        // Drop resolutions above the desktop: Sanitize would clamp them anyway,
        // and listing them would create an illusion of choice.
        private void BuildResolutionList()
        {
            Vector2Int native = DisplayResolutionValidator.GetNativeResolution();

            List<Vector2Int> unique = Screen.resolutions
                .Select(r => new Vector2Int(r.width, r.height))
                .Where(r => r.x <= native.x && r.y <= native.y)
                .Distinct()
                .OrderByDescending(r => r.x)
                .ThenByDescending(r => r.y)
                .ToList();

            if (unique.Count == 0)
            {
#if UNITY_WEBGL && !UNITY_EDITOR
                // Expected on web (e.g. macOS Retina: the browser reports none at or below the native size).
                Debug.Log("[ResolutionDropdown] No usable entries in Screen.resolutions — falling back to native.");
#else
                Debug.LogWarning("[ResolutionDropdown] No usable entries in Screen.resolutions — falling back to native.");
#endif
                unique.Add(native);
            }

            _available = unique.ToArray();
        }

        protected override void OnSetValue(SettingsData settings)
        {
            _dropdown.value = FindClosestIndex(settings.ResolutionWidth, settings.ResolutionHeight);
            _dropdown.RefreshShownValue();
        }

        // After a monitor change there may be no exact match; pick the nearest by area,
        // not the first entry (otherwise a 1366x768 player would get the largest resolution).
        private int FindClosestIndex(int width, int height)
        {
            long targetArea = (long)width * height;
            int bestIndex = 0;
            long bestDelta = long.MaxValue;

            for (int i = 0; i < _available.Length; i++)
            {
                if (_available[i].x == width && _available[i].y == height) return i;

                long delta = System.Math.Abs((long)_available[i].x * _available[i].y - targetArea);
                if (delta >= bestDelta) continue;
                bestDelta = delta;
                bestIndex = i;
            }
            return bestIndex;
        }

        protected override void OnWriteValue(ref SettingsData settings)
        {
            if (DisplayResolutionValidator.BrowserOwnsWindow) return; // the browser owns the window; the line is hidden
            if (_available.Length == 0) return;
            Vector2Int chosen = _available[Mathf.Clamp(_dropdown.value, 0, _available.Length - 1)];
            settings.ResolutionWidth = chosen.x;
            settings.ResolutionHeight = chosen.y;
        }

        // In borderless the window always matches the desktop, so the choice changes
        // nothing; the control is locked and shows the actual value.
        public void ApplyDependencies(in SettingsData draft)
        {
            Initialize();
            if (DisplayResolutionValidator.BrowserOwnsWindow)
            {
                if (_lockedHint != null) _lockedHint.gameObject.SetActive(false);
                return;
            }

            bool locked = draft.ScreenMode is FullScreenMode.FullScreenWindow or FullScreenMode.MaximizedWindow;
            _dropdown.interactable = !locked;

            if (locked)
            {
                Vector2Int native = DisplayResolutionValidator.GetNativeResolution();
                _dropdown.SetValueWithoutNotify(FindClosestIndex(native.x, native.y));
                _dropdown.RefreshShownValue();
            }

            if (_lockedHint == null) return;
            _lockedHint.gameObject.SetActive(locked);
            if (locked) _lockedHint.text = Loc.T("MATCHES DESKTOP");
        }

        private void OnDestroy()
        {
            if (_dropdown != null) _dropdown.onValueChanged.RemoveAllListeners();
        }
    }
}