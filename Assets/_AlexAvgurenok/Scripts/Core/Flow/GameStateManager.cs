using Avgurenok.API;
using Cysharp.Threading.Tasks;
using System;
using UnityEngine;

namespace Avgurenok.Core
{
    // Never calls SceneManager directly: ISceneFlowService is the only place allowed to load/unload scenes.
    internal class GameStateManager : MonoBehaviour, IGameStateReadService, IGameStateWriteService
    {
        [ReadOnly, SerializeField] private GameState _currentState;
        public GameState CurrentState => _currentState;
        public event Action<GameState> OnGameStateChanged;

        private readonly Lazy<ISceneFlowService> _sceneFlow =
            new(() => ServiceLocator.Resolve<ISceneFlowService>());

        public void ManuallySetState(GameState newState) => SetState(newState);

        public bool EnterPauseMenu()
        {
            if (CurrentState == GameState.MainMenu)
            {
                Debug.LogWarning($"Can't execute {nameof(EnterPauseMenu)}. We're in the main menu!");
                return false;
            }
            SetState(GameState.PauseMenu);
            return true;
        }

        public bool EnterGame()
        {
            if (CurrentState == GameState.MainMenu)
            {
                Debug.LogWarning($"Can't execute {nameof(EnterGame)}. We're in the main menu!");
                return false;
            }
            SetState(GameState.Playing);
            return true;
        }

        public void QuitGame()
        {
            Application.Quit();
#if UNITY_EDITOR
            UnityEditor.EditorApplication.isPlaying = false;
#endif
        }

        private void SetState(GameState newState)
        {
            _currentState = newState;
            Debug.Log($"State changed: {newState}");
            OnGameStateChanged?.Invoke(_currentState);
        }
    }
}