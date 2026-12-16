using Avgurenok.API;
using System;
using UnityEngine;
using Avgurenok.Gameplay;

namespace Avgurenok.UI
{
    /// <summary>
    /// Scene-local root of the paper main menu. Owns the PaperMenu and the navigation that needs no lobby
    /// service (which slip opens from which line), then registers so LobbyFlowCoordinator can attach
    /// the lobby use cases through the screen verbs below.
    /// </summary>
    [RequireComponent(typeof(Canvas))]
    public partial class MainMenuUIHost : MonoBehaviour, IRuntimable
    {
        [SerializeField, RequiredValue] private MainMenuPanels _panels;
        [SerializeField, RequiredValue] private LobbyRoomUIAdviser _lobbyRoomUIAdviser;

        public MainMenuPanels Panels => _panels;
        public LobbyRoomUIAdviser LobbyRoomUIAdviser => _lobbyRoomUIAdviser;
        public PaperMenu Menu { get; private set; }

        private readonly CompositeDisposable _disposables = new();
        private AccountFlow _accountFlow;
        private bool _registered;

        private readonly Lazy<IRuntimeRegistry> _registry = new(() => ServiceLocator.Resolve<IRuntimeRegistry>());
        private readonly Lazy<IInputWriteService> _input = new(() => ServiceLocator.Resolve<IInputWriteService>());
        private readonly Lazy<IPlayerLocalProfile> _profile = new(() => ServiceLocator.Resolve<IPlayerLocalProfile>());

        private void Start()
        {
            Menu = new PaperMenu(_panels.AllUIPanels, hideCovered: false);
            Menu.BindSettings(_panels.Settings, _panels.SettingsHost, _panels.ConfirmationPanel);
            Menu.Open(_panels.Root);

            MainMenuUIPanel root = _panels.Root;
            LobbyListUIPanel list = _panels.LobbyListPanel;
            void OpenSettings() => Menu.Open(_panels.Settings);
            void OpenHostPassword() => Menu.Open(_panels.HostPasswordEntryPanel);
            void OpenJoinCode() => Menu.Open(_panels.JoinCodeEntryPanel);
            _disposables.AddSubscriptions(
                (() => root.OnSettingsClicked += OpenSettings, () => root.OnSettingsClicked -= OpenSettings),
                (() => root.OnNewPasswordCrewClicked += OpenHostPassword, () => root.OnNewPasswordCrewClicked -= OpenHostPassword),
                (() => list.OnRequestJoinByCode += OpenJoinCode, () => list.OnRequestJoinByCode -= OpenJoinCode),
                (() => list.OnRequestJoinByPassword += OpenClientPassword, () => list.OnRequestJoinByPassword -= OpenClientPassword),
                (() => Menu.Stack.OnChanged += RefreshCard, () => Menu.Stack.OnChanged -= RefreshCard),
                (() => _profile.Value.OnNicknameResolved += RequireName, () => _profile.Value.OnNicknameResolved -= RequireName));
            // The name slip and the reports notice can't be dismissed: each needs an answer.
            _disposables.Add(Menu.AddCancelHandler(() => Menu.Stack.Top == _panels.NameEntry || Menu.Stack.Top == _panels.AnalyticsConsent || Menu.Stack.Top == _panels.MicNotice));
            var cardInspector = _panels.ContributorCard.GetComponent<PaperCardInspector>();
            if (cardInspector != null) _disposables.Add(Menu.AddCancelHandler(cardInspector.TryCollapse));
            ContributorCardUI card = _panels.ContributorCard;
            SettingsUIPanel settings = _panels.Settings;
            _disposables.AddSubscriptions(
                (() => settings.OnResetProgressClicked += AskResetProgress, () => settings.OnResetProgressClicked -= AskResetProgress),
                (() => settings.OnDeleteAccountClicked += AskDeleteAccount, () => settings.OnDeleteAccountClicked -= AskDeleteAccount));
            _disposables.AddSubscriptions((() => card.OnHairColorClicked += OpenHairColor, () => card.OnHairColorClicked -= OpenHairColor));
            WardrobeEntry wardrobeEntry = _panels.WardrobeEntry;
            SovereignSticker sticker = _panels.BalanceSticker;
            _disposables.AddSubscriptions(
                (() => wardrobeEntry.OnOpenClicked += OpenWardrobe, () => wardrobeEntry.OnOpenClicked -= OpenWardrobe),
                (() => sticker.OnClicked += OpenWardrobe, () => sticker.OnClicked -= OpenWardrobe));
            if (ServiceLocator.TryResolve(out IAccountService account)) _accountFlow = new AccountFlow(this, _panels, account);
            else Debug.LogError("[MainMenuUIHost] IAccountService is not registered: the card's account lines do nothing.", this);
            RefreshCard();
            RequireName(null);
            AskForReports();
            WatchMicrophone();

            _input.Value.SetActionMapToUI();
            _input.Value.PushUIHandler(Menu.Input);

            _registry.Value.Register(this);
            _registered = true;
        }

        private void OnDestroy()
        {
            if (_registered && ServiceLocator.TryResolve(out IRuntimeRegistry registry)) registry.Unregister(this);
            if (Menu != null && ServiceLocator.TryResolve(out IInputWriteService input)) input.PopUIHandler(Menu.Input);
            _accountFlow?.Dispose();
            _disposables.Dispose();
            Menu?.Dispose();
        }

        // ─── Microphone blocked ───────────────────────────────────────────────

        private const string MicBlocked =
            "YOUR MICROPHONE IS BLOCKED. THE CREW CANNOT HEAR YOU; YOU CAN STILL HEAR THEM.\n\n" +
            "ALLOW THE MICROPHONE IN THE BROWSER'S SITE SETTINGS (THE ICON LEFT OF THE ADDRESS), THEN REJOIN THE CREW.";
        private const string MicBlockedMacHint =
            "ON A MAC ALSO CHECK SYSTEM SETTINGS > PRIVACY & SECURITY > MICROPHONE: YOUR BROWSER MUST BE ON.";

        // Once per launch: every rejoin would report it again.
        [Unity.Scripting.LifecycleManagement.AutoStaticsCleanup]
        private static bool s_micBlockedShown;

        private void WatchMicrophone()
        {
            if (!ServiceLocator.TryResolve(out IVoiceChatAvailabilityService voice)) return;
            _disposables.AddSubscriptions((() => voice.OnStatusChanged += OnVoiceStatus, () => voice.OnStatusChanged -= OnVoiceStatus));
            OnVoiceStatus(voice.Status);
        }

        private void OnVoiceStatus(VoiceChatAvailability status)
        {
            if (status != VoiceChatAvailability.MicrophoneUnavailable || s_micBlockedShown || Menu == null) return;
            s_micBlockedShown = true;
            string text = Loc.T(MicBlocked);
            if (IsMac) text += "\n\n" + Loc.T(MicBlockedMacHint);
            ShowMessage(text);
        }

        private static bool IsMac =>
            Application.platform == RuntimePlatform.OSXPlayer ||
            SystemInfo.operatingSystem.IndexOf("Mac", StringComparison.OrdinalIgnoreCase) >= 0;

        // ─── Screen verbs for the lobby flow ──────────────────────────────────

        /// <summary>Opens the target sheet invisibly under the wait slip; EndWaiting reveals it.</summary>
        public void ShowWaiting(UIPanel target)
        {
            Menu.Open(target, reveal: false);
            Menu.Stack.Hide(target);
            Menu.Open(_panels.LobbyLoadingPanel);
        }

        public void EndWaiting(UIPanel target)
        {
            Menu.Close(_panels.LobbyLoadingPanel);
            Menu.Stack.Show(target);
        }

        public void CloseWaiting() => Menu.Close(_panels.LobbyLoadingPanel);

        /// <summary>Wait slip over whatever sheet is showing, with a line saying what is going on.</summary>
        public void ShowStatusWaiting(string status)
        {
            Menu.Open(_panels.LobbyLoadingPanel);
            _panels.LobbyLoadingPanel.SetStatus(status);
        }

        public void SetWaitStatus(string status) => _panels.LobbyLoadingPanel.SetStatus(status);

        /// <summary>Drops the wait slip and lays the crew form on top (a crew joined from outside the list).</summary>
        public void OpenCrewForm(bool asHost)
        {
            CloseWaiting();
            Menu.Open(_panels.LobbyRoom);
            _panels.LobbyRoom.SetHostControls(asHost);
        }

        public void CloseCrewForm()
        {
            Menu.Close(_panels.LobbyRoom);
            Menu.Close(_panels.LobbyLoadingPanel);
        }

        /// <summary>Error slip; a second error while one is open is dropped (the first one is the cause).</summary>
        public void ShowError(string text)
        {
            if (Menu.Stack.Contains(_panels.ErrorPanel)) return;
            _panels.ErrorPanel.SetMessageText(text);
            Menu.Open(_panels.ErrorPanel);
        }

        public void ShowMessage(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            _panels.MessagePanel.SetMessageText(text);
            Menu.Open(_panels.MessagePanel);
        }

        /// <summary>The incident report of a lost run, on top of whatever sheet is open (the crew form after a return).</summary>
        public void ShowShiftReport(ShiftReport report)
        {
            if (report == null) return;
            _panels.ShiftReport.Show(report);
            Menu.Open(_panels.ShiftReport);
        }

        public void Ask(string message, Action onConfirm, bool confirmCooldown = true) =>
            Menu.Ask(_panels.ConfirmationPanel, message, onConfirm, confirmCooldown: confirmCooldown);

        // ─── Navigation ───────────────────────────────────────────────────────

        private void OpenClientPassword(string lobbyId)
        {
            _panels.ClientPasswordEntryPanel.SetTargetId(lobbyId);
            Menu.Open(_panels.ClientPasswordEntryPanel);
        }

        /// <summary>
        /// No name yet (first launch, or the profile was reset): the name slip goes over the first sheet and
        /// stays until a valid name is saved. Every crew line sits under it, so a placeholder never reaches a lobby.
        /// </summary>
        private void RequireName(string _)
        {
            if (_profile.Value.HasSignature || Menu.Stack.Contains(_panels.NameEntry)) return;
            Menu.Stack.ReturnToRoot();
            Menu.Open(_panels.NameEntry);
            AskForReports(); // ReturnToRoot closed an unanswered notice: back on top
        }

        /// <summary>
        /// Reports notice on top of everything (the name slip waits under it), once per launch: a return to
        /// the menu after a run does not ask again.
        /// </summary>
        private void AskForReports()
        {
            // Mic notice goes first so the reports notice lands on top of it and it shows right after.
            if (MicNoticeUIPanel.ShouldShowThisLaunch && !Menu.Stack.Contains(_panels.MicNotice))
                Menu.Open(_panels.MicNotice);
            if (!ServiceLocator.TryResolve(out IAnalyticsConsentService consent))
            {
                Debug.LogError("[MainMenuUIHost] IAnalyticsConsentService is not registered: the reports notice is skipped.", this);
                return;
            }
            if (consent.ShouldAskThisLaunch && !Menu.Stack.Contains(_panels.AnalyticsConsent))
                Menu.Open(_panels.AnalyticsConsent);
        }

        // The card belongs to the first sheet only: any other sheet gets the desk to itself.
        private void AskResetProgress()
        {
            Ask(Loc.T("RESET ALL PROGRESS?\n\nSTATISTICS, RECORDS, SOVEREIGNS AND BOUGHT UNIFORMS GO BACK TO ZERO, AS ON THE FIRST DAY. YOUR NAME, HAIR COLOR AND SIGN-IN STAY. THIS CANNOT BE UNDONE."),
                () => ResetProgressAsync().Forget());
        }

        private async Cysharp.Threading.Tasks.UniTaskVoid ResetProgressAsync()
        {
            try
            {
                // keepWallet false: the Sovereign balance and the bought items go too (account: the cloud copy is overwritten).
                await ServiceLocator.Resolve<IPlayerStatsService>().ResetAsync(keepWallet: false);
                ServiceLocator.Resolve<IPlayerInfoWriteService>().SetOutfit(default); // a bought uniform is no longer owned
                ShowMessage(Loc.T("YOUR PROGRESS IS RESET."));
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[MainMenuUIHost] Progress reset failed: {ex}");
                ShowError(Loc.T("THE PROGRESS COULD NOT BE RESET. CHECK THE CONNECTION AND TRY AGAIN."));
            }
        }

        // One explicit slip; its YES stays locked for the confirm cooldown so a stray double click can't pass it.
        private void AskDeleteAccount()
        {
            Ask(Loc.T("DELETE YOUR ACCOUNT FOREVER?\n\nYOUR PLAYER, NAME, STATISTICS, SOVEREIGNS AND BOUGHT UNIFORMS ARE ERASED FROM THE SERVER AND FROM THIS DEVICE. THEY CANNOT BE RESTORED, NOT EVEN BY US."),
                () => DeleteAccountAsync().Forget());
        }

        private async Cysharp.Threading.Tasks.UniTaskVoid DeleteAccountAsync()
        {
            if (!ServiceLocator.TryResolve(out IAccountService account) || account.Mode == AccountMode.Unavailable)
            {
                Debug.LogError("[MainMenuUIHost] Account deletion asked with no account service (offline launch?).", this);
                ShowError(Loc.T("ACCOUNTS ARE OFF IN THIS LAUNCH."));
                return;
            }
            try
            {
                await account.DeleteAccountAsync();
                ShowMessage(Loc.T("YOUR ACCOUNT IS DELETED. THE GAME NOW STARTS YOU AS A NEW PLAYER."));
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[MainMenuUIHost] Account deletion failed: {ex}");
                ShowError(Loc.T("THE ACCOUNT COULD NOT BE DELETED. CHECK THE CONNECTION AND TRY AGAIN."));
            }
        }

        private void OpenHairColor()
        {
            if (_panels.ContributorCard.TryGetComponent(out PaperCardInspector inspector)) inspector.TryCollapse();
            Menu.Open(_panels.HairColor);
        }

        /// <summary>Opens the wardrobe from the desk (entry, balance sticker, cheat meta.shop open).</summary>
        public void OpenWardrobe()
        {
            if (!Menu.Stack.IsInRoot) return; // only from the desk, never over a crew form or a slip
            if (_panels.ContributorCard.TryGetComponent(out PaperCardInspector inspector)) inspector.TryCollapse();
            Menu.Open(_panels.Wardrobe);
        }

        // The wardrobe keeps the desk: the profile shows the try-on and the balance, the right cards slide out and back.
        private void RefreshCard()
        {
            bool desk = Menu.Stack.IsInRoot || Menu.Stack.Top == _panels.Wardrobe;
            _panels.ContributorCard.gameObject.SetActive(desk);
            _panels.LanguageCard.gameObject.SetActive(desk);
            _panels.WardrobeEntry.gameObject.SetActive(desk);
        }
    }
}
