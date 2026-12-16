using Avgurenok.API;
using Avgurenok.Gameplay;
using Cysharp.Threading.Tasks;
using DG.Tweening;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace Avgurenok.UI
{
    /// <summary>
    /// The main-menu wardrobe (outfit meta shop, design in [[project_iron_maw_meta_shop]]). Opening takes the main sheet
    /// down and slides the right-column cards away; two clotheslines carry the catalog (coats on hangers, boot pairs by
    /// the laces, a couple of spare hangers), a receipt on the right prints the selected piece. The Worker Profile's ID
    /// photo tries the selected uniform on; nothing is saved until WEAR.
    /// Data only through <see cref="ISovereignWallet"/> (owned, price, buy) and the outfit catalog; nothing is cached:
    /// every wallet or outfit event re-reads and redraws. X, TAB or Esc closes the whole wardrobe.
    /// </summary>
    public class WardrobeUIPanel : UIPanel
    {
        [Serializable]
        private class Row
        {
            public OutfitSlot slot;
            public RectTransform container;
            public WardrobeItemView template;
            [Tooltip("Line ends, panel px from the top center (x right, y down).")]
            public Vector2 from, to;
            public float sag = 30f;
            [Tooltip("Item centers along the line, 0..1; extra items beyond this list are spread evenly.")]
            public float[] slots = Array.Empty<float>();
            [Tooltip("Screen px per art px.")]
            public float scale = 5f;
            [Tooltip("Tag string start relative to the art's bottom edge.")]
            public float tagDrop = 6f;
            [Tooltip("Empty hangers bunched at the line's end (coats only).")]
            public float[] spareHangers = Array.Empty<float>();
            public bool pegs;
            [Tooltip("Art row that sits on the line (coats: inside the hook's curl). 0 = the art's top edge.")]
            public float hookRow;
            [Tooltip("Hook pixels behind the rope, art px from the hook's center (x from..to); a rope piece is drawn over them. Zero = none.")]
            public Vector2 hookBack;
            [Tooltip("The same for the spare hangers (drawn at this row's scale).")]
            public Vector2 spareHookBack;
        }

        [SerializeField, RequiredValue] private OutfitCatalogSO _outfits;
        [SerializeField] private Row[] _rows = Array.Empty<Row>();
        [SerializeField, RequiredValue] private Image _segmentTemplate;
        [SerializeField, RequiredValue] private RectTransform _nailTemplate;
        [SerializeField, RequiredValue] private RectTransform _pegTemplate;
        [SerializeField, RequiredValue] private RectTransform _spareHangerTemplate;
        [SerializeField, RequiredValue] private WardrobeReceipt _receipt;
        [SerializeField, RequiredValue] private RectTransform _receiptHolder;
        [SerializeField, RequiredValue] private ContributorCardUI _card;
        [Tooltip("The main sheet: taken down (dropped below the screen) while the wardrobe is open.")]
        [SerializeField] private RectTransform[] _takeDown = Array.Empty<RectTransform>();
        [Tooltip("Right-column cards (entry, language): slid off to the right while the wardrobe is open.")]
        [SerializeField] private RectTransform[] _slideAway = Array.Empty<RectTransform>();

        private readonly List<WardrobeItemView> _views = new();
        private readonly List<PaperPendulum> _spares = new();
        private readonly Dictionary<RectTransform, Vector2> _homes = new();
        private ISovereignWallet _wallet;
        private IPlayerLocalProfile _profile;
        private IPlayerInfoWriteService _writer;
        private WardrobeItemView _selected;
        private CancellationTokenSource _refresh;
        private Sequence _scene;
        private bool _open;
        private bool _leaving; // closed, still active while the lines fly up; input off
        private bool _destroying;

        protected override void OnInitialize()
        {
            foreach (Row row in _rows) BuildRow(row);
            _receipt.OnActionClicked += HandleAction;
            _receipt.OnCloseClicked += RequestClose;
        }

        // ─── Layout ───────────────────────────────────────────────────────────

        private static Vector2 OnLine(Row row, float t)
        {
            Vector2 p = Vector2.Lerp(row.from, row.to, t);
            p.y += row.sag * 4f * t * (1f - t);
            return new Vector2(p.x, -p.y);
        }

        private void BuildRow(Row row)
        {
            row.template.gameObject.SetActive(false);
            const int segments = 24;
            for (int i = 0; i < segments; i++)
                Rope(row, OnLine(row, i / (float)segments), OnLine(row, (i + 1) / (float)segments), 2f);
            foreach (float t in new[] { 0f, 1f })
            {
                RectTransform nail = Instantiate(_nailTemplate, row.container);
                nail.gameObject.SetActive(true);
                nail.anchoredPosition = OnLine(row, t);
            }
            foreach (float t in row.spareHangers)
            {
                RectTransform spare = Instantiate(_spareHangerTemplate, row.container);
                spare.gameObject.SetActive(true);
                spare.anchoredPosition = OnLine(row, t);
                if (spare.TryGetComponent(out PaperPendulum swing)) _spares.Add(swing);
                RopeOverHook(row, t, row.spareHookBack);
            }

            // Premium pieces hang at the right end (user 2026-12-08); catalog order otherwise.
            List<OutfitPieceSO> pieces = _outfits.Of(row.slot).Where(p => p != null).OrderBy(p => p.Premium ? 1 : 0).ToList();
            for (int i = 0; i < pieces.Count; i++)
            {
                OutfitPieceSO piece = pieces[i];
                if (piece == null) continue;
                float t = i < row.slots.Length ? row.slots[i] : (i + 0.5f) / pieces.Count;
                WardrobeItemView view = Instantiate(row.template, row.container);
                view.gameObject.SetActive(true);
                var rt = (RectTransform)view.transform;
                rt.anchoredPosition = OnLine(row, t);
                view.Bind(piece, row.scale, row.tagDrop, row.hookRow);
                view.OnClicked += Select;
                _views.Add(view);
                RopeOverHook(row, t, row.hookBack);
                if (!row.pegs) continue;
                RectTransform peg = Instantiate(_pegTemplate, row.container);
                peg.gameObject.SetActive(true);
                peg.anchoredPosition = rt.anchoredPosition;
            }
        }

        private void Rope(Row row, Vector2 a, Vector2 b, float overlap)
        {
            Image seg = Instantiate(_segmentTemplate, row.container);
            seg.gameObject.SetActive(true);
            var rt = seg.rectTransform;
            rt.anchoredPosition = a;
            rt.sizeDelta = new Vector2(Vector2.Distance(a, b) + overlap, rt.sizeDelta.y);
            rt.localEulerAngles = new Vector3(0f, 0f, Mathf.Atan2(b.y - a.y, b.x - a.x) * Mathf.Rad2Deg);
        }

        // A short rope piece over the back half of a hook (drawn after it): the hook reads as hung ON the line.
        private void RopeOverHook(Row row, float t, Vector2 back)
        {
            if (back == Vector2.zero) return;
            Vector2 dir = (OnLine(row, t + 0.01f) - OnLine(row, t - 0.01f)).normalized;
            Vector2 p = OnLine(row, t);
            Rope(row, p + dir * (back.x * row.scale), p + dir * (back.y * row.scale), 0f);
        }

        // ─── Open / close ─────────────────────────────────────────────────────

        public override void HandleOpen()
        {
            base.HandleOpen();
            if (_open) return;
            _open = true;
            if (_leaving)
            {
                _leaving = false;
                HandleEnableInput();
            }
            ServiceLocator.TryResolve(out _wallet);
            ServiceLocator.TryResolve(out _profile);
            ServiceLocator.TryResolve(out _writer);
            if (_wallet == null) Debug.LogError("[WardrobeUIPanel] ISovereignWallet is not registered: nothing can be bought.", this);
            if (_wallet != null)
            {
                _wallet.OnBalanceChanged += HandleBalanceChanged;
                _wallet.OnOwnershipChanged += Render;
            }
            if (_profile != null) _profile.OnOutfitChanged += HandleOutfitChanged;

            WardrobeSounds.Play(WardrobeSound.Open);
            AnimateScene(open: true);
            Render();
            Select(WornView(OutfitSlot.Uniform) ?? (_views.Count > 0 ? _views[0] : null), quiet: true);
            RefreshAsync().Forget();
        }

        public override void HandleClose()
        {
            if (_open)
            {
                _open = false;
                _refresh?.Cancel();
                _refresh?.Dispose();
                _refresh = null;
                if (_wallet != null)
                {
                    _wallet.OnBalanceChanged -= HandleBalanceChanged;
                    _wallet.OnOwnershipChanged -= Render;
                }
                if (_profile != null) _profile.OnOutfitChanged -= HandleOutfitChanged;
                _card.Preview(null);
                if (_selected != null) _selected.SetSelected(false);
                _selected = null;
                WardrobeSounds.Play(WardrobeSound.Close);
                AnimateScene(open: false);
            }
            base.HandleClose();
        }

        /// <summary>The lines and the receipt fly up the way they came; the sheet deactivates when the exit ends.</summary>
        protected override void Deactivate()
        {
            if (_open || _destroying || _scene == null || !_scene.IsActive() || !gameObject.activeInHierarchy)
            {
                base.Deactivate();
                return;
            }
            _leaving = true;
            HandleDisableInput();
        }

        // Account mode: merge the cloud copy first (another device may have bought or earned); redraw when it lands.
        private async UniTaskVoid RefreshAsync()
        {
            if (_wallet == null) return;
            _refresh?.Cancel();
            _refresh?.Dispose();
            _refresh = new CancellationTokenSource();
            CancellationToken ct = _refresh.Token;
            try
            {
                await _wallet.RefreshAsync(ct);
                if (!ct.IsCancellationRequested) Render();
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                Debug.LogException(new Exception("[WardrobeUIPanel] Wallet refresh on open failed; showing the local copy.", ex), this);
            }
        }

        /// <summary>The main sheet drops away, the right cards slide out; reversed on close. Pieces drop onto the lines.</summary>
        private void AnimateScene(bool open)
        {
            _scene?.Kill(true);
            _scene = DOTween.Sequence().SetUpdate(true);
            foreach (RectTransform rt in _takeDown) Move(rt, new Vector2(0f, -1200f), open ? -7f : 0f, open);
            foreach (RectTransform rt in _slideAway) Slide(rt, new Vector2(700f, 0f), open);
            if (!_homes.ContainsKey(_receiptHolder)) _homes[_receiptHolder] = _receiptHolder.anchoredPosition;
            Vector2 receiptHome = _homes[_receiptHolder];
            if (!open)
            {
                // Exit mirrors the entrance (user 2026-12-08): the receipt slides out right (back the way it came), the lines, boots first, fly up off the
                // top edge with a swing, while the main sheet rises back.
                _scene.Insert(0f, _receiptHolder.DOAnchorPos(receiptHome + new Vector2(500f, 0f), 0.32f)
                    .SetEase(Ease.InCubic));
                for (int r = _rows.Length - 1, k = 0; r >= 0; r--)
                {
                    RectTransform line = _rows[r].container;
                    if (line == null) continue;
                    if (!_homes.ContainsKey(line)) _homes[line] = line.anchoredPosition;
                    Row row = _rows[r];
                    float start = 0.05f + k++ * 0.08f;
                    _scene.InsertCallback(start, () => KickRow(row));
                    _scene.Insert(start, line.DOAnchorPos(_homes[line] + new Vector2(0f, RowDropHeight), RowLiftSeconds)
                        .SetEase(Ease.InBack, 1.1f));
                }
                // Done or cut short (reopened at once): everything lands home, never stranded off screen; a finished
                // exit deactivates the sheet (Deactivate kept it alive for this).
                _scene.OnKill(() =>
                {
                    foreach (KeyValuePair<RectTransform, Vector2> home in _homes)
                    {
                        if (home.Key == null) continue;
                        home.Key.anchoredPosition = home.Value;
                        home.Key.localRotation = Quaternion.identity;
                    }
                    foreach (RectTransform rt in _slideAway)
                        if (rt != null && rt.TryGetComponent(out PaperCornerFit fit)) fit.Shift = Vector2.zero;
                    if (_leaving && !_open && !_destroying)
                    {
                        _leaving = false;
                        gameObject.SetActive(false);
                    }
                });
                return;
            }
            // Each clothesline is lowered whole from above the top edge (user 2026-12-08: never pop out of a point
            // on screen), coats first; the pieces swing when it lands.
            for (int r = 0; r < _rows.Length; r++)
            {
                RectTransform line = _rows[r].container;
                if (line == null) continue;
                if (!_homes.ContainsKey(line)) _homes[line] = line.anchoredPosition;
                Vector2 home = _homes[line];
                line.anchoredPosition = home + new Vector2(0f, RowDropHeight);
                float start = 0.1f + r * 0.18f, land = start + RowDropSeconds * 0.8f;
                _scene.Insert(start, line.DOAnchorPos(home, RowDropSeconds).SetEase(Ease.OutBack, 0.9f));
                Row row = _rows[r];
                _scene.InsertCallback(land, () => KickRow(row));
            }
            _receiptHolder.anchoredPosition = receiptHome + new Vector2(500f, 0f);
            _scene.Insert(0.2f, _receiptHolder.DOAnchorPos(receiptHome, 0.35f).SetEase(Ease.OutCubic));
        }

        private const float RowDropHeight = 1150f; // the boot line's lowest tag clears the top edge
        private const float RowDropSeconds = 0.75f;
        private const float RowLiftSeconds = 0.45f;

        private void KickRow(Row row)
        {
            foreach (WardrobeItemView view in _views)
                if (view != null && view.transform.parent == row.container) view.Kick(1.6f);
            foreach (PaperPendulum spare in _spares)
                if (spare != null && spare.transform.parent == row.container) spare.Kick(UnityEngine.Random.Range(-120f, 120f));
        }

        /// <summary>
        /// Right-column pieces (wardrobe sign, language card) are placed by their PaperCornerFit, which re-places them
        /// on enable and on every screen-size change: slide its Shift, never anchoredPosition, or a fullscreen toggle or
        /// a slip opened over the shop snaps them back on screen under the receipt (bug 2026-12-08).
        /// </summary>
        private void Slide(RectTransform rt, Vector2 offset, bool away)
        {
            if (rt == null) return;
            if (!rt.TryGetComponent(out PaperCornerFit fit))
            {
                Move(rt, offset, 0f, away);
                return;
            }
            Vector2 target = away ? offset : Vector2.zero;
            _scene.Join(DOTween.To(() => fit.Shift, v => fit.Shift = v, target, away ? 0.32f : 0.38f)
                .SetEase(away ? Ease.InBack : Ease.OutBack, away ? 1.2f : 1.05f).SetTarget(rt));
        }

        private void Move(RectTransform rt, Vector2 offset, float angle, bool away)
        {
            if (rt == null) return;
            if (!_homes.ContainsKey(rt)) _homes[rt] = rt.anchoredPosition;
            Vector2 home = _homes[rt];
            if (away)
            {
                _scene.Join(rt.DOAnchorPos(home + offset, 0.32f).SetEase(Ease.InBack, 1.2f));
                _scene.Join(rt.DOLocalRotate(new Vector3(0f, 0f, angle), 0.32f));
            }
            else
            {
                _scene.Join(rt.DOAnchorPos(home, 0.38f).SetEase(Ease.OutBack, 1.05f));
                _scene.Join(rt.DOLocalRotate(Vector3.zero, 0.38f));
            }
        }

        private void OnDestroy()
        {
            _destroying = true;
            _scene?.Kill();
            _refresh?.Cancel();
            _refresh?.Dispose();
            if (_receipt != null)
            {
                _receipt.OnActionClicked -= HandleAction;
                _receipt.OnCloseClicked -= RequestClose;
            }
        }

        private void Update()
        {
            if (!_open || !IsShown) return;
            Keyboard keyboard = Keyboard.current;
            if (keyboard != null && keyboard.tabKey.wasPressedThisFrame) RequestClose();
        }

        // ─── State ────────────────────────────────────────────────────────────

        private PlayerOutfit Saved => _profile != null ? _profile.Outfit : default;

        private bool IsWorn(OutfitPieceSO piece) =>
            _outfits.TryFind(piece.Id, out OutfitSlot slot, out byte index) && Saved[slot] == index;

        private WardrobeItemView WornView(OutfitSlot slot)
        {
            foreach (WardrobeItemView view in _views)
                if (view.Piece.Slot == slot && IsWorn(view.Piece)) return view;
            return null;
        }

        private (WardrobePieceState state, int price, bool affordable) StateOf(OutfitPieceSO piece)
        {
            if (IsWorn(piece)) return (WardrobePieceState.Worn, 0, true);
            if (_wallet == null) return (WardrobePieceState.ForSale, piece.Price, false);
            if (_wallet.Owns(piece.Id)) return (WardrobePieceState.Owned, 0, true);
            int price = _wallet.PriceOf(piece.Id);
            return (WardrobePieceState.ForSale, price, _wallet.IsInitialized && _wallet.Balance >= price);
        }

        private void Render()
        {
            if (!_open) return;
            foreach (WardrobeItemView view in _views)
            {
                var (state, price, affordable) = StateOf(view.Piece);
                view.Render(state, price, affordable);
            }
            if (_selected != null)
            {
                var (state, price, affordable) = StateOf(_selected.Piece);
                _receipt.Print(_selected.Piece, state, price, affordable, feed: false);
            }
        }

        private void HandleBalanceChanged(long _, long __) => Render();

        private void HandleOutfitChanged(PlayerOutfit _)
        {
            Render();
            PreviewSelected();
        }

        private void Select(WardrobeItemView view) => Select(view, quiet: false);

        private void Select(WardrobeItemView view, bool quiet)
        {
            if (view == null) return;
            if (view == _selected)
            {
                view.Kick(1f);
                return;
            }
            if (_selected != null) _selected.SetSelected(false);
            _selected = view;
            view.SetSelected(true);
            var (state, price, affordable) = StateOf(view.Piece);
            _receipt.Print(view.Piece, state, price, affordable, feed: true);
            PreviewSelected();
            if (quiet) return;
            WardrobeSounds.Play(WardrobeSound.Select);
            if (view.Piece.Premium) WardrobeSounds.Play(WardrobeSound.Sparkle); // once per selection change; re-clicking the same piece returns early
        }

        // Try-on: the saved outfit with the selected piece in its slot, on the ID photo only.
        private void PreviewSelected()
        {
            if (_selected == null || !_outfits.TryFind(_selected.Piece.Id, out OutfitSlot slot, out byte index)) return;
            _card.Preview(Saved.With(slot, index));
        }

        // ─── Cheats (meta.shop) ───────────────────────────────────────────────

        /// <summary>Selects a piece as a click would. False = not on the lines (or the wardrobe is closed).</summary>
        public bool Dev_Select(string id)
        {
            if (!_open) return false;
            WardrobeItemView view = _views.Find(v => v.Piece.Id == id);
            if (view == null) return false;
            Select(view);
            return true;
        }

        /// <summary>Presses the receipt's button (BUY / WEAR) for the selected piece; returns what the button was.</summary>
        public string Dev_PressAction()
        {
            if (!_open || _selected == null) return "closed or nothing selected";
            WardrobeReceipt.Action action = _receipt.CurrentAction;
            HandleAction();
            return $"{action} {_selected.Piece.Id} -> now {_receipt.CurrentAction}";
        }

        public string Dev_Describe() => !_open ? "closed" :
            $"selected={(_selected != null ? _selected.Piece.Id : "-")} button={_receipt.CurrentAction} " +
            string.Join(" ", _views.ConvertAll(v => $"{v.Piece.Id}:{v.State}"));

        // ─── Buy / wear ───────────────────────────────────────────────────────

        private void HandleAction()
        {
            if (_selected == null) return;
            OutfitPieceSO piece = _selected.Piece;
            switch (_receipt.CurrentAction)
            {
                case WardrobeReceipt.Action.Buy: Buy(piece); break;
                case WardrobeReceipt.Action.Wear: Wear(piece); break;
            }
        }

        private void Buy(OutfitPieceSO piece)
        {
            if (_wallet == null) return;
            SovereignBuyResult result = _wallet.TryBuy(piece.Id);
            switch (result)
            {
                case SovereignBuyResult.Bought:
                    WardrobeSounds.Play(WardrobeSound.Buy);
                    _receipt.ShowPaid();
                    _selected.Kick(2.6f);
                    Render(); // usually already redrawn by the wallet events; the button is WEAR now
                    break;
                case SovereignBuyResult.NotEnough:
                    WardrobeSounds.Play(WardrobeSound.Denied);
                    _receipt.ShowNotEnough();
                    break;
                case SovereignBuyResult.AlreadyOwned:
                    Render();
                    break;
                case SovereignBuyResult.NotReady:
                    // The wallet could not load or store: refuse visibly, never pretend.
                    Debug.LogWarning($"[WardrobeUIPanel] Buying '{piece.Id}' refused: the wallet is not ready (load or save failed).", this);
                    WardrobeSounds.Play(WardrobeSound.Denied);
                    _receipt.ShowNotEnough();
                    break;
                default:
                    Debug.LogError($"[WardrobeUIPanel] Buying '{piece.Id}' refused: {result}. Check the catalog / price.", this);
                    WardrobeSounds.Play(WardrobeSound.Denied);
                    break;
            }
        }

        private void Wear(OutfitPieceSO piece)
        {
            if (_writer == null || !_outfits.TryFind(piece.Id, out OutfitSlot slot, out byte index))
            {
                Debug.LogError($"[WardrobeUIPanel] Cannot wear '{piece.Id}': no IPlayerInfoWriteService or not in the catalog.", this);
                return;
            }
            _writer.SetOutfit(Saved.With(slot, index)); // refuses unowned pieces itself
            WardrobeSounds.Play(WardrobeSound.Wear);
            _selected.Kick(2.2f);
            Render();
        }
    }
}
