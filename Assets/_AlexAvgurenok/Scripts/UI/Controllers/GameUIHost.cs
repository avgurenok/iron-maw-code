using Avgurenok.API;
using System;
using UnityEngine;

namespace Avgurenok.UI
{
    /// <summary>Scene-local root of the Game UI: the single entry point for Player ↔ UI input mode switching.</summary>
    [RequireComponent(typeof(Canvas))]
    public class GameUIHost : MonoBehaviour, IRuntimable
    {
        [SerializeField, RequiredValue] private PauseMenuController _pauseMenu;
        [Tooltip("Screen Space Overlay canvas; raised above the loading blackout during a forced session end.")]
        [SerializeField, RequiredValue] private Canvas _canvas;

        public PauseMenuController PauseMenu => _pauseMenu;

        private int _defaultSortingOrder;

        private readonly Lazy<IInputWriteService> _input = new(() => ServiceLocator.Resolve<IInputWriteService>());
        private readonly Lazy<IRuntimeRegistry> _registry = new(() => ServiceLocator.Resolve<IRuntimeRegistry>());

        private void Awake()
        {
            _defaultSortingOrder = _canvas.sortingOrder;
            _registry.Value.Register(this);
        }

        private void OnDestroy() => _registry.Value.Unregister(this);

        // Cursor state is owned by InputManager.SetActionMapToUI/Player.
        public void EnterUIMode(IUIInputHandler handler)
        {
            _input.Value.SetActionMapToUI();
            _input.Value.PushUIHandler(handler);
        }

        public void ExitUIMode(IUIInputHandler handler)
        {
            _input.Value.PopUIHandler(handler);
            _input.Value.SetActionMapToPlayer();
        }

        /// <summary>Puts this canvas above LoadingScreenController's blackout. Idempotent.</summary>
        public void RaiseAboveBlackout(int blackoutSortingOrder) => _canvas.sortingOrder = blackoutSortingOrder + 1;

        public void RestoreDefaultSortingOrder() => _canvas.sortingOrder = _defaultSortingOrder;
    }
}
