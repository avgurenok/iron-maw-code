using System;

namespace Avgurenok.API
{
    /// <summary>
    /// 🎫 Opaque token for one duck-then-restore operation on a single mixer parameter.
    /// Callers hold this only to pass back into RestoreMixerParameter — the captured
    /// pre-duck dB lives inside AudioManager, never exposed, so nothing outside can
    /// restore to a stale or guessed value.
    /// </summary>
    public readonly struct AudioDuckHandle : IEquatable<AudioDuckHandle>
    {
        public readonly MixerParameter Parameter;
        internal readonly int Id;

        internal AudioDuckHandle(MixerParameter parameter, int id)
        {
            Parameter = parameter;
            Id = id;
        }

        public bool IsValid => Id != 0;

        public static AudioDuckHandle Invalid => default;

        public bool Equals(AudioDuckHandle other) => Parameter == other.Parameter && Id == other.Id;
        public override bool Equals(object obj) => obj is AudioDuckHandle other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(Parameter, Id);
    }
}