using System;
using System.Linq;
using UnityEngine;

namespace Avgurenok.API
{
    /// <summary>
    /// Shared "fabric friction" one-shot pool — used by both PlayerJumpLandAudio (jump takeoff)
    /// and HeldItemBase (throw/drop). Resolves clips by enum NAME prefix, not numeric index —
    /// safe against new SFXType entries being inserted anywhere else in the enum.
    /// </summary>
    [CreateAssetMenu(fileName = "FrictionSFXLibrary", menuName = "Scriptable Objects/Friction SFX Library")]
    public class FrictionSFXLibrarySO : ScriptableObject
    {
        [Tooltip("Name prefix of the SFXType members that belong to this pool (e.g. \"JumpFabricFriction\").")]
        [SerializeField] private string _namePrefix = "JumpFabricFriction";

        private SFXType[] _cachedClips;

        public SFXType GetRandomClip()
        {
            EnsureCacheBuilt();
            return _cachedClips[UnityEngine.Random.Range(0, _cachedClips.Length)];
        }

        private void EnsureCacheBuilt()
        {
            if (_cachedClips != null) return;

            _cachedClips = Enum.GetValues(typeof(SFXType))
                .Cast<SFXType>()
                .Where(clip => clip.ToString().StartsWith(_namePrefix, StringComparison.Ordinal))
                .OrderBy(clip => clip.ToString(), StringComparer.Ordinal)
                .ToArray();

            if (_cachedClips.Length == 0)
                Debug.LogError($"[{name}] No SFXType members match prefix '{_namePrefix}' — check the enum or the prefix field.", this);
        }

#if UNITY_EDITOR
        private void OnValidate() => _cachedClips = null;
#endif
    }
}