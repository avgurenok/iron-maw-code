using Cysharp.Threading.Tasks;
using System;
using System.Threading;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Avgurenok.Core
{
    /// <summary>
    /// The only class that calls SceneManager.LoadSceneAsync/UnloadSceneAsync directly (NetworkSceneTransitioner drives
    /// the server-driven NGO transition into Game via NetworkManager.SceneManager, a separate API).
    /// Persistent is loaded once and never unloaded; Bootstrapper, services and NGO singletons live in it as regular objects.
    /// </summary>
    public class SceneFlowService : API.ISceneFlowService, IDisposable
    {
        public string CurrentSceneName { get; private set; }

        public event Action<string> OnSceneTransitionStarted;
        public event Action<string> OnSceneTransitionCompleted;

        private readonly SemaphoreSlim _semaphore = new(1, 1);
        private bool _persistentLoaded;

        /// <summary>
        /// Called by Bootstrapper.Awake(), which lives in Persistent, so its execution proves the scene is loaded.
        /// Only sets the flag so TransitionToAsync never unloads it and EnsurePersistentSceneLoadedAsync knows it's ready.
        /// </summary>
        public void MarkPersistentAsLoaded() => _persistentLoaded = true;

        /// <summary>
        /// Used ONLY from outside Persistent (see PersistentSceneChecker), for entering Play Mode directly from
        /// HelloScreen/MainMenu/Game in the Editor before Bootstrapper has run.
        /// </summary>
        public async UniTask EnsurePersistentSceneLoadedAsync()
        {
            if (_persistentLoaded) return;

            await _semaphore.WaitAsync();
            try
            {
                if (_persistentLoaded) return;

                var existing = SceneManager.GetSceneByName(API.ScenesKeys.Persistent);
                if (!existing.IsValid() || !existing.isLoaded)
                {
                    await SceneManager.LoadSceneAsync(API.ScenesKeys.Persistent, LoadSceneMode.Additive);
                }

                _persistentLoaded = true;
                Debug.Log($"[{nameof(SceneFlowService)}] Persistent scene ready.");
            }
            finally
            {
                _semaphore.Release();
            }
        }

        public async UniTask TransitionToAsync(string sceneName)
        {
            if (string.IsNullOrEmpty(sceneName))
                throw new ArgumentException("Scene name is required", nameof(sceneName));

            await _semaphore.WaitAsync();
            try
            {
                OnSceneTransitionStarted?.Invoke(sceneName);

                string previous = CurrentSceneName;

                await SceneManager.LoadSceneAsync(sceneName, LoadSceneMode.Additive);

                var loaded = SceneManager.GetSceneByName(sceneName);
                SceneManager.SetActiveScene(loaded);

                if (!string.IsNullOrEmpty(previous) && previous != sceneName)
                    await UnloadIfLoadedAsync(previous);

                CurrentSceneName = sceneName;
                Debug.Log($"[{nameof(SceneFlowService)}] Transitioned: {previous ?? "<none>"} -> {sceneName}");

                OnSceneTransitionCompleted?.Invoke(sceneName);
            }
            finally
            {
                _semaphore.Release();
            }
        }

        /// <summary>
        /// Synchronously sets the active scene and CurrentSceneName. Must run BEFORE the server spawns any NetworkObject
        /// in the new scene: Spawn() moves objects into the CURRENT active scene, so a stale one would leave them in the
        /// wrong scene and survive its unload. Idempotent; unloading the old scene happens separately in UnloadPreviousSceneAsync.
        /// </summary>
        public void SetActiveSceneImmediate(string sceneName)
        {
            var scene = SceneManager.GetSceneByName(sceneName);
            if (!scene.IsValid())
            {
                Debug.LogWarning($"[{nameof(SceneFlowService)}] Cannot activate '{sceneName}' — not loaded yet.");
                return;
            }

            SceneManager.SetActiveScene(scene);
            CurrentSceneName = sceneName;
        }

        /// <summary>
        /// Called by NetworkSceneTransitioner after NGO finishes the network transition to/from Game, to unload the old
        /// UI scene. previousSceneName is passed explicitly because CurrentSceneName was already overwritten synchronously.
        /// </summary>
        public async UniTask UnloadPreviousSceneAsync(string previousSceneName, string newSceneName)
        {
            await _semaphore.WaitAsync();
            try
            {
                if (!string.IsNullOrEmpty(previousSceneName) && previousSceneName != newSceneName)
                    await UnloadIfLoadedAsync(previousSceneName);
            }
            finally
            {
                _semaphore.Release();
            }
        }

        private async UniTask UnloadIfLoadedAsync(string sceneName)
        {
            if (sceneName == API.ScenesKeys.Persistent) return; // 🔒 Never unload Persistent.

            var scene = SceneManager.GetSceneByName(sceneName);
            if (scene.IsValid() && scene.isLoaded)
                await SceneManager.UnloadSceneAsync(scene);
        }

        public void Dispose() => _semaphore.Dispose();
    }
}
