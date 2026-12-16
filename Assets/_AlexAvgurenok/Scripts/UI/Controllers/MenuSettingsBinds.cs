using Avgurenok.API;
using System;
using Avgurenok.Gameplay;

namespace Avgurenok.UI
{
    /// <summary>
    /// Settings form inside a PaperMenu: APPLY closes the form and applies; a screen-mode change then asks
    /// "keep it?" on a yes/no slip with a countdown. Esc on that slip is its "no", i.e. revert.
    /// </summary>
    public sealed class MenuSettingsBinds : IDisposable
    {
        private readonly PaperMenu _menu;
        private readonly SettingsUIPanel _panel;
        private readonly SettingsHost _host;
        private readonly ConfirmationUIPanel _dialog;
        private readonly CompositeDisposable _disposables = new();

        private bool _isAsking;

        public MenuSettingsBinds(PaperMenu menu, SettingsUIPanel panel, SettingsHost host, ConfirmationUIPanel dialog)
        {
            _menu = menu;
            _panel = panel;
            _host = host;
            _dialog = dialog;

            _disposables.AddSubscriptions(
                (() => _panel.OnApplyAndExitClicked += HandleApply, () => _panel.OnApplyAndExitClicked -= HandleApply),
                (() => _host.OnDisplayConfirmationRequired += Ask, () => _host.OnDisplayConfirmationRequired -= Ask),
                (() => _host.OnDisplayCountdownTick += UpdateCountdown, () => _host.OnDisplayCountdownTick -= UpdateCountdown),
                (() => _host.OnDisplayConfirmationResolved += HandleResolved, () => _host.OnDisplayConfirmationResolved -= HandleResolved));
        }

        public void RevertPending()
        {
            if (_host.IsAwaitingDisplayConfirmation) _host.RevertDisplaySettings();
        }

        // The form closes first, so the question lies over whatever was under the form.
        private void HandleApply()
        {
            _menu.Close(_panel);
            _host.HandleApplyAndExit();
        }

        private void Ask()
        {
            _isAsking = true;
            _menu.Ask(_dialog, BuildMessage(0), _host.KeepDisplaySettings, _host.RevertDisplaySettings);
        }

        private void UpdateCountdown(int secondsRemaining)
        {
            if (_isAsking) _dialog.UpdateMessage(BuildMessage(secondsRemaining));
        }

        // The countdown can resolve on its own (timeout); close the slip only if it is still ours.
        private void HandleResolved()
        {
            if (!_isAsking) return;
            _isAsking = false;
            _menu.Close(_dialog);
        }

        private static string BuildMessage(int secondsRemaining)
        {
            string countdown = secondsRemaining > 0 ? $"{secondsRemaining}" : "--";
            return Loc.F("THE SCREEN MODE CHANGED.\n\nIF YOU CAN READ THIS, CONFIRM IT.\n\nGOING BACK IN {0} S.", countdown);
        }

        public void Dispose() => _disposables.Dispose();
    }
}
