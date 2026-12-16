using Avgurenok.API;
using UnityEngine;

namespace Avgurenok.UI
{
    /// <summary>Every sheet of the main menu, wired by the paper menu builder.</summary>
    public class MainMenuPanels : MonoBehaviour
    {
        [SerializeField, RequiredValue] private MainMenuUIPanel _rootPanel;
        [SerializeField, RequiredValue] private SettingsUIPanel _settingsPanel;
        [SerializeField, RequiredValue] private SettingsHost _settingsHost;
        [SerializeField, RequiredValue] private LobbyRoomUIPanel _lobbyRoomPanel;
        [SerializeField, RequiredValue] private LobbyLoadingUIPanel _lobbyLoadingPanel;
        [SerializeField, RequiredValue] private LobbyListUIPanel _lobbyListPanel;
        [SerializeField, RequiredValue] private PasswordEntryUIPanel _hostPasswordEntryPanel;
        [SerializeField, RequiredValue] private PasswordEntryUIPanel _clientPasswordEntryPanel;
        [SerializeField, RequiredValue] private PasswordEntryUIPanel _joinCodeEntryPanel;
        [SerializeField, RequiredValue] private MessageUIPanel _errorPanel;
        [SerializeField, RequiredValue] private MessageUIPanel _messagePanel;
        [SerializeField, RequiredValue] private ConfirmationUIPanel _confirmationPanel;
        [SerializeField, RequiredValue] private NameEntryUIPanel _nameEntryPanel;
        [SerializeField, RequiredValue] private HairColorUIPanel _hairColorPanel;
        [SerializeField, RequiredValue] private ContributorCardUI _contributorCard;
        [SerializeField, RequiredValue] private LanguageCard _languageCard;
        [Header("Wardrobe (outfit meta shop)")]
        [SerializeField, RequiredValue] private WardrobeEntry _wardrobeEntry;
        [SerializeField, RequiredValue] private SovereignSticker _balanceSticker;
        [SerializeField, RequiredValue] private WardrobeUIPanel _wardrobePanel;
        [SerializeField, RequiredValue] private AnalyticsConsentUIPanel _analyticsConsentPanel;

        [SerializeField, RequiredValue] private MicNoticeUIPanel _micNoticePanel;
        [SerializeField, RequiredValue] private ShiftReportUIPanel _shiftReportPanel;

        [Header("Account")]
        [SerializeField, RequiredValue] private AccountFormUIPanel _signInPanel;
        [SerializeField, RequiredValue] private AccountFormUIPanel _signUpPanel;
        [Tooltip("Small slip for a refused sign-in/sign-up; its only line goes back to the form.")]
        [SerializeField, RequiredValue] private MessageUIPanel _accountRefusalPanel;
        [Tooltip("Small slip for a successful sign-in/sign-up/sign-out.")]
        [SerializeField, RequiredValue] private MessageUIPanel _accountNoticePanel;

        public AccountFormUIPanel SignIn => _signInPanel;
        public AccountFormUIPanel SignUp => _signUpPanel;
        public MessageUIPanel AccountRefusal => _accountRefusalPanel;
        public MessageUIPanel AccountNotice => _accountNoticePanel;

        public MicNoticeUIPanel MicNotice => _micNoticePanel;
        public ShiftReportUIPanel ShiftReport => _shiftReportPanel;
        public MainMenuUIPanel Root => _rootPanel;
        public SettingsUIPanel Settings => _settingsPanel;
        public SettingsHost SettingsHost => _settingsHost;
        public LobbyRoomUIPanel LobbyRoom => _lobbyRoomPanel;
        public LobbyLoadingUIPanel LobbyLoadingPanel => _lobbyLoadingPanel;
        public LobbyListUIPanel LobbyListPanel => _lobbyListPanel;
        public PasswordEntryUIPanel HostPasswordEntryPanel => _hostPasswordEntryPanel;
        public PasswordEntryUIPanel ClientPasswordEntryPanel => _clientPasswordEntryPanel;
        public PasswordEntryUIPanel JoinCodeEntryPanel => _joinCodeEntryPanel;
        public MessageUIPanel ErrorPanel => _errorPanel;
        public MessageUIPanel MessagePanel => _messagePanel;
        public ConfirmationUIPanel ConfirmationPanel => _confirmationPanel;
        public NameEntryUIPanel NameEntry => _nameEntryPanel;
        public HairColorUIPanel HairColor => _hairColorPanel;
        public ContributorCardUI ContributorCard => _contributorCard;
        public LanguageCard LanguageCard => _languageCard;
        public WardrobeEntry WardrobeEntry => _wardrobeEntry;
        public SovereignSticker BalanceSticker => _balanceSticker;
        public WardrobeUIPanel Wardrobe => _wardrobePanel;
        public AnalyticsConsentUIPanel AnalyticsConsent => _analyticsConsentPanel;

        public UIPanel[] AllUIPanels => new UIPanel[]
        {
            _rootPanel, _settingsPanel, _lobbyRoomPanel, _lobbyLoadingPanel, _lobbyListPanel,
            _hostPasswordEntryPanel, _clientPasswordEntryPanel, _joinCodeEntryPanel,
            _errorPanel, _messagePanel, _confirmationPanel, _nameEntryPanel, _hairColorPanel, _analyticsConsentPanel,
            _micNoticePanel, _signInPanel, _signUpPanel, _accountRefusalPanel, _accountNoticePanel,
            _shiftReportPanel, _wardrobePanel,
        };
    }
}
