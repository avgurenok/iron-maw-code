using System;
using System.Collections.Generic;
using UnityEngine;

namespace Avgurenok.API
{
    /// <summary>
    /// The one table of main/pause menu sounds: every MenuSoundEvent maps to a cue (clip variants, volume,
    /// channel). Retune or swap a sound here, not on buttons.
    /// </summary>
    [CreateAssetMenu(fileName = "MenuSounds", menuName = "Scriptable Objects/Audio/MenuSounds")]
    public class MenuSoundsSO : ScriptableObject
    {
        [Serializable]
        public class Cue
        {
            [SerializeField] private MenuSoundEvent _event;
            [Tooltip("One is picked at random per play.")]
            [SerializeField] private UISoundType[] _variants = Array.Empty<UISoundType>();
            [SerializeField, Range(0f, 1f)] private float _volume = 1f;
            [Tooltip("Protected channel: a new play never cuts off the previous one (typing).")]
            [SerializeField] private bool _protectedChannel;

            public Cue(MenuSoundEvent menuEvent, float volume, bool protectedChannel, params UISoundType[] variants)
            {
                _event = menuEvent;
                _volume = volume;
                _protectedChannel = protectedChannel;
                _variants = variants;
            }

            public MenuSoundEvent Event => _event;
            public float Volume => _volume;
            public bool ProtectedChannel => _protectedChannel;
            public IReadOnlyList<UISoundType> Variants => _variants;
        }

        [SerializeField] private List<Cue> _cues = new();

        public IReadOnlyList<Cue> Cues => _cues;

        private void Reset() => ApplyDefaults();

        /// <summary>The values the menu shipped with; used for a freshly created asset.</summary>
        public void ApplyDefaults() => _cues = DefaultCues();

        /// <summary>Appends default cues for events the asset lacks (after the enum grew); tuned cues stay. True if it changed.</summary>
        public bool AddMissingDefaults()
        {
            bool changed = false;
            foreach (Cue cue in DefaultCues())
            {
                if (_cues.Exists(c => c.Event == cue.Event)) continue;
                _cues.Add(cue);
                changed = true;
            }
            return changed;
        }

        private static List<Cue> DefaultCues() =>
            new()
            {
                new(MenuSoundEvent.Hover, 0.22f, false, UISoundType.KeyBoardPress0, UISoundType.KeyBoardPress1, UISoundType.KeyBoardPress2),
                new(MenuSoundEvent.Click, 0.8f, false, UISoundType.ButtonClick),
                new(MenuSoundEvent.CardRaise, 0.6f, false, UISoundType.ButtonClick),
                new(MenuSoundEvent.CardCollapse, 0.3f, false, UISoundType.KeyBoardPress0, UISoundType.KeyBoardPress1, UISoundType.KeyBoardPress2),
                new(MenuSoundEvent.Error, 0.35f, false, UISoundType.ErrorBeep0, UISoundType.ErrorBeep1, UISoundType.ErrorBeep2, UISoundType.ErrorBeep3),
                new(MenuSoundEvent.Typing, 1f, true, UISoundType.KeyBoardPress0, UISoundType.KeyBoardPress1, UISoundType.KeyBoardPress2),
                new(MenuSoundEvent.WaitEnded, 0.65f, false, UISoundType.Beep2),
                new(MenuSoundEvent.SheetShown, 0.5f, false, UISoundType.KeyBoardPress0, UISoundType.KeyBoardPress1, UISoundType.KeyBoardPress2),
            };
    }
}
