using Avgurenok.API;
using System;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Footstep, jump and landing sounds per GroundSurface, shared by PlayerFootstepAudio and PlayerJumpLandAudio.
    /// A surface with no entry or None clips borrows steps/landings from the first fallback surface that has clips
    /// (Concrete, then Snow while concrete clips are missing); the jump layer has no fallback (cloth only).
    /// </summary>
    [CreateAssetMenu(fileName = "GroundSurfaceSounds", menuName = "IRON MAW/Audio/Ground Surface Sounds")]
    public class GroundSurfaceSoundsSO : ScriptableObject
    {
        [Serializable]
        public struct ClipRange
        {
            [Tooltip("First and last SFXType of the pool (inclusive). Last None = First only.")]
            public SFXType First;
            public SFXType Last;

            public bool IsSet => First != SFXType.None;

            public SFXType Pick()
            {
                int min = (int)First;
                int max = Last == SFXType.None ? min : (int)Last;
                return (SFXType)UnityEngine.Random.Range(min, max + 1);
            }
        }

        [Serializable]
        private struct SurfaceSounds
        {
            public GroundSurface Surface;

            public ClipRange Steps;
            [Range(0f, 1f)] public float StepVolume;

            [Tooltip("Push-off layered over the cloth sound when jumping from this surface.")]
            public ClipRange Jump;
            [Range(0f, 1f)] public float JumpVolume;

            public ClipRange Land;
            [Tooltip("Multiplier on the impact volume; evens out source clip loudness.")]
            [Range(0f, 1f)] public float LandGain;
        }

        [Tooltip("Default sounds for surfaces left empty: the first surface in this list that has clips.")]
        [SerializeField] private GroundSurface[] _fallbacks = { GroundSurface.Concrete, GroundSurface.Snow };
        [SerializeField] private SurfaceSounds[] _surfaces = Array.Empty<SurfaceSounds>();

        public bool TryGetStep(GroundSurface surface, out SFXType clip, out float volume)
        {
            bool found = TryFind(surface, s => s.Steps.IsSet, out SurfaceSounds sounds, useFallback: true);
            clip = found ? sounds.Steps.Pick() : SFXType.None;
            volume = sounds.StepVolume;
            return found;
        }

        public bool TryGetJump(GroundSurface surface, out SFXType clip, out float volume)
        {
            bool found = TryFind(surface, s => s.Jump.IsSet, out SurfaceSounds sounds, useFallback: false);
            clip = found ? sounds.Jump.Pick() : SFXType.None;
            volume = sounds.JumpVolume;
            return found;
        }

        public bool TryGetLand(GroundSurface surface, out SFXType clip, out float gain)
        {
            bool found = TryFind(surface, s => s.Land.IsSet, out SurfaceSounds sounds, useFallback: true);
            clip = found ? sounds.Land.Pick() : SFXType.None;
            gain = sounds.LandGain;
            return found;
        }

        private bool TryFind(GroundSurface surface, Predicate<SurfaceSounds> hasClips, out SurfaceSounds result, bool useFallback)
        {
            foreach (SurfaceSounds sounds in _surfaces)
            {
                if (sounds.Surface != surface || !hasClips(sounds)) continue;
                result = sounds;
                return true;
            }
            if (useFallback)
            {
                foreach (GroundSurface fallback in _fallbacks)
                    if (fallback != surface && TryFind(fallback, hasClips, out result, useFallback: false)) return true;
            }
            result = default;
            return false;
        }
    }
}
