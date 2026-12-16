using System;
using UnityEngine;

namespace Avgurenok.API
{
    /// <summary>
    /// One sheet of a menu, driven by a panel stack. Put setup in OnInitialize(), not Awake/Start:
    /// the stack initializes every panel once, even the ones that start inactive.
    /// </summary>
    [RequireComponent(typeof(CanvasGroup))]
    public abstract class UIPanel : MonoBehaviour, IInitializable
    {
        public event Action OnPanelOpened;
        public event Action OnPanelClosed;
        /// <summary>The sheet just became visible to the player (not merely active): the moment for its entrance.</summary>
        public event Action OnRevealed;
        /// <summary>The sheet's own BACK/CANCEL/OK line was used; the menu decides how to close it.</summary>
        public event Action OnCloseRequested;

        public bool IsInitialized { get; private set; }
        public bool IsShown { get; private set; }
        public bool IsRevealed => _revealed;

        private CanvasGroup _canvasGroupBacking;
        private CanvasGroup CanvasGroup => _canvasGroupBacking != null ? _canvasGroupBacking : _canvasGroupBacking = GetComponent<CanvasGroup>();
        private bool _isOpen;
        private bool _revealed;
        private readonly Lazy<IMenuSoundService> _sounds = new(() => ServiceLocator.Resolve<IMenuSoundService>());

        public void Initialize()
        {
            if (IsInitialized) return;
            IsInitialized = true;
            OnInitialize();
        }

        protected virtual void OnInitialize() { }

        protected void RequestClose() => OnCloseRequested?.Invoke();

        public virtual void HandleOpen()
        {
            gameObject.SetActive(true);
            if (_isOpen) return;
            _isOpen = true;
            IsShown = true;
            OnPanelOpened?.Invoke();
        }

        public virtual void HandleClose()
        {
            Deactivate();
            _revealed = false;
            if (!_isOpen) return;
            _isOpen = false;
            IsShown = false;
            OnPanelClosed?.Invoke();
        }

        /// <summary>Closing hides the sheet at once; override to keep it alive for an exit animation (deactivate after).</summary>
        protected virtual void Deactivate() => gameObject.SetActive(false);

        public void HandleShow()
        {
            if (!HasLiveCanvasGroup()) return;
            CanvasGroup.alpha = 1f;
            SetInput(true);
            IsShown = true;

            // The one place the sheet-appears sound plays: when the player actually gets to see the sheet,
            // not when it is merely activated (a sheet opened invisibly under a wait slip stays silent).
            if (_revealed) return;
            _revealed = true;
            OnRevealed?.Invoke();
            _sounds.Value.Play(MenuSoundEvent.SheetShown);
        }

        public void HandleHide()
        {
            if (!HasLiveCanvasGroup()) return;
            CanvasGroup.alpha = 0f;
            SetInput(false);
            IsShown = false;
            _revealed = false;
        }

        public void HandleEnableInput() { if (HasLiveCanvasGroup()) SetInput(true); }
        public void HandleDisableInput() { if (HasLiveCanvasGroup()) SetInput(false); }

        private void SetInput(bool on)
        {
            CanvasGroup.interactable = on;
            CanvasGroup.blocksRaycasts = on;
        }

        private bool HasLiveCanvasGroup() => CanvasGroup != null && CanvasGroup.gameObject.activeInHierarchy;
    }
}
