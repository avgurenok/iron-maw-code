using Avgurenok.API;
using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Utilities;

namespace Avgurenok.UI
{
    /// <summary>
    /// Persistent service behind every main/pause menu sound. Controls ask for a MenuSoundEvent; the cue
    /// (variants, volume, channel) comes from MenuSoundsSO. Also ticks while a text field has focus.
    /// The paper menu is quiet otherwise: no computer hum.
    /// </summary>
    public class MenuSoundService : MonoBehaviour, IMenuSoundService
    {
        [SerializeField, RequiredValue] private MenuSoundsSO _sounds;

        private readonly Dictionary<MenuSoundEvent, MenuSoundsSO.Cue> _cues = new();
        private readonly Lazy<IAudioWriteService> _audio = new(() => ServiceLocator.Resolve<IAudioWriteService>());
        private IDisposable _anyPress;
        private bool _playerActed;

        private void Awake()
        {
            foreach (MenuSoundsSO.Cue cue in _sounds.Cues)
            {
                if (cue.Variants.Count == 0) Debug.LogError($"[{nameof(MenuSoundService)}] Cue '{cue.Event}' has no variants.", _sounds);
                else if (!_cues.TryAdd(cue.Event, cue)) Debug.LogError($"[{nameof(MenuSoundService)}] Duplicate cue '{cue.Event}'.", _sounds);
            }

            foreach (MenuSoundEvent e in Enum.GetValues(typeof(MenuSoundEvent)))
                if (!_cues.ContainsKey(e)) Debug.LogError($"[{nameof(MenuSoundService)}] No cue for '{e}'.", _sounds);
        }

        // Not the UI AnyKey action: it stays actuated while any key is held, so a second key pressed
        // over a held one never fires. onAnyButtonPress reports every press.
        private void OnEnable() => _anyPress = InputSystem.onAnyButtonPress.Call(HandleButtonPressed);

        private void OnDisable() => _anyPress?.Dispose();

        public void Play(MenuSoundEvent sound)
        {
            // Silent until the player first hovers, presses or types: sheets appearing at boot make no noise.
            if (!_playerActed)
            {
                if (!IsPlayerAction(sound)) return;
                _playerActed = true;
            }

            if (!_cues.TryGetValue(sound, out MenuSoundsSO.Cue cue)) return;

            IReadOnlyList<UISoundType> variants = cue.Variants;
            UISoundType clip = variants[variants.Count == 1 ? 0 : UnityEngine.Random.Range(0, variants.Count)];
            if (cue.ProtectedChannel) _audio.Value.PlayUISoundProtected(clip, cue.Volume);
            else _audio.Value.PlayUISound(clip, cue.Volume);
        }

        private static bool IsPlayerAction(MenuSoundEvent sound) =>
            sound is MenuSoundEvent.Hover or MenuSoundEvent.Click or MenuSoundEvent.Typing;

        private void HandleButtonPressed(InputControl control)
        {
            if (control.device is Keyboard && IsTyping()) Play(MenuSoundEvent.Typing);
        }

        private static bool IsTyping()
        {
            GameObject selected = EventSystem.current != null ? EventSystem.current.currentSelectedGameObject : null;
            return selected != null && selected.TryGetComponent<TMP_InputField>(out _);
        }
    }
}
