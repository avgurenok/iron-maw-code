using Avgurenok.API;
using Cysharp.Threading.Tasks;
using System;

namespace Avgurenok.GameFlow
{
    /// <summary>
    /// Application entry point: sets the MainMenu state and loads the MainMenu scene.
    /// All scene loading goes through ISceneFlowService; this class never touches SceneManager.
    /// </summary>
    internal class MainMenuFlowCoordinator : IDisposable, IInitializable
    {
        private readonly Lazy<IGameStateWriteService> _gameStateWriteService =
            new(() => ServiceLocator.Resolve<IGameStateWriteService>());

        private readonly Lazy<ISceneFlowService> _sceneFlow =
            new(() => ServiceLocator.Resolve<ISceneFlowService>());

        public bool IsInitialized { get; private set; }

        public void Initialize()
        {
            if (IsInitialized) return;
            IsInitialized = true;
            RunFlow().Forget();
        }

        public void Dispose() { }

        private async UniTask RunFlow()
        {
            _gameStateWriteService.Value.ManuallySetState(GameState.MainMenu);
            await _sceneFlow.Value.TransitionToAsync(ScenesKeys.MainMenu);
        }
    }
}
