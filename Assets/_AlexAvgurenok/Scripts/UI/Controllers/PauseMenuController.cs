using Avgurenok.API;
using Avgurenok.Gameplay;
using System;
using UnityEngine;

namespace Avgurenok.UI
{
    /// <summary>
    /// Local pause overlay for the Game scene: resume, settings, leave, voice, and the forced-end notice.
    /// No literal pause: the co-op session keeps running. Navigation and Esc come from the shared PaperMenu.
    /// </summary>
    public class PauseMenuController : MonoBehaviour
    {
        [SerializeField, RequiredValue] private GameUIHost _gameUIHost;
        [SerializeField, RequiredValue] private PauseMenuPanels _panels;

        private readonly Lazy<IInputReadService> _input = new(() => ServiceLocator.Resolve<IInputReadService>());
        private readonly Lazy<IGameStateWriteService> _gameState = new(() => ServiceLocator.Resolve<IGameStateWriteService>());
        private readonly Lazy<IRuntimeRegistry> _registry = new(() => ServiceLocator.Resolve<IRuntimeRegistry>());

        public event Action OnLeaveRequested;

        /// <summary>A pause sheet (or the forced-end notice) is on screen.</summary>
        public bool IsOpen => _isOpen;

        private PaperMenu _menu;
        private bool _isOpen;
        private bool _isLeaving;

        private void Awake()
        {
            _menu = new PaperMenu(_panels.AllUIPanels, hideCovered: true);
            _menu.BindSettings(_panels.Settings, _panels.SettingsHost, _panels.DisplayConfirm);
            _menu.OnCancelAtRoot += Close;
            _menu.AddCancelHandler(() => _isLeaving); // the forced-end notice can't be dismissed

            _panels.Root.OnResumeClicked += Close;
            _panels.Root.OnSettingsClicked += OpenSettings;
            _panels.Root.OnLeaveClicked += AskToLeave;
        }

        private void OnEnable() => _input.Value.OnPlayerCancel += HandlePlayerCancel;

        private void OnDisable()
        {
            if (ServiceLocator.TryResolve(out IInputReadService input)) input.OnPlayerCancel -= HandlePlayerCancel;
        }

        private void OnDestroy()
        {
            _panels.Root.OnResumeClicked -= Close;
            _panels.Root.OnSettingsClicked -= OpenSettings;
            _panels.Root.OnLeaveClicked -= AskToLeave;
            _menu.Dispose();
        }

        /// <summary>
        /// Shows the forced-disconnect notice above the blackout. The caller (PauseMenuFlowCoordinator) has
        /// already started LoadingScreenController.PlayForcedDisconnectSequence(); this is only the UI side.
        /// </summary>
        public void ShowForcedSessionEnd(SessionEndReason reason)
        {
            _isLeaving = true;

            if (_registry.Value.TryGetFirst<LoadingScreenController>(out var loadingScreen))
                _gameUIHost.RaiseAboveBlackout(loadingScreen.BlackoutCanvasSortingOrder);
            else
                Debug.LogWarning($"[{nameof(PauseMenuController)}] LoadingScreenController not found — forced-end message may render behind the blackout.");

            if (!_isOpen)
            {
                _isOpen = true;
                _gameUIHost.EnterUIMode(_menu.Input);
            }

            HideSheets();
            _panels.ForcedEnd.SetMessageText(BuildForcedEndMessage(reason));
            _menu.Open(_panels.ForcedEnd);
        }

        /// <summary>Called by PauseMenuFlowCoordinator once the forced-disconnect blackout is cleared.</summary>
        public void RestoreDefaultCanvasSortingOrder() => _gameUIHost.RestoreDefaultSortingOrder();

        /// <summary>
        /// In-place restart (GameRestartCoordinator): closes the menu without touching GameState,
        /// which the restart owns along with input blocking. Idempotent.
        /// </summary>
        public void ResetForRestart()
        {
            _isLeaving = false;
            if (!_isOpen) return;

            _isOpen = false;
            HideSheets();
            _gameUIHost.ExitUIMode(_menu.Input);
        }

        private void HandlePlayerCancel()
        {
            if (_isOpen || _isLeaving) return;
            Open();
        }

        private void Open()
        {
            // EnterPauseMenu() refuses while GameState is still MainMenu (the Game-scene intro fade).
            // Touch UI/input only if it was accepted, or pause UI and GameState desync.
            if (!_gameState.Value.EnterPauseMenu()) return;

            _isOpen = true;
            _menu.Open(_panels.Root);
            _gameUIHost.EnterUIMode(_menu.Input);
        }

        private void Close()
        {
            if (!_isOpen || _isLeaving) return;
            if (!_gameState.Value.EnterGame()) return; // mirrors Open()

            _isOpen = false;
            HideSheets();
            _gameUIHost.ExitUIMode(_menu.Input);
        }

        // A "keep the new screen mode?" question can't be answered once the sheets are gone: go back now.
        private void HideSheets()
        {
            _menu.RevertPendingDisplaySettings();
            _menu.Stack.CloseAll();
        }

        private void OpenSettings() => _menu.Open(_panels.Settings);

        // Not PaperMenu.Ask: after LEAVE the slip stays up while the session shuts down under it.
        private void AskToLeave()
        {
            ConfirmationUIPanel slip = _panels.LeaveConfirm;
            slip.Ask(message: null, HandleLeaveConfirmed, () => _menu.Close(slip), confirmCooldown: false);
            _menu.Open(slip);
        }

        private void HandleLeaveConfirmed()
        {
            _isLeaving = true;
            OnLeaveRequested?.Invoke();
        }

        // ─── Dev (UiCheats) ─────────────────────────────────────────────────────

        /// <summary>Dev: LEAVE without the slip, the same path as the confirmed button. False if already leaving.</summary>
        public bool Dev_Leave()
        {
            if (_isLeaving) return false;
            HandleLeaveConfirmed();
            return true;
        }

        /// <summary>Dev: opens a pause sheet as its button would: pause, settings, leave (the LEAVE? slip).</summary>
        public bool Dev_Open(string sheet)
        {
            if (_isLeaving) return false;
            if (!_isOpen) Open();
            if (!_isOpen) return false; // GameState refused (intro fade)
            switch (sheet)
            {
                case "pause": return true;
                case "settings": OpenSettings(); return true;
                case "leave": AskToLeave(); return true;
                default: return false;
            }
        }

        /// <summary>Dev: closes the top sheet, the whole pause menu when at its root.</summary>
        public void Dev_Close()
        {
            if (!_isOpen || _isLeaving) return;
            if (_menu.Stack.IsInRoot) Close();
            else _menu.Stack.Back();
        }

        public string Dev_Describe() => !_isOpen ? "pause closed" : $"pause open, top={(_menu.Stack.Top != null ? _menu.Stack.Top.name : "none")}";

        private static string BuildForcedEndMessage(SessionEndReason reason) => reason switch
        {
            SessionEndReason.LobbyClosed => Loc.T("THE CREW WAS CLOSED BY ITS HOST.\n\nRETURNING TO THE MAIN MENU."),
            SessionEndReason.Kicked => Loc.T("YOU WERE REMOVED FROM THE CREW.\n\nRETURNING TO THE MAIN MENU."),
            SessionEndReason.HostLost => Loc.T("THE CONNECTION TO THE CREW HOST WAS LOST.\n\nRETURNING TO THE MAIN MENU."),
            _ => Loc.T("THE SESSION ENDED.\n\nRETURNING TO THE MAIN MENU."),
        };
    }
}
