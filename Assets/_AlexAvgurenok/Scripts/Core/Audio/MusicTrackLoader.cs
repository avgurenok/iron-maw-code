using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.ResourceManagement.AsyncOperations;
using Object = UnityEngine.Object;

namespace Avgurenok.Core
{
    /// <summary>
    /// Music Pool tracks are Addressable, one bundle each (StreamingAssets/aa), so the initial web download carries no music.
    /// Keeps one random track downloaded and decoded ahead ("next"); taking it makes it "current" and starts the next download.
    /// Owns every handle: next, current, and previous (still fading out on the music source); idle ones are released,
    /// which unloads their bundle. Never blocks: no ready track = the caller skips or retries later.
    /// </summary>
    internal sealed class MusicTrackLoader : IDisposable
    {
        // Consecutive failed downloads before giving up for the session (offline, blocked host): silence, not an error storm.
        private const int MaxFailuresInARow = 3;

        private readonly IReadOnlyList<AssetReferenceT<AudioClip>> _tracks;
        private readonly Object _context;

        private AsyncOperationHandle<AudioClip> _next;
        private AsyncOperationHandle<AudioClip> _current;
        private AsyncOperationHandle<AudioClip> _previous;
        private int _nextIndex = -1;
        private int _currentIndex = -1;
        private int _failures;
        private bool _disposed;

        public MusicTrackLoader(IReadOnlyList<AssetReferenceT<AudioClip>> tracks, Object context)
        {
            _tracks = tracks ?? Array.Empty<AssetReferenceT<AudioClip>>();
            _context = context;
        }

        public bool HasTracks => _tracks.Count > 0;

        /// <summary>A track is downloading or decoding and will be ready soon: worth retrying.</summary>
        public bool IsLoading => !_disposed && _failures < MaxFailuresInARow && HasTracks && (!_next.IsValid() || !IsReady(_next));

        /// <summary>Starts downloading a random track (not the current one) unless one is already pending or ready.</summary>
        public void Prefetch()
        {
            if (_disposed || _next.IsValid() || _failures >= MaxFailuresInARow || !HasTracks) return;

            int index = PickIndex();
            if (index < 0) return;
            AssetReferenceT<AudioClip> reference = _tracks[index];
            if (reference == null || !reference.RuntimeKeyIsValid())
            {
                Debug.LogError($"[MusicTrackLoader] Music Pool entry {index} has no valid Addressable key; rerun IRON MAW/Audio/Setup Music Addressables.", _context);
                return;
            }

            _nextIndex = index;
            _next = Addressables.LoadAssetAsync<AudioClip>(reference.RuntimeKey);
            _next.Completed += OnNextCompleted;
        }

        /// <summary>Hands out the prefetched track once it is downloaded and decoded; false while it is still on its way.</summary>
        public bool TryTake(out AudioClip clip)
        {
            clip = null;
            if (!_next.IsValid()) { Prefetch(); return false; }
            if (!IsReady(_next)) return false;

            Release(ref _previous);
            _previous = _current;
            _current = _next;
            _currentIndex = _nextIndex;
            _next = default;
            _nextIndex = -1;

            clip = _current.Result;
            Prefetch();
            return true;
        }

        /// <summary>Releases the current/previous tracks unless the music source still holds them (null = nothing playing).</summary>
        public void ReleaseIdle(AudioClip onSource)
        {
            if (_previous.IsValid() && _previous.Result != onSource) Release(ref _previous);
            if (_current.IsValid() && _current.Result != onSource) Release(ref _current);
        }

        public void Dispose()
        {
            _disposed = true;
            Release(ref _next);
            Release(ref _current);
            Release(ref _previous);
        }

        private void OnNextCompleted(AsyncOperationHandle<AudioClip> handle)
        {
            if (_disposed || !handle.Equals(_next)) return;

            if (handle.Status == AsyncOperationStatus.Succeeded && handle.Result != null)
            {
                _failures = 0;
                // Bundled clips keep preloadAudioData off: decode now, not on Play (the browser decodes asynchronously).
                if (handle.Result.loadState == AudioDataLoadState.Unloaded) handle.Result.LoadAudioData();
                return;
            }

            Fail($"download failed: {handle.OperationException}");
        }

        private bool IsReady(AsyncOperationHandle<AudioClip> handle)
        {
            if (!handle.IsDone || handle.Status != AsyncOperationStatus.Succeeded || handle.Result == null) return false;
            // Desktop streams music from the bundle on Play; there is nothing to decode ahead.
            if (handle.Result.loadType == AudioClipLoadType.Streaming) return true;
            switch (handle.Result.loadState)
            {
                case AudioDataLoadState.Loaded: return true;
                case AudioDataLoadState.Unloaded: handle.Result.LoadAudioData(); return false;
                case AudioDataLoadState.Failed: Fail("audio data failed to decode"); return false;
                default: return false;
            }
        }

        private void Fail(string reason)
        {
            _failures++;
            string track = _nextIndex >= 0 && _nextIndex < _tracks.Count ? _tracks[_nextIndex].RuntimeKey?.ToString() : "?";
            Debug.LogError($"[MusicTrackLoader] Track {track} (pool #{_nextIndex}): {reason} ({_failures}/{MaxFailuresInARow} in a row" +
                           (_failures >= MaxFailuresInARow ? ", music off for this session)." : ", the next request retries)."), _context);
            Release(ref _next);
            _nextIndex = -1;
        }

        // Random index, avoiding the current track when another exists.
        private int PickIndex()
        {
            int count = _tracks.Count;
            if (count == 0) return -1;
            if (count == 1) return 0;
            int pick = UnityEngine.Random.Range(0, count - 1);
            return _currentIndex >= 0 && pick >= _currentIndex ? pick + 1 : pick;
        }

        private static void Release(ref AsyncOperationHandle<AudioClip> handle)
        {
            if (handle.IsValid()) Addressables.Release(handle);
            handle = default;
        }
    }
}
