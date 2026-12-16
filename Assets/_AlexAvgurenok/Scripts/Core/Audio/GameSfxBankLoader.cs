using System;
using Avgurenok.API;
using Cysharp.Threading.Tasks;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.ResourceManagement.AsyncOperations;
using Object = UnityEngine.Object;

namespace Avgurenok.Core
{
    /// <summary>
    /// Downloads the Addressable game SFX bank (SFX-only clips, one bundle in StreamingAssets/aa) at boot, while the
    /// player is in the menu, and keeps it for the whole app session. "Settled" = loaded and decoded, or given up
    /// after <see cref="MaxFailuresInARow"/> failures in a row (the game then runs without those SFX); the host waits
    /// for every machine to settle before it loads Game (GameSfxGate), so init-time clip caches find their clips.
    /// </summary>
    internal sealed class GameSfxBankLoader : IDisposable
    {
        private const int MaxFailuresInARow = 3;
        private const float RetryDelaySeconds = 2f;
        // A browser that never finishes decoding some clip must not hold the run forever.
        private const float DecodeCapSeconds = 60f;

        private readonly AssetReferenceT<AudioBankSO> _reference;
        private readonly Object _context;

        private AsyncOperationHandle<AudioBankSO> _handle;
        private AudioBankSO _bank;
        private int _failures;
        private bool _gaveUp;
        private bool _decoded;
        private bool _started;
        private bool _disposed;

        public GameSfxBankLoader(AssetReferenceT<AudioBankSO> reference, Object context)
        {
            _reference = reference;
            _context = context;
        }

        /// <summary>The bank is loaded and its clips decoded: lookups succeed.</summary>
        public bool IsReady => _bank != null && _decoded;

        /// <summary>Nothing more will change: ready, or gave up (the game runs without the bank's SFX).</summary>
        public bool IsSettled => IsReady || _gaveUp;

        public bool GaveUp => _gaveUp;

        public AudioBankSO Bank => IsReady ? _bank : null;

        public void Start()
        {
            if (_started || _disposed) return;
            _started = true;

            if (_reference == null || !_reference.RuntimeKeyIsValid())
            {
                _gaveUp = true;
                Debug.LogError("[GameSfxBankLoader] The menu bank has no valid game SFX bank reference: game SFX are silent. " +
                               "Run IRON MAW/Audio/Rebuild Audio Banks.", _context);
                return;
            }

            LoadLoopAsync().Forget();
        }

        public void Dispose()
        {
            _disposed = true;
            if (_handle.IsValid()) Addressables.Release(_handle);
            _handle = default;
            _bank = null;
        }

        private async UniTaskVoid LoadLoopAsync()
        {
            float startedAt = Time.realtimeSinceStartup;
            while (!_disposed && _bank == null)
            {
                _handle = Addressables.LoadAssetAsync<AudioBankSO>(_reference.RuntimeKey);
                AsyncOperationHandle<AudioBankSO> handle = _handle;
                await UniTask.WaitUntil(() => _disposed || handle.IsDone);
                if (_disposed) return;

                if (_handle.Status == AsyncOperationStatus.Succeeded && _handle.Result != null)
                {
                    _bank = _handle.Result;
                    break;
                }

                _failures++;
                string reason = _handle.OperationException != null ? _handle.OperationException.ToString() : _handle.Status.ToString();
                Addressables.Release(_handle);
                _handle = default;
                bool last = _failures >= MaxFailuresInARow;
                Debug.LogError($"[GameSfxBankLoader] Game SFX bank download failed ({_failures}/{MaxFailuresInARow} in a row" +
                               (last ? ", giving up: this machine plays the run without game SFX" : ", retrying") + $"): {reason}", _context);
                if (last)
                {
                    _gaveUp = true;
                    return;
                }
                await UniTask.Delay(TimeSpan.FromSeconds(RetryDelaySeconds), ignoreTimeScale: true);
            }
            if (_disposed || _bank == null) return;

            float loadedAt = Time.realtimeSinceStartup;
            await DecodeAsync();
            if (_disposed) return;
            _decoded = true;
            Debug.Log($"[GameSfxBankLoader] Game SFX bank ready: {_bank.SfxCount} clips, download {loadedAt - startedAt:0.0}s, " +
                      $"decode {Time.realtimeSinceStartup - loadedAt:0.0}s.", _context);
        }

        // The browser decodes asynchronously: wait for every clip, so the first play in Game is not a silent decode.
        private async UniTask DecodeAsync()
        {
            float deadline = Time.realtimeSinceStartup + DecodeCapSeconds;
            while (!_disposed)
            {
                int pending = 0;
                string firstPending = null;
                foreach (AudioBankSO.SfxClip entry in _bank.Sfx)
                {
                    AudioClip clip = entry.clip;
                    if (clip == null || clip.loadType == AudioClipLoadType.Streaming) continue;
                    switch (clip.loadState)
                    {
                        case AudioDataLoadState.Unloaded:
                            clip.LoadAudioData();
                            pending++;
                            firstPending ??= clip.name;
                            break;
                        case AudioDataLoadState.Loading:
                            pending++;
                            firstPending ??= clip.name;
                            break;
                    }
                }
                if (pending == 0) return;
                if (Time.realtimeSinceStartup > deadline)
                {
                    Debug.LogError($"[GameSfxBankLoader] {pending} game SFX clip(s) still decoding after {DecodeCapSeconds:0}s " +
                                   $"(first: {firstPending}); reporting ready anyway, they play once decoded.", _context);
                    return;
                }
                await UniTask.Delay(100, ignoreTimeScale: true);
            }
        }
    }
}
