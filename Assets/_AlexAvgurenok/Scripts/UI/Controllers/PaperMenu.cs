using Avgurenok.API;
using System;
using System.Collections.Generic;

namespace Avgurenok.UI
{
    /// <summary>
    /// Shared core of the paper main and pause menus: the sheet stack, Esc = back, yes/no slips and the
    /// settings form. Hosts (MainMenuUIHost, PauseMenuController) add only what is theirs.
    /// </summary>
    /// <remarks>
    /// Esc order: host cancel handlers (newest first) → a yes/no slip on top answers "no" → close the top
    /// sheet → on the root, OnCancelAtRoot. A sheet's own BACK/CANCEL/OK line closes that sheet.
    /// </remarks>
    public sealed class PaperMenu : IDisposable
    {
        public UIPanelsOperator Stack { get; }
        /// <summary>Push on the UI input stack while this menu has focus.</summary>
        public IUIInputHandler Input => _input;
        public event Action OnCancelAtRoot;

        private readonly MenuCancelInputHandler _input = new();
        private readonly List<Func<bool>> _cancelHandlers = new();
        private readonly CompositeDisposable _disposables = new();
        private MenuSettingsBinds _settings;

        /// <param name="panels">Every sheet of the menu; each is initialized once and starts closed.</param>
        /// <param name="hideCovered">One sheet visible at a time instead of slips over a visible sheet.</param>
        public PaperMenu(IEnumerable<UIPanel> panels, bool hideCovered)
        {
            Stack = new UIPanelsOperator(hideCovered);

            foreach (UIPanel panel in panels)
            {
                panel.gameObject.SetActive(false);
                panel.Initialize();
                UIPanel p = panel;
                void Close() => Stack.Close(p);
                Subs.Subscribe(() => p.OnCloseRequested += Close, () => p.OnCloseRequested -= Close, _disposables);
            }

            _input.Initialize();
            _input.OnCancel += Cancel;
        }

        public void Open(UIPanel panel, bool reveal = true) => Stack.Open(panel, reveal);
        public bool Close(UIPanel panel) => Stack.Close(panel);

        /// <summary>Opens the slip; either answer closes it first, then runs its callback.</summary>
        /// <param name="message">Null keeps the text authored on the slip.</param>
        public void Ask(ConfirmationUIPanel dialog, string message, Action onConfirm, Action onCancel = null,
            bool confirmCooldown = false)
        {
            dialog.Ask(message,
                () => { Close(dialog); onConfirm?.Invoke(); },
                () => { Close(dialog); onCancel?.Invoke(); },
                confirmCooldown);
            Open(dialog);
        }

        /// <summary>Binds the settings form and its "keep the new screen mode?" countdown to a yes/no slip.</summary>
        public void BindSettings(SettingsUIPanel panel, SettingsHost host, ConfirmationUIPanel dialog)
        {
            _settings?.Dispose();
            _settings = new MenuSettingsBinds(this, panel, host, dialog);
        }

        /// <summary>Answers a pending screen-mode question with "go back" (the menu is going away).</summary>
        public void RevertPendingDisplaySettings() => _settings?.RevertPending();

        /// <summary>A handler returning true consumes Esc. Dispose the result to remove it.</summary>
        public IDisposable AddCancelHandler(Func<bool> handler)
        {
            _cancelHandlers.Add(handler);
            return new DisposableAction(() => _cancelHandlers.Remove(handler));
        }

        public void Cancel()
        {
            for (int i = _cancelHandlers.Count - 1; i >= 0; i--)
                if (_cancelHandlers[i]()) return;

            if (Stack.Top is ConfirmationUIPanel dialog) { dialog.Cancel(); return; }
            if (Stack.IsInRoot) { OnCancelAtRoot?.Invoke(); return; }
            Stack.Back();
        }

        public void Dispose()
        {
            _settings?.Dispose();
            _disposables.Dispose();
            _input.Dispose();
            _cancelHandlers.Clear();
        }
    }
}
