using Avgurenok.API;
using System;
using TMPro;
using UnityEngine;
using UnityEngine.Serialization;
using UnityEngine.UI;
using Avgurenok.Gameplay;

namespace Avgurenok.UI
{
    /// <summary>
    /// The contributor's index card in the corner of the main menu: name (editable in place), the career statistics block and
    /// where the record is kept (local or account) with the account lines. No dates: the game never states when
    /// anything happens. PaperCardInspector raises it for a closer look.
    /// </summary>
    public class ContributorCardUI : MonoBehaviour
    {
        [SerializeField, RequiredValue] private TMP_Text _nameText;
        [SerializeField, RequiredValue] private Button _changeButton;
        [SerializeField, RequiredValue] private TMP_Text _changeLabel;
        [SerializeField, RequiredValue] private TMP_InputField _nameInput;
        [SerializeField, RequiredValue] private TMP_Text _noteText;

        [Header("Statistics (values only; the labels are built in)")]
        [SerializeField, RequiredValue] private TMP_Text _averageText;
        [SerializeField, RequiredValue] private TMP_Text _totalText;
        [SerializeField, RequiredValue] private TMP_Text _runsText;
        [SerializeField, RequiredValue] private TMP_Text _daysText;
        [SerializeField, RequiredValue] private TMP_Text _bestText;

        [Header("Contribution (Remnants)")]
        [SerializeField, RequiredValue] private TMP_Text _efficiencyText;
        [SerializeField, RequiredValue, FormerlySerializedAs("_vouchersText")] private TMP_Text _moneyText;
        [SerializeField, RequiredValue, FormerlySerializedAs("_bestShiftVouchersText")] private TMP_Text _bestShiftMoneyText;
        [SerializeField, RequiredValue] private TMP_Text _longestText;

        [SerializeField, RequiredValue, FormerlySerializedAs("_ratingText")] private TMP_Text _recordText;

        [Header("Appearance")]
        [SerializeField, RequiredValue] private Button _hairButton;
        [Tooltip("Tinted with the hair color: the hair layer of the ID photo.")]
        [SerializeField, RequiredValue] private Graphic _hairFill;
        [Tooltip("Uniform pieces (index = saved outfit): their PortraitCoat / PortraitRespirator tint the photo.")]
        [SerializeField, RequiredValue] private OutfitCatalogSO _outfits;
        [Tooltip("White-mask coat layer of the ID photo; main shade = PortraitCoatShade (see PaperUIKit.BuildPortrait).")]
        [SerializeField, RequiredValue] private Graphic _coatFill;
        [SerializeField, Range(1, 255)] private byte _coatShade = 220;
        [Tooltip("White-mask respirator layer of the ID photo; main shade = PortraitRespiratorShade.")]
        [SerializeField, RequiredValue] private Graphic _respiratorFill;
        [SerializeField, Range(1, 255)] private byte _respiratorShade = 150;
        [Tooltip("White-mask button layer of the ID photo (full white = the sampled color).")]
        [SerializeField, RequiredValue] private Graphic _buttonsFill;

        [Header("Account")]
        [SerializeField, RequiredValue] private TMP_Text _storageText;
        [SerializeField, RequiredValue] private Button _signInButton;
        [SerializeField, RequiredValue] private Button _signUpButton;
        [SerializeField, RequiredValue] private Button _signOutButton;

        public event Action OnSignInClicked;
        public event Action OnSignUpClicked;
        public event Action OnSignOutClicked;
        public event Action OnHairColorClicked;

        private readonly Lazy<IPlayerLocalProfile> _profile = new(() => ServiceLocator.Resolve<IPlayerLocalProfile>());
        private readonly Lazy<IPlayerInfoWriteService> _writer = new(() => ServiceLocator.Resolve<IPlayerInfoWriteService>());
        private readonly Lazy<IMenuSoundService> _sounds = new(() => ServiceLocator.Resolve<IMenuSoundService>());
        private readonly Lazy<IAccountService> _account = new(() => ServiceLocator.Resolve<IAccountService>());
        private readonly Lazy<IPlayerStatsService> _stats = new(() => ServiceLocator.Resolve<IPlayerStatsService>());
        private readonly Lazy<ICustomCursorService> _cursor = new(() => ServiceLocator.Resolve<ICustomCursorService>());

        private bool _editing;
        private PlayerOutfit? _preview;

        /// <summary>Wardrobe try-on: the ID photo wears this outfit until Preview(null). Nothing is saved.</summary>
        public void Preview(PlayerOutfit? outfit)
        {
            _preview = outfit;
            RenderAppearance();
        }

        private void Awake()
        {
            _nameInput.characterLimit = OperatorSignature.MaxLength;
            _nameInput.onSubmit.AddListener(Commit);
            _nameInput.onDeselect.AddListener(_ => Cancel());
            _changeButton.onClick.AddListener(Toggle);
            _signInButton.onClick.AddListener(() => OnSignInClicked?.Invoke());
            _signUpButton.onClick.AddListener(() => OnSignUpClicked?.Invoke());
            _signOutButton.onClick.AddListener(() => OnSignOutClicked?.Invoke());
            _hairButton.onClick.AddListener(() => OnHairColorClicked?.Invoke());
        }

        private void OnEnable()
        {
            _profile.Value.OnNicknameResolved += HandleNameChanged;
            _account.Value.OnChanged += RenderAccount;
            _stats.Value.Changed += RenderStats;
            _profile.Value.OnHairColorChanged += HandleHairChanged;
            _profile.Value.OnOutfitChanged += HandleOutfitChanged;
            Loc.Changed += HandleLanguageChanged;
            SetEditing(false);
            Render();
        }

        // Every runtime-set line is translated at write time, so a language switch must rewrite them.
        private void HandleLanguageChanged()
        {
            if (!_editing) SetEditing(false);
            Render();
        }

        private void OnDisable()
        {
            Loc.Changed -= HandleLanguageChanged;
            _profile.Value.OnNicknameResolved -= HandleNameChanged;
            _profile.Value.OnHairColorChanged -= HandleHairChanged;
            _profile.Value.OnOutfitChanged -= HandleOutfitChanged;
            if (ServiceLocator.TryResolve(out IAccountService account)) account.OnChanged -= RenderAccount;
            if (ServiceLocator.TryResolve(out IPlayerStatsService stats)) stats.Changed -= RenderStats;
            // A try-on must not outlive the card on the cursor sleeve; OnEnable pushes the photo's coat again.
            if (_preview.HasValue && ServiceLocator.TryResolve(out ICustomCursorService cursor))
            {
                OutfitPieceSO worn = _outfits.Get(OutfitSlot.Uniform, _profile.Value.Outfit.Uniform);
                if (worn != null) cursor.SetTintColor(worn.PortraitCoat);
            }
            _editing = false;
        }

        private void OnDestroy()
        {
            _nameInput.onSubmit.RemoveAllListeners();
            _nameInput.onDeselect.RemoveAllListeners();
            _changeButton.onClick.RemoveAllListeners();
            _signInButton.onClick.RemoveAllListeners();
            _signUpButton.onClick.RemoveAllListeners();
            _signOutButton.onClick.RemoveAllListeners();
            _hairButton.onClick.RemoveAllListeners();
        }

        private void HandleNameChanged(string _) => Render();

        private void HandleHairChanged(byte _) => RenderAppearance();

        private void HandleOutfitChanged(PlayerOutfit _) => RenderAppearance();

        private void RenderAppearance()
        {
            _hairFill.color = HairPalette.ColorOf(_profile.Value.HairColor);
            OutfitPieceSO uniform = _outfits.Get(OutfitSlot.Uniform, (_preview ?? _profile.Value.Outfit).Uniform);
            if (uniform == null) return; // empty catalog: the photo keeps its built-in colors
            _coatFill.color = MaskTint.Lift(uniform.PortraitCoat, _coatShade);
            _respiratorFill.color = MaskTint.Lift(uniform.PortraitRespirator, _respiratorShade);
            _buttonsFill.color = uniform.PortraitButtons;
            // The hand cursor's sleeve wears the coat on the photo (wardrobe try-ons included).
            _cursor.Value.SetTintColor(uniform.PortraitCoat);
        }

        private void Render()
        {
            IPlayerLocalProfile profile = _profile.Value;
            _nameText.text = profile.Nickname;
            if (!_editing)
                _noteText.text = profile.HasSignature ? string.Empty : Loc.T("NAME NOT WRITTEN YET. CLICK CHANGE.");
            RenderStats();
            RenderAppearance();
            RenderAccount();
        }

        private void RenderStats()
        {
            PlayerStatsSnapshot s = _stats.Value.Current;
            _averageText.text = Loc.F("{0} PER SHIFT", StatsText.Km(s.AverageRunMeters));
            _recordText.text = StatsText.Km(s.BestRunMeters);
            _totalText.text = StatsText.Km(s.TotalMeters);
            _runsText.text = StatsText.Shifts(s.Runs);
            _daysText.text = StatsText.Days((int)Math.Min(s.TotalDays, int.MaxValue));
            _bestText.text = StatsText.Km(s.BestRunMeters);
            _longestText.text = StatsText.Days(s.LongestShiftDays);
            _efficiencyText.text = StatsText.MoneyPerDay(s.MoneyPerDay);
            _moneyText.text = StatsText.Money(s.TotalMoney);
            _bestShiftMoneyText.text = StatsText.Money(s.BestShiftMoney);
        }

        // One whole sentence per platform: the device word is inflected in some languages.
#if UNITY_WEBGL
        private static string LocalRecordTitle => Loc.T("LOCAL RECORD: THIS BROWSER ONLY");
#else
        private static string LocalRecordTitle => Loc.T("LOCAL RECORD: THIS COMPUTER ONLY");
#endif

        // Plain words first: any player must see at a glance whether the record survives a cleared browser.
        private void RenderAccount()
        {
            IAccountService account = _account.Value;
            AccountMode mode = account.Mode;
            switch (mode)
            {
                case AccountMode.Online:
                    _storageText.text = Loc.F("ONLINE RECORD: {0}", account.Username);
                    _storageText.color = PaperPalette.Ink;
                    break;
                case AccountMode.Local:
                    _storageText.text = LocalRecordTitle;
                    _storageText.color = PaperPalette.Stamp;
                    break;
                default:
                    _storageText.text = LocalRecordTitle;
                    _storageText.color = PaperPalette.Stamp;
                    break;
            }

            bool idle = !account.IsBusy;
            _signInButton.interactable = idle && mode == AccountMode.Local;
            _signUpButton.interactable = idle && mode == AccountMode.Local;
            _signOutButton.interactable = idle && mode == AccountMode.Online;
        }

        private void Toggle()
        {
            if (_editing) Commit(_nameInput.text);
            else SetEditing(true);
        }

        private void SetEditing(bool editing)
        {
            _editing = editing;
            _nameText.gameObject.SetActive(!editing);
            _nameInput.gameObject.SetActive(editing);
            _changeLabel.text = editing ? Loc.T("[ SAVE ]") : Loc.T("[ CHANGE ]");
            if (!editing) return;

            _nameInput.text = _profile.Value.HasSignature ? _profile.Value.Nickname : string.Empty;
            _noteText.text = NameRules.Hint;
            _nameInput.ActivateInputField();
            _nameInput.Select();
        }

        private void Commit(string raw)
        {
            if (!_editing) return;
            if (!OperatorSignature.TryNormalize(raw, out string name, out SignatureRejection rejection))
            {
                _noteText.text = NameRules.Refusal(rejection);
                _sounds.Value.Play(MenuSoundEvent.Error);
                _nameInput.ActivateInputField();
                return;
            }

            _editing = false;
            _writer.Value.SetNickname(name);
            SetEditing(false);
            _noteText.text = Loc.T("NAME SAVED.");
            Render();
        }

        // Clicking away keeps the old name; only Enter or SAVE writes.
        private void Cancel()
        {
            if (!_editing) return;
            // The SAVE click itself deselects the field first; let that click commit instead.
            if (IsPointerOver(_changeButton)) return;
            SetEditing(false);
            Render();
        }

        private static bool IsPointerOver(Button button)
        {
            var system = UnityEngine.EventSystems.EventSystem.current;
            if (system == null || button == null) return false;
            var pointer = new UnityEngine.EventSystems.PointerEventData(system)
            {
                position = UnityEngine.InputSystem.Mouse.current != null
                    ? UnityEngine.InputSystem.Mouse.current.position.ReadValue()
                    : Vector2.zero,
            };
            var hits = new System.Collections.Generic.List<UnityEngine.EventSystems.RaycastResult>();
            system.RaycastAll(pointer, hits);
            foreach (var hit in hits)
                if (hit.gameObject.transform.IsChildOf(button.transform)) return true;
            return false;
        }
    }
}
