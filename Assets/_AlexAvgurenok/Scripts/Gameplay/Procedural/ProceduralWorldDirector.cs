using Avgurenok.API;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Single entry point for procedural level generation. Takes the session seed (IWorldSeedService)
    /// and runs each generation step on its own named RNG stream, so adding a step never shifts older results.
    /// Generation is local and deterministic: tiles are plain scene objects, host and clients build the same
    /// world from one ulong with zero traffic.
    ///
    /// Order -900 runs before TrainPath (-700); consumers may still call EnsureBuilt() lazily.
    /// The editor preview calls the same Build(seed); play mode compares its Fingerprint against the preview.
    /// A new step must build inside Build, support EditorClear, and feed its result into Fingerprint.
    /// </summary>
    [DefaultExecutionOrder(-900)]
    public class ProceduralWorldDirector : MonoBehaviour
    {
        [Header("Generation Steps")]
        [SerializeField, RequiredValue] private RailroadGenerator _railroad;

        [Header("Debug")]
        [Tooltip("Non-empty: ignore the session seed and build the world from this hex seed. Debugging only.")]
        [SerializeField] private string _debugSeedOverrideHex = string.Empty;

        private bool _isBuilt;

        public ulong Seed { get; private set; }
        public RNGManager Rng { get; private set; }
        public RailroadGenerator Railroad => _railroad;
        public bool IsBuilt => _isBuilt;
        /// <summary>Hash of the built world: same seed and scene produce the same value.</summary>
        public ulong Fingerprint { get; private set; }

        private void Awake() => EnsureBuilt();

        public void EnsureBuilt()
        {
            if (_isBuilt) return;
            Build(ResolveSeed());
        }

        /// <summary>
        /// In-place restart: tear down the world and rebuild it for the seed. Call only once the train is gone
        /// and nothing references old tiles; TrainPath must Rebuild() afterwards.
        /// </summary>
        public void Rebuild(ulong seed)
        {
            if (_railroad != null) _railroad.ResetWorld();
            _isBuilt = false;
            Seed = 0;
            Rng = null;
            Fingerprint = 0;
            Build(seed);
        }

        private void Build(ulong seed, int firstLeg = 0)
        {
            _isBuilt = true;
            Seed = seed;
            Rng = new RNGManager(Seed);
            Debug.Log($"[{nameof(ProceduralWorldDirector)}] 🌍 Building world from seed {SeedGenerator.Format(Seed)}" +
                      (firstLeg > 0 ? $", starting at leg {firstLeg} (S{firstLeg} → S{firstLeg + 1})" : string.Empty), this);

            if (_railroad != null) _railroad.Generate(Rng, firstLeg);

            Fingerprint = ComputeFingerprint();
            Debug.Log($"[{nameof(ProceduralWorldDirector)}] 🧾 World fingerprint {Fingerprint:X16}", this);
#if UNITY_EDITOR
            if (Application.isPlaying) WorldPreviewRegistry.CheckPlayMode(Seed, Fingerprint, this);
#endif
        }

        private ulong ComputeFingerprint()
        {
            var hash = new FingerprintHasher();
            hash.Add(Seed);
            if (_railroad != null) _railroad.AppendFingerprint(ref hash);
            return hash.Value;
        }

        private ulong ResolveSeed()
        {
            if (DevBuild.IsEnabled && !string.IsNullOrWhiteSpace(_debugSeedOverrideHex) && SeedGenerator.TryParse(_debugSeedOverrideHex.Trim(), out ulong overrideSeed))
            {
                Debug.LogWarning($"[{nameof(ProceduralWorldDirector)}] Debug seed override {_debugSeedOverrideHex} — world ignores the session seed.", this);
                return overrideSeed;
            }
            if (ServiceLocator.TryResolve(out IWorldSeedService seedService))
                return seedService.GetOrCreateSeed();

            // Scene opened without Persistent (editor test): the world must still build.
            Debug.LogWarning($"[{nameof(ProceduralWorldDirector)}] No IWorldSeedService — using a random local seed.", this);
            return SeedGenerator.GenerateRandomSeed();
        }

#if UNITY_EDITOR
        public string EditorSeedOverrideHex => _debugSeedOverrideHex;

        /// <summary>
        /// Edit-mode preview using the same Build(seed) as play mode. Output is DontSave and is cleared
        /// by WorldPreviewEditor before play mode, recompilation, or scene close.
        /// </summary>
        /// <param name="leg">Leg to preview: S(leg) → S(leg+1) on the same seed; earlier pieces are skipped.
        /// Only leg 0 is remembered for the Play Mode fingerprint check (play always starts there).</param>
        public void EditorBuildPreview(ulong seed, int leg = 0)
        {
            if (Application.isPlaying) return;
            EditorClear();
            leg = Mathf.Max(0, leg);
            Build(seed, leg);
            if (_railroad != null) _railroad.EditorMarkGeneratedDontSave();
            if (leg == 0) WorldPreviewRegistry.RememberPreview(Seed, Fingerprint);
        }

        public void EditorClear()
        {
            if (_railroad != null) _railroad.EditorClear();
            _isBuilt = false;
            Seed = 0;
            Rng = null;
            Fingerprint = 0;
        }
#endif
    }

    /// <summary>FNV-1a 64 over world values. Floats are rounded to millimeters.</summary>
    public struct FingerprintHasher
    {
        private ulong _value;
        private bool _started;

        public ulong Value => _started ? _value : 14695981039346656037UL;

        public void Add(ulong v)
        {
            if (!_started) { _value = 14695981039346656037UL; _started = true; }
            for (int i = 0; i < 8; i++)
            {
                _value ^= (v >> (i * 8)) & 0xFF;
                _value *= 1099511628211UL;
            }
        }

        public void Add(int v) => Add((ulong)(uint)v);
        public void Add(float v) => Add(Mathf.RoundToInt(v * 1000f));
        public void Add(Vector3 v) { Add(v.x); Add(v.y); Add(v.z); }
        public void Add(Quaternion q) { Add(q * Vector3.forward); Add(q * Vector3.up); }
        public void Add(string s)
        {
            Add(s.Length);
            foreach (char c in s) Add((int)c);
        }
    }

#if UNITY_EDITOR
    /// <summary>
    /// Editor memory of seed -> preview fingerprint (SessionState survives play mode and recompiles).
    /// Play mode checks its world against it.
    /// </summary>
    public static class WorldPreviewRegistry
    {
        private const string PreviewKeyPrefix = "IronMaw.WorldPreview.";
        private const string LastPlaySeedKey = "IronMaw.WorldPreview.LastPlaySeed";

        public static void RememberPreview(ulong seed, ulong fingerprint)
            => UnityEditor.SessionState.SetString(PreviewKeyPrefix + SeedGenerator.Format(seed), fingerprint.ToString("X16"));

        public static bool TryGetLastPlaySeed(out ulong seed)
            => SeedGenerator.TryParse(UnityEditor.SessionState.GetString(LastPlaySeedKey, string.Empty), out seed);

        public static void CheckPlayMode(ulong seed, ulong fingerprint, Object context)
        {
            UnityEditor.SessionState.SetString(LastPlaySeedKey, SeedGenerator.Format(seed));

            string previewed = UnityEditor.SessionState.GetString(PreviewKeyPrefix + SeedGenerator.Format(seed), string.Empty);
            if (string.IsNullOrEmpty(previewed)) return;

            if (previewed == fingerprint.ToString("X16"))
                Debug.Log($"[{nameof(ProceduralWorldDirector)}] ✅ World matches the edit-mode preview of seed {SeedGenerator.Format(seed)}.", context);
            else
                Debug.LogError($"[{nameof(ProceduralWorldDirector)}] ❌ World of seed {SeedGenerator.Format(seed)} DIFFERS from its edit-mode preview " +
                               $"(preview {previewed}, play {fingerprint:X16}). Generation depends on something besides the seed — " +
                               "e.g. the train or generator settings changed after previewing, or a step reads runtime state.", context);
        }
    }
#endif
}
