using UnityEngine;
using System;
using Avgurenok.API;
using Cysharp.Threading.Tasks;

namespace Avgurenok.Core
{
    [DefaultExecutionOrder(-1000)]
    internal class PlayerInfoManager : MonoBehaviour, IPlayerLocalProfile, IPlayerInfoWriteService
    {
        [SerializeField, ReadOnly] private string _nickname;
        public string Nickname => _nickname;

        [SerializeField, ReadOnly] private string _playerId;
        public string PlayerId => _playerId;

        [SerializeField, ReadOnly] private string _sessionId;
        public string SessionId => _sessionId;

        [SerializeField, ReadOnly] private byte _hairColor;
        public byte HairColor => _hairColor;

        [Tooltip("The saved choice (PlayerPrefs). What is worn = this limited to owned pieces (ISovereignWallet.Wearable).")]
        [SerializeField, ReadOnly] private PlayerOutfit _outfit;
        [SerializeField, ReadOnly] private PlayerOutfit _worn;
        private bool _wornKnown;
        private ISovereignWallet _wallet;

        /// <summary>
        /// The saved choice limited to owned pieces. The choice itself stays saved, so a piece hidden by a sign-out or an
        /// unreadable record comes back with its ownership (OnOutfitChanged fires both ways).
        /// </summary>
        public PlayerOutfit Outfit
        {
            get
            {
                if (!LinkWallet()) return default;
                if (!_wornKnown)
                {
                    PlayerOutfit worn = _wallet.Wearable(_outfit); // may load the wallet (and re-enter via the event)
                    _worn = worn;
                    _wornKnown = true;
                }
                return _worn;
            }
        }

        [SerializeField, ReadOnly] private bool _hasSignature;
        public bool HasSignature => _hasSignature;

        public DateTime? ProfileCreationDate { get; private set; }
        public TimeSpan SystemUptime { get; private set; }
        public string TimeZoneName { get; private set; }
        public DateTime SystemLocalTime { get; private set; }


        public DateTime CurrentLocalTime => DateTime.Now;
        public TimeSpan CurrentUptime => SystemUptime + TimeSpan.FromSeconds(Time.realtimeSinceStartupAsDouble);


        [SerializeField] private PlayerNicknamesSO _nicknames;

        [Tooltip("Regenerates the placeholder nickname on every launch. Only matters before the operator signs — a signed name is never overwritten.")]
        [SerializeField] private bool _newNicknameEverySession;

        public event Action<string> OnNicknameResolved;
        public event Action<byte> OnHairColorChanged;
        public event Action<PlayerOutfit> OnOutfitChanged;

        private void Awake()
        {
            InitializePlayerId();
            InitializeNickname();
            InitializeHairColor();
            _outfit = PlayerOutfit.Unpack(PlayerPrefs.GetInt(Keys.Outfit, 0));
            InitializeSystemFacts();
            _sessionId = Guid.NewGuid().ToString();
        }

        private void InitializeSystemFacts()
        {
            ProfileCreationDate = SystemFactsResolver.ResolveProfileCreationDate();
            SystemUptime = SystemFactsResolver.SystemUptime();

            var (zoneName, localTime) = SystemFactsResolver.ResolveTimeZoneSnapshot();
            TimeZoneName = zoneName;
            SystemLocalTime = localTime;
        }

        private void InitializePlayerId()
        {
            if (PlayerPrefs.HasKey("PlayerId"))
            {
                _playerId = PlayerPrefs.GetString("PlayerId");
                return;
            }

            _playerId = Guid.NewGuid().ToString();
            PlayerPrefs.SetString("PlayerId", _playerId);
            PlayerPrefs.Save();
        }

        // 🖋️ Two different things live in this field. Before the operator signs, it holds a
        // throwaway placeholder so nothing downstream (lobby, registry, voice) ever sees an
        // empty name; after SIGN it holds what the player actually wrote, and is never
        // regenerated again — _newNicknameEverySession stops applying the moment a signature exists.
        private void InitializeNickname()
        {
            // A signature without a stored name is a wiped/edited registry, not a signed
            // operator — treat it as unsigned so the terminal asks for the hand again.
            _hasSignature = PlayerPrefs.GetInt(Keys.OperatorSigned, 0) == 1 && PlayerPrefs.HasKey(Keys.Nickname);

            if (_hasSignature)
            {
                _nickname = PlayerPrefs.GetString(Keys.Nickname);
                return;
            }

            if (_newNicknameEverySession || !PlayerPrefs.HasKey(Keys.Nickname))
                GenerateAndSaveNewNickname();
            else
                _nickname = PlayerPrefs.GetString(Keys.Nickname);
        }

        // Locked decision: the Windows user name never enters the game; SIGN is the only nickname source.
        // This wrapper is intentionally kept but uncalled, so the path can be restored with one call.
#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
        private async UniTaskVoid ResolveWindowsNicknameAsync()
        {
            string resolved = await UniTask.RunOnThreadPool(WindowsFullNameResolver.Resolve);
            SetNickname(resolved);
        }
#endif

        /// <summary>
        /// The register line is written here and nowhere else. Called by the terminal's SIGN
        /// command, so reaching this method IS the signature — the flag goes up with the name. ✍️
        /// </summary>
        public void SetNickname(string newName)
        {
            if (string.IsNullOrWhiteSpace(newName))
            {
                Debug.LogWarning($"[{nameof(PlayerInfoManager)}] Refused an empty nickname — keeping \"{_nickname}\".");
                return;
            }

            // 🔠 Enforced here, once, regardless of what case the operator typed — every reader
            // (terminal card, crew manifest, lobby, voice roster) can then trust Nickname is
            // already upper-invariant instead of re-normalizing it themselves.
            string upper = newName.ToUpperInvariant();

            _nickname = upper;
            _hasSignature = true;

            PlayerPrefs.SetString(Keys.Nickname, upper);
            PlayerPrefs.SetInt(Keys.OperatorSigned, 1);
            PlayerPrefs.Save();

            OnNicknameResolved?.Invoke(upper);
        }

        /// <summary>
        /// Erases the operator's own record from PlayerPrefs (nickname + signed flag) and
        /// drops back to an anonymous placeholder. PlayerId is NOT touched. Used by the terminal's RELIEVE command. ✍️
        /// </summary>
        public void RelieveOperator()
        {
            PlayerPrefs.DeleteKey(Keys.Nickname);
            PlayerPrefs.DeleteKey(Keys.OperatorSigned);
            PlayerPrefs.Save();

            _hasSignature = false;
            GenerateAndSaveNewNickname();
            // A fresh local record gets a fresh random hair color, like a new profile.
            SetHairColor(HairPalette.RandomIndex());

            OnNicknameResolved?.Invoke(_nickname);
        }

        public void ForgetUser()
        {
            InitializePlayerId();
            InitializeNickname();
            InitializeHairColor();
            OnHairColorChanged?.Invoke(_hairColor);
            SetOutfit(default);
            OnNicknameResolved?.Invoke(_nickname);
        }

        // Nobody is asked to pick one: a profile that never chose gets a random color, kept from then on.
        private void InitializeHairColor()
        {
            int stored = PlayerPrefs.GetInt(Keys.HairColor, -1);
            if (stored >= 0 && stored < HairPalette.Count)
            {
                _hairColor = (byte)stored;
                return;
            }

            _hairColor = HairPalette.RandomIndex();
            PlayerPrefs.SetInt(Keys.HairColor, _hairColor);
            PlayerPrefs.Save();
        }

        public void SetHairColor(byte index)
        {
            if (index == _hairColor && PlayerPrefs.HasKey(Keys.HairColor)) return;
            _hairColor = index;
            PlayerPrefs.SetInt(Keys.HairColor, index);
            PlayerPrefs.Save();
            OnHairColorChanged?.Invoke(index);
        }

        public void SetOutfit(PlayerOutfit outfit)
        {
            if (outfit != default && (!LinkWallet() || !_wallet.OwnsOutfit(outfit)))
            {
                Debug.LogWarning($"[{nameof(PlayerInfoManager)}] Outfit {outfit} refused: a piece is not owned" +
                                 (_wallet == null || !_wallet.IsInitialized ? " (the wallet is not ready)." : "."));
                return;
            }
            if (outfit != _outfit)
            {
                _outfit = outfit;
                PlayerPrefs.SetInt(Keys.Outfit, outfit.Pack());
                PlayerPrefs.Save();
            }
            UpdateWorn();
        }

        // Resolved on first use, never in Awake (the wallet loads lazily; services may not be registered yet).
        private bool LinkWallet()
        {
            if (_wallet == null)
            {
                if (!ServiceLocator.TryResolve(out ISovereignWallet wallet)) return false;
                _wallet = wallet;
                _wallet.OnOwnershipChanged += HandleOwnershipChanged;
            }
            return _wallet.IsInitialized;
        }

        private void HandleOwnershipChanged()
        {
            if (_wornKnown) UpdateWorn(); // not known yet: the first read is computing it right now
        }

        private void UpdateWorn()
        {
            PlayerOutfit worn = LinkWallet() ? _wallet.Wearable(_outfit) : default;
            bool changed = !_wornKnown || worn != _worn;
            _worn = worn;
            _wornKnown = true;
            if (changed) OnOutfitChanged?.Invoke(worn);
        }

        private void OnDestroy()
        {
            if (_wallet != null) _wallet.OnOwnershipChanged -= HandleOwnershipChanged;
        }

        /// <summary>Placeholder name for an unsigned terminal. Does NOT count as a signature.</summary>
        public void GenerateAndSaveNewNickname()
        {
            string randomNumber;
            var random = UnityEngine.Random.value;

            if (random > 0.17f)
                randomNumber = "0" + UnityEngine.Random.Range(0, 5).ToString();
            else randomNumber = UnityEngine.Random.Range(10, 100).ToString();

            string nickname = _nicknames.Nicknames.Count > 0
                ? _nicknames.Nicknames[UnityEngine.Random.Range(0, _nicknames.Nicknames.Count)] + "-" + randomNumber
                : "Asset" + "-" + UnityEngine.Random.Range(1000, 10000);

            _nickname = nickname;
            PlayerPrefs.SetString(Keys.Nickname, nickname);
            PlayerPrefs.Save();
        }
    }
}
