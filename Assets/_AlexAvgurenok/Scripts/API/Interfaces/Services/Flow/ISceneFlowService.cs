using Cysharp.Threading.Tasks;
using System;

namespace Avgurenok.API
{
    /// <summary>
    /// The only entry point for loading/unloading scenes. Nobody calls SceneManager.LoadScene/UnloadScene directly:
    /// local UI scenes go through this service, the NGO-driven Game transition through Server_TransitionGameSceneAsync.
    ///
    /// The Persistent scene loads once at startup and is never unloaded. It replaces DDOL: Bootstrapper,
    /// ServiceLocator services and network singletons (PlayerRegistry etc.) live there as regular scene objects.
    /// </summary>
    public interface ISceneFlowService : IService
    {
        /// <summary>Name of the current active non-persistent scene (HelloScreen/MainMenu/Game).</summary>
        string CurrentSceneName { get; }

        event Action<string> OnSceneTransitionStarted;
        event Action<string> OnSceneTransitionCompleted;

        /// <summary>
        /// Synchronously confirms Persistent is already loaded, for code that itself lives in Persistent (Bootstrapper).
        /// Loads nothing.
        /// </summary>
        void MarkPersistentAsLoaded();

        /// <summary>
        /// Loads Persistent additively if not loaded yet. Only for code OUTSIDE Persistent (see PersistentSceneChecker:
        /// entering Play Mode from another scene in the editor). Idempotent.
        /// </summary>
        UniTask EnsurePersistentSceneLoadedAsync();

        /// <summary>
        /// Synchronously sets the active scene and updates CurrentSceneName.
        /// Must be called BEFORE spawning any NetworkObject in the new scene.
        /// </summary>
        void SetActiveSceneImmediate(string sceneName);

        /// <summary>
        /// Unloads previousSceneName asynchronously (unless it is Persistent or equals newSceneName).
        /// Called AFTER SetActiveSceneImmediate.
        /// </summary>
        UniTask UnloadPreviousSceneAsync(string previousSceneName, string newSceneName);

        /// <summary>
        /// Local (non-NGO) transition between UI scenes (HelloScreen/MainMenu): unloads the current non-persistent
        /// scene, if any, and loads the target additively.
        /// </summary>
        UniTask TransitionToAsync(string sceneName);
    }
}