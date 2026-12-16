using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AddressableAssets;

namespace Avgurenok.API
{
    /// <summary>
    /// Runtime sound bank, GENERATED from AudioLibrarySO by IRON MAW/Audio/Rebuild Audio Banks (never edit by hand).
    /// Two assets: the menu bank (AudioManager in Persistent: every UI clip, music, and each SFX clip that the build
    /// ships in .data anyway) and the game SFX bank (Addressable, one bundle downloaded at boot: SFX-only clips).
    /// The menu bank lists the SFXTypes that live in the game bank and holds its Addressable reference.
    /// </summary>
    public sealed class AudioBankSO : ScriptableObject
    {
        [SerializeField] private List<SfxClip> _sfx = new();
        [SerializeField] private List<UiClip> _ui = new();
        [SerializeField] private List<MusicClip> _music = new();
        [SerializeField] private List<AssetReferenceT<AudioClip>> _musicTracks = new();

        [Tooltip("Menu bank only: SFXTypes whose clips live in the game SFX bank (silent until it is loaded).")]
        [SerializeField] private List<SFXType> _gameBankSfx = new();

        [Tooltip("Menu bank only: the Addressable game SFX bank, downloaded at boot.")]
        [SerializeField] private AssetReferenceT<AudioBankSO> _gameSfxBank;

        [NonSerialized] private Dictionary<SFXType, AudioClip> _sfxLookup;
        [NonSerialized] private Dictionary<UISoundType, AudioClip> _uiLookup;
        [NonSerialized] private Dictionary<MusicType, AudioClip> _musicLookup;
        [NonSerialized] private HashSet<SFXType> _gameBankLookup;

        public IReadOnlyList<AssetReferenceT<AudioClip>> MusicTracks => _musicTracks;
        public AssetReferenceT<AudioBankSO> GameSfxBank => _gameSfxBank;
        public int SfxCount => _sfx.Count;
        public IReadOnlyList<SfxClip> Sfx => _sfx;

        public AudioClip GetSFXClip(SFXType type)
        {
            EnsureLookup();
            return _sfxLookup.TryGetValue(type, out AudioClip clip) ? clip : null;
        }

        public AudioClip GetUISoundClip(UISoundType type)
        {
            EnsureLookup();
            return _uiLookup.TryGetValue(type, out AudioClip clip) ? clip : null;
        }

        public AudioClip GetMusicClip(MusicType type)
        {
            EnsureLookup();
            return _musicLookup.TryGetValue(type, out AudioClip clip) ? clip : null;
        }

        /// <summary>True if this type's clip lives in the game SFX bank (menu bank query).</summary>
        public bool IsInGameBank(SFXType type)
        {
            EnsureLookup();
            return _gameBankLookup.Contains(type);
        }

        /// <summary>The generator rewrote the lists: drop the cached lookups (Editor keeps SO instances across Play sessions).</summary>
        public void ResetLookup()
        {
            _sfxLookup = null;
            _uiLookup = null;
            _musicLookup = null;
            _gameBankLookup = null;
        }

        private void OnValidate() => ResetLookup();

        private void EnsureLookup()
        {
            if (_sfxLookup != null) return;

            var sfx = new Dictionary<SFXType, AudioClip>(_sfx.Count);
            foreach (SfxClip e in _sfx) sfx[e.type] = e.clip;
            var ui = new Dictionary<UISoundType, AudioClip>(_ui.Count);
            foreach (UiClip e in _ui) ui[e.type] = e.clip;
            var music = new Dictionary<MusicType, AudioClip>(_music.Count);
            foreach (MusicClip e in _music) music[e.type] = e.clip;

            _gameBankLookup = new HashSet<SFXType>(_gameBankSfx);
            _uiLookup = ui;
            _musicLookup = music;
            _sfxLookup = sfx; // last: it is the "initialized" flag
        }

        [Serializable]
        public struct SfxClip
        {
            public SFXType type;
            public AudioClip clip;
        }

        [Serializable]
        public struct UiClip
        {
            public UISoundType type;
            public AudioClip clip;
        }

        [Serializable]
        public struct MusicClip
        {
            public MusicType type;
            public AudioClip clip;
        }
    }
}
