using Avgurenok.API;
using DG.Tweening;
using System;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;

namespace Avgurenok.UI
{
    /// <summary>
    /// The Sovereign balance sticker on the Worker Profile: coin + number. Every balance change counts the number to the
    /// new value (~0.4 s; spend counts down, credit up), twitches the sticker and floats a +N / -N. Never a hard jump,
    /// except where a count would lie:
    /// <list type="bullet">
    /// <item>first value after load, and any account switch (sign in/out): SNAP. Counting 0 → 342 at boot would read as
    /// a gift, and another account's balance is not a change;</item>
    /// <item>back in the menu after a run with new Sovereigns: COUNT from the last number this sticker showed (same
    /// account), after a short beat, so the earnings are seen.</item>
    /// </list>
    /// Reads only <see cref="ISovereignWallet"/>; the number it remembers between menu visits is display state, not data.
    /// A click opens the wardrobe.
    /// </summary>
    public partial class SovereignSticker : MonoBehaviour, IPointerEnterHandler, IPointerClickHandler
    {
        [SerializeField, RequiredValue] private RectTransform _body;
        [SerializeField, RequiredValue] private RectTransform _coin;
        [SerializeField, RequiredValue] private TMP_Text _amount;
        [Tooltip("Floating +N / -N over the sticker.")]
        [SerializeField, RequiredValue] private TMP_Text _delta;
        [SerializeField, RequiredValue] private RectTransform _sparkle;
        [Tooltip("Sticker width = this + the number's printed width (the coin and the margins), at least _minWidth.")]
        [SerializeField] private float _widthPadding = 80f;
        [SerializeField] private float _minWidth = 132f;

        [SerializeField, Min(0.05f)] private float _countSeconds = 0.4f;
        [Tooltip("Pause before the after-run count, so the menu has settled and the eye finds the sticker.")]
        [SerializeField, Min(0f)] private float _returnDelay = 0.9f;
        [SerializeField] private Vector2 _sparkleEvery = new(5f, 12f);
        [SerializeField] private Color _creditColor = new(0.18f, 0.45f, 0.2f, 1f);
        [SerializeField] private Color _spendColor = new(0.66f, 0.13f, 0.11f, 1f);

        public event Action OnClicked;

        // Display memory across menu visits (the menu scene reloads after a run): what this sticker last showed, for whom.
        [Unity.Scripting.LifecycleManagement.AutoStaticsCleanup] private static long s_lastShown = -1;
        [Unity.Scripting.LifecycleManagement.AutoStaticsCleanup] private static string s_lastKey;

        private ISovereignWallet _wallet;
        private IAccountService _account;
        private bool _ready;
        private long _target;
        private float _shown;
        private long _printed = long.MinValue;
        private string _key;
        private float _lastTick, _nextSparkle, _retryAt;
        private Quaternion _bodyRest;
        private Vector2 _deltaRest;
        private Tween _count;
        private Sequence _twitch, _float, _spark;

        private void Awake()
        {
            _bodyRest = _body.localRotation;
            _deltaRest = _delta.rectTransform.anchoredPosition;
            _delta.alpha = 0f;
            _sparkle.localScale = Vector3.zero;
        }

        private void OnEnable()
        {
            if (ServiceLocator.TryResolve(out _wallet)) _wallet.OnBalanceChanged += HandleBalanceChanged;
            else Debug.LogError("[SovereignSticker] ISovereignWallet is not registered: the sticker shows a dash.", this);
            ServiceLocator.TryResolve(out _account);
            _nextSparkle = Time.unscaledTime + UnityEngine.Random.Range(_sparkleEvery.x, _sparkleEvery.y);
            _ready = false;
            TryShowFirst();
        }

        private void OnDisable()
        {
            if (_wallet != null) _wallet.OnBalanceChanged -= HandleBalanceChanged;
            _count?.Kill();
            _twitch?.Kill(true);
            _float?.Kill(true);
            _spark?.Kill(true);
        }

        private string AccountKey() => _account == null ? "?" : _account.Mode == AccountMode.Online ? "A:" + _account.Username : "L";

        private void TryShowFirst()
        {
            if (_wallet == null || !_wallet.IsInitialized)
            {
                _amount.text = "-";
                _retryAt = Time.unscaledTime + 0.5f;
                return;
            }
            _ready = true;
            long balance = _wallet.Balance;
            string key = AccountKey();
            if (s_lastShown >= 0 && s_lastKey == key && s_lastShown != balance)
            {
                // Back from a run: show the old number, then count to the new one.
                Snap(s_lastShown, key);
                CountTo(balance, _returnDelay);
            }
            else Snap(balance, key);
        }

        private void HandleBalanceChanged(long _, long balance)
        {
            if (!_ready)
            {
                TryShowFirst();
                return;
            }
            string key = AccountKey();
            if (key != _key) Snap(balance, key); // signed in or out: another wallet, not a change
            else if (balance != _target) CountTo(balance, 0f); // the first event after load repeats what is shown
        }

        private void Snap(long balance, string key)
        {
            _count?.Kill();
            _key = key;
            _target = balance;
            _shown = balance;
            Print();
            Remember();
        }

        private void CountTo(long balance, float delay)
        {
            long from = _target;
            _target = balance;
            Remember();
            _count?.Kill();
            _count = DOTween.To(() => _shown, v => { _shown = v; Print(); }, balance, _countSeconds)
                .SetDelay(delay).SetEase(Ease.OutCubic).SetUpdate(true).SetLink(gameObject)
                .OnStart(() => Celebrate(balance - from));
        }

        // The sticker is cut to its number: a short balance does not sit on a long empty strip.
        private void Fit()
        {
            var rt = (RectTransform)transform;
            float width = Mathf.Max(_minWidth, _widthPadding + _amount.GetPreferredValues(_amount.text).x);
            if (!Mathf.Approximately(rt.sizeDelta.x, width)) rt.sizeDelta = new Vector2(width, rt.sizeDelta.y);
        }

        private void Remember()
        {
            s_lastShown = _target;
            s_lastKey = _key;
        }

        private void Print()
        {
            long value = (long)Mathf.Round(_shown);
            if (value == _printed) return;
            bool counting = _printed != long.MinValue && _count != null && _count.IsActive();
            _printed = value;
            _amount.text = value.ToString(System.Globalization.CultureInfo.InvariantCulture);
            Fit();
            if (counting && Time.unscaledTime - _lastTick > 0.045f)
            {
                _lastTick = Time.unscaledTime;
                WardrobeSounds.Play(WardrobeSound.CountTick);
            }
        }

        // The twitch, the floating difference and, for a credit, a coin flip and a twinkle.
        private void Celebrate(long change)
        {
            bool credit = change > 0;
            Twitch(credit ? 7f : -7f);
            _float?.Kill(true);
            _delta.text = (credit ? "+" : "-") + Math.Abs(change).ToString(System.Globalization.CultureInfo.InvariantCulture);
            _delta.color = credit ? _creditColor : _spendColor;
            RectTransform d = _delta.rectTransform;
            d.anchoredPosition = _deltaRest;
            _delta.alpha = 1f;
            _float = DOTween.Sequence().SetUpdate(true).SetLink(gameObject)
                .Join(d.DOAnchorPosY(_deltaRest.y + 34f, 1.1f).SetEase(Ease.OutCubic))
                .Insert(0.55f, DOTween.To(() => _delta.alpha, a => _delta.alpha = a, 0f, 0.55f))
                .OnKill(() => { if (d != null) d.anchoredPosition = _deltaRest; });
            if (!credit) return;
            WardrobeSounds.Play(WardrobeSound.Credit);
            _coin.DOKill(true);
            _coin.localRotation = Quaternion.identity;
            _coin.DOLocalRotate(new Vector3(0f, 360f, 0f), 0.5f, RotateMode.FastBeyond360).SetUpdate(true).SetLink(gameObject)
                .OnKill(() => { if (_coin != null) _coin.localRotation = Quaternion.identity; });
            Twinkle();
        }

        private void Twitch(float degrees)
        {
            _twitch?.Kill(true);
            _body.localRotation = _bodyRest;
            _body.localScale = Vector3.one;
            _twitch = DOTween.Sequence().SetUpdate(true).SetLink(gameObject)
                .Join(_body.DOPunchRotation(new Vector3(0f, 0f, degrees), 0.4f, 9, 0.6f))
                .Join(_body.DOPunchScale(Vector3.one * 0.08f, 0.3f, 6, 0.5f))
                .OnKill(() =>
                {
                    if (_body == null) return;
                    _body.localRotation = _bodyRest;
                    _body.localScale = Vector3.one;
                });
        }

        private void Twinkle()
        {
            _spark?.Kill(true);
            var parent = (RectTransform)_sparkle.parent;
            Vector2 half = parent.rect.size * 0.5f;
            _sparkle.anchoredPosition = new Vector2(UnityEngine.Random.Range(-half.x, half.x) * 0.9f, UnityEngine.Random.value < 0.5f ? half.y : -half.y);
            _sparkle.localScale = Vector3.zero;
            _sparkle.localRotation = Quaternion.identity;
            _spark = DOTween.Sequence().SetUpdate(true).SetLink(gameObject)
                .Append(_sparkle.DOScale(1f, 0.18f).SetEase(Ease.OutBack))
                .Join(_sparkle.DOLocalRotate(new Vector3(0f, 0f, 45f), 0.6f))
                .Append(_sparkle.DOScale(0f, 0.35f).SetEase(Ease.InCubic))
                .OnKill(() => { if (_sparkle != null) _sparkle.localScale = Vector3.zero; });
        }

        private void Update()
        {
            if (!_ready && Time.unscaledTime >= _retryAt) TryShowFirst();
            if (Time.unscaledTime < _nextSparkle) return;
            _nextSparkle = Time.unscaledTime + UnityEngine.Random.Range(_sparkleEvery.x, _sparkleEvery.y);
            Twinkle();
        }

        public void OnPointerEnter(PointerEventData eventData) => Twitch(3f);

        public void OnPointerClick(PointerEventData eventData) => OnClicked?.Invoke();
    }
}
