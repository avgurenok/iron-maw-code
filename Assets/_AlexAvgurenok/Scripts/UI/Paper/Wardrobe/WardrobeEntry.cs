using Avgurenok.API;
using Avgurenok.Gameplay;
using DG.Tweening;
using System;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Avgurenok.UI
{
    /// <summary>
    /// The wardrobe's way in, on the main menu's right: a nail, the player's current coat on its hanger, the boot pair
    /// pegged to its hem, a kraft WARDROBE tag on a string. No hint text: the pieces swing when the pointer brushes them
    /// and a click opens the shop. While some unowned piece is affordable, a sparkle now and then winks on the tag.
    /// </summary>
    public class WardrobeEntry : MonoBehaviour, IPointerEnterHandler
    {
        [SerializeField, RequiredValue] private OutfitCatalogSO _outfits;
        [SerializeField, RequiredValue] private Button _button;
        [SerializeField, RequiredValue] private RawImage _coat;
        [SerializeField, RequiredValue] private PaperPendulum _coatSwing;
        [SerializeField, RequiredValue] private RawImage _boots;
        [SerializeField, RequiredValue] private PaperPendulum _bootsSwing;
        [SerializeField, RequiredValue] private PaperPendulum _tagSwing;
        [SerializeField, RequiredValue] private RectTransform _sparkle;
        [Tooltip("Screen px per art pixel (1080p reference).")]
        [SerializeField, Min(1f)] private float _coatScale = 7f;
        [SerializeField, Min(1f)] private float _bootsScale = 5f;
        [SerializeField, Min(1f)] private float _affordableWinkEvery = 3.5f;

        public event Action OnOpenClicked;

        private IPlayerLocalProfile _profile;
        private ISovereignWallet _wallet;
        private bool _affordable;
        private float _nextWink;
        private Sequence _wink;

        private void Awake()
        {
            _button.onClick.AddListener(HandleClick);
            _sparkle.localScale = Vector3.zero;
        }

        private void OnDestroy() => _button.onClick.RemoveListener(HandleClick);

        private void OnEnable()
        {
            if (ServiceLocator.TryResolve(out _profile)) _profile.OnOutfitChanged += HandleOutfitChanged;
            if (ServiceLocator.TryResolve(out _wallet))
            {
                _wallet.OnBalanceChanged += HandleBalanceChanged;
                _wallet.OnOwnershipChanged += RefreshAffordable;
            }
            Render();
            RefreshAffordable();
        }

        private void OnDisable()
        {
            if (_profile != null) _profile.OnOutfitChanged -= HandleOutfitChanged;
            if (_wallet != null)
            {
                _wallet.OnBalanceChanged -= HandleBalanceChanged;
                _wallet.OnOwnershipChanged -= RefreshAffordable;
            }
            _wink?.Kill(true);
        }

        private void HandleOutfitChanged(PlayerOutfit _)
        {
            Render();
            Brush(1.6f); // a new coat is hung: it swings in
        }

        private void HandleBalanceChanged(long _, long __) => RefreshAffordable();

        /// <summary>Shows the saved outfit (or a preview); the pieces keep their swing.</summary>
        public void Render(PlayerOutfit? preview = null)
        {
            PlayerOutfit outfit = preview ?? (_profile != null ? _profile.Outfit : default);
            Show(_coat, _outfits.Get(OutfitSlot.Uniform, outfit.Uniform), _coatScale);
            Show(_boots, _outfits.Get(OutfitSlot.Boots, outfit.Boots), _bootsScale);
        }

        private static void Show(RawImage image, OutfitPieceSO piece, float scale)
        {
            Texture2D art = piece != null ? piece.HangArt : null;
            image.enabled = art != null;
            if (art == null) return;
            image.texture = art;
            image.rectTransform.sizeDelta = new Vector2(art.width, art.height) * scale;
        }

        private void RefreshAffordable()
        {
            _affordable = false;
            if (_wallet == null || !_wallet.IsInitialized) return;
            long balance = _wallet.Balance;
            foreach (string id in _outfits.AllIds)
            {
                int price = _wallet.PriceOf(id);
                if (price > 0 && price <= balance && !_wallet.Owns(id))
                {
                    _affordable = true;
                    break;
                }
            }
        }

        public void OnPointerEnter(PointerEventData eventData)
        {
            Brush(1f);
            WardrobeSounds.Play(WardrobeSound.Brush);
        }

        private void HandleClick()
        {
            Brush(2.2f);
            OnOpenClicked?.Invoke();
        }

        private void Brush(float strength)
        {
            float side = UnityEngine.Random.value < 0.5f ? -1f : 1f;
            _coatSwing.Kick(side * 60f * strength);
            _bootsSwing.Kick(-side * 90f * strength);
            _tagSwing.Kick(side * 120f * strength);
        }

        private void Update()
        {
            if (!_affordable || Time.unscaledTime < _nextWink) return;
            _nextWink = Time.unscaledTime + _affordableWinkEvery * UnityEngine.Random.Range(0.7f, 1.4f);
            _wink?.Kill(true);
            _sparkle.localScale = Vector3.zero;
            _sparkle.localRotation = Quaternion.identity;
            _wink = DOTween.Sequence().SetUpdate(true).SetLink(gameObject)
                .Append(_sparkle.DOScale(1f, 0.16f).SetEase(Ease.OutBack))
                .Join(_sparkle.DOLocalRotate(new Vector3(0f, 0f, 45f), 0.55f))
                .Append(_sparkle.DOScale(0f, 0.3f).SetEase(Ease.InCubic))
                .OnKill(() => { if (_sparkle != null) _sparkle.localScale = Vector3.zero; });
        }
    }
}
