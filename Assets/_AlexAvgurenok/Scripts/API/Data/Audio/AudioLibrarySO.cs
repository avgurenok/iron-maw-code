using UnityEngine;
using System;
using System.Collections.Generic;
using UnityEngine.AddressableAssets;

namespace Avgurenok.API
{
    [CreateAssetMenu(fileName = "AudioLibrary", menuName = "Scriptable Objects/Audio Library")]
    public class AudioLibrarySO : ScriptableObject
    {
        [Header("🎵 Music")]
        [SerializeField] private List<MusicEntry> _musicClips = new();
        [Tooltip("Music Pool (menu playlist + station arrival tracks), Addressable: each track is its own bundle, " +
                 "downloaded on demand, never part of the initial web download. Filled by IRON MAW/Audio/Setup Music Addressables " +
                 "from Audio/Music/Gameready; a direct AudioClip reference anywhere would pull the clip back into the build.")]
        [SerializeField] private List<AssetReferenceT<AudioClip>> _musicTracks = new();

        public IReadOnlyList<AssetReferenceT<AudioClip>> MusicTracks => _musicTracks;

        [Header("💥 SFX")]
        [SerializeField] private List<SFXEntry> _sfxClips = new();

        [Header("🖱️ UI-Sounds")]
        [SerializeField] private List<UIEntry> _uiClips = new();

        private Dictionary<MusicType, AudioClip> _musicDict;
        private Dictionary<SFXType, AudioClip> _sfxDict;
        private Dictionary<UISoundType, AudioClip> _uiDict;

        public void EnsureInitialized()
        {
            if (_musicDict != null && _sfxDict != null && _uiDict != null) return;

            _musicDict = new Dictionary<MusicType, AudioClip>();
            _sfxDict = new Dictionary<SFXType, AudioClip>();
            _uiDict = new Dictionary<UISoundType, AudioClip>();

            foreach (var entry in _musicClips)
                _musicDict[entry.type] = entry.clip;

            foreach (var entry in _sfxClips)
                _sfxDict[entry.type] = entry.clip;

            foreach (var entry in _uiClips)
                _uiDict[entry.type] = entry.clip;
        }

        public AudioClip GetMusicClip(MusicType type)
        {
            EnsureInitialized();
            return _musicDict.TryGetValue(type, out var clip) ? clip : null;
        }

        public AudioClip GetSFXClip(SFXType type)
        {
            EnsureInitialized();
            return _sfxDict.TryGetValue(type, out var clip) ? clip : null;
        }

        public AudioClip GetUISoundClip(UISoundType type)
        {
            EnsureInitialized();
            return _uiDict.TryGetValue(type, out var clip) ? clip : null;
        }

        [Serializable]
        private struct MusicEntry
        {
            public MusicType type;
            public AudioClip clip;
        }

        [Serializable]
        private struct SFXEntry
        {
            public SFXType type;
            public AudioClip clip;
        }

        [Serializable]
        private struct UIEntry
        {
            public UISoundType type;
            public AudioClip clip;
        }
    }
}