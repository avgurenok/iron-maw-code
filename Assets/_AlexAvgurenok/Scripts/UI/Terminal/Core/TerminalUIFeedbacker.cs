using Avgurenok.API;
using System.Collections;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Avgurenok.UI
{
    public class TerminalUIFeedbacker : ITerminalUIFeedbacker, ILifeCycler
    {
        public TextConfig TextConfig
        {
            get => _textConfig;
            set => Guard.SafeFieldAssigning(ref _textConfig, value);
        }
        public UIConfig UIConfig
        {
            get => _UIConfig;
            set => Guard.SafeFieldAssigning(ref _UIConfig, value);
        }
        public string PromptText
        {
            get => _UI.PromptLabel.text;
            set => _UI.PromptLabel.text = Guard.NotNullAssign(value);
        }

        public bool IsInitialized { get; private set; } = false;

        private TerminalUIStorage _UI;

        private ICoroutinePerformer _performer;

        private TextConfig _textConfig;
        private UIConfig _UIConfig;

        public TerminalUIFeedbacker(
            TerminalUIStorage UI,
            TextConfig text,
            UIConfig UIConfig,
            ICoroutinePerformer performer) =>
            (_UI, _textConfig, _UIConfig, _performer) =
            (UI, text, UIConfig, performer);

        public TMP_Text InstantiateBlankLine(string name = null)
        {
            var line = GameObject.Instantiate(_textConfig.LinePrefab, _UI.History);
            line.name = name == null ? API.Text.TextLine.ToString() : name;
            return line;
        }

        public TMP_Text InstantiateInvisible(string name = null)
        {
            var indent = GameObject.Instantiate(_textConfig.IndentPrefab, _UI.History);
            indent.name = name == null ? API.Text.InvisibleLine.ToString() : name;
            return indent;
        }

        public void EnableInput() => _performer.Run(EnablingInput());

        public void DisableInput() => _performer.Run(DisablingInput());

        public void SyncPrompt()
        {
            _performer.Run(OtherUtils.SynchronizingText(_UI.PromptLabel, _UI.InputField.textComponent));
        }

        // 🔄 Null-guarded like EnablingInput/DisablingInput below: with "Reload Scene only"
        // Enter Play Mode Settings (or any leftover cross-session UI teardown timing), _UI can
        // point at an already-destroyed RectTransform. An unguarded SetActive here throws
        // MissingReferenceException INSIDE a command coroutine (e.g. HelloCommandSO.RunSignature)
        // — Unity aborts that coroutine on the spot, so everything after the throw (including
        // re-enabling player input via SetActionMapToPlayer) never runs, leaving the player
        // stuck on the UI action map. A no-op on a destroyed reference is far cheaper than that.
        public void HideInput()
        {
            if (_UI != null && _UI.InputLine != null) _UI.InputLine.gameObject.SetActive(false);
        }

        public void ShowInput()
        {
            if (_UI != null && _UI.InputLine != null) _UI.InputLine.gameObject.SetActive(true);
        }

        private void HandleHistorySizeChanged(Vector2 oldSize, Vector2 newSize)
        {
            if (newSize.y != oldSize.y)
                ScrollToBottom();
        }

        private void ScrollToBottom()
        {
            Canvas.ForceUpdateCanvases();
            LayoutRebuilder.ForceRebuildLayoutImmediate(_UI.History);
            _UI.ScrollRect.velocity = Vector2.zero;
            _UI.ScrollRect.verticalNormalizedPosition = 0f;
        }

        private IEnumerator EnablingInput()
        {
            if (_UI != null && _UI.InputField != null)
            {
                _UI.InputField.ActivateInputField();
                _UI.InputField.Select();
                _UI.InputField.interactable = true;
            }
            yield return new WaitForEndOfFrame();
            if (_UI != null && _UI.InputField != null)
            {
                _UI.InputField.ActivateInputField();
                _UI.InputField.Select();
                _UI.InputField.interactable = true;
            }
        }

        private IEnumerator DisablingInput()
        {
            if (_UI != null && _UI.InputField != null)
            {
                _UI.InputField.DeactivateInputField();
                _UI.InputField.interactable = false;
            }
            yield return new WaitForEndOfFrame();
            if (_UI != null && _UI.InputField != null)
            {
                _UI.InputField.DeactivateInputField();
                _UI.InputField.interactable = false;
            }
        }

        public void Dispose()
        {
            _UI.HistoryWatcher.OnSizeChanged -= HandleHistorySizeChanged;
        }

        void IInitializable.Initialize()
        {
            PromptText = _UIConfig.Prompt;

            IsInitialized = true;
        }

        void ILifeCycler.OnEnable()
        {
            _UI.HistoryWatcher.OnSizeChanged += HandleHistorySizeChanged;
        }

        void ILifeCycler.Start() => SyncPrompt();

        void ILifeCycler.Update(float deltaTime) { }

        void ILifeCycler.OnDisable() => Dispose();
    }
}