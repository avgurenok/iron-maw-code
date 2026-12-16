using Avgurenok.API;
using System;
using System.Collections;
using System.Text;
using System.Threading;
using TMPro;
using UnityEngine;
using Random = UnityEngine.Random;

namespace Avgurenok.UI
{
    public class TerminalTextPrinter : ITerminalTextPrinter, IDisposable, IInitializableByObject<ITerminalManager>
    {
        private readonly Lazy<IAudioWriteService> _audioWriteService =
            new Lazy<IAudioWriteService>(() => ServiceLocator.Resolve<IAudioWriteService>());
        public TypingConfig TypingConfig
        {
            get => _typingConfig;
            set => Guard.SafeFieldAssigning(ref _typingConfig, value);
        }
        public TextConfig TextConfig
        {
            get => _textConfig;
            set => Guard.SafeFieldAssigning(ref _textConfig, value);
        }
        public CorruptionConfig CorruptionConfig
        {
            get => _corruptionConfig;
            set => Guard.SafeFieldAssigning(ref _corruptionConfig, value);
        }
        public ICoroutinePerformer CoroutinePerformer
        {
            get => _performer;
            set => Guard.SafeFieldAssigning(ref _performer, value);
        }
        public ITerminalManager Terminal
        {
            get => _terminal;
            set => Guard.SafeFieldAssigning(ref _terminal, value);
        }
        public ProgressBarConfigSO ProgressBarConfig
        {
            get => _barConfig;
            set => Guard.SafeFieldAssigning(ref _barConfig, value);
        }

        bool IInitializableByObject<ITerminalManager>.IsInitialized => _managerInitialized;

        public TypingConfig _typingConfig;
        public TextConfig _textConfig;
        public CorruptionConfig _corruptionConfig;

        private ICoroutinePerformer _performer;
        private ITerminalManager _terminal;

        private Coroutine _currentCoroutine;
        private CancellationTokenSource _typingCTS = new();

        private bool _managerInitialized = false;
        private ProgressBarConfigSO _barConfig;

        public TerminalTextPrinter(
            TextConfig textConfig,
            TypingConfig typingConfig,
            CorruptionConfig corruptionConfig,
            ICoroutinePerformer coroutinePerformer,
            ProgressBarConfigSO config)
        {
            CoroutinePerformer = coroutinePerformer;
            Guard.SafeFieldAssigning(ref _typingConfig, typingConfig);
            Guard.SafeFieldAssigning(ref _corruptionConfig, corruptionConfig);
            Guard.SafeFieldAssigning(ref _textConfig, textConfig);
            _barConfig = config;
        }

        void IInitializableByObject<ITerminalManager>.Initialize(ITerminalManager manager)
        {
            Guard.SafeFieldAssigning(ref _terminal, manager);
            _managerInitialized = true;
        }

        public void Print(TMP_Text target, string text, bool isError, bool corruptingEnabled = true)
        {
            target.color = isError ? _textConfig.ErrorColor : _textConfig.DefaultColor;
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < text.Length; i++)
                if (corruptingEnabled)
                    AddCharToTextWithGlitches(target, text, sb, i, _typingConfig.EndTypedSymbol);
                else 
                    AddCharToTextSimple(target, text, sb, i, _typingConfig.EndTypedSymbol);
        }

        public Coroutine PrintTyped(TMP_Text target, string text, bool isError, Action callback = null)
        {
            _currentCoroutine = _performer.Run(TypeRoutine(target, text, callback, _typingCTS.Token, isError));
            return _currentCoroutine;
        }
        public void Print(TMP_Text target, string text) => Print(target, text, false);

        public Coroutine PrintTyped(TMP_Text target, string text, Action callback = null) => PrintTyped(target, text, false, callback);

        public void PrintEcho(TMP_Text target, string text, bool isError)
        {
            target.color = isError ? _textConfig.ErrorColor : _textConfig.DefaultColor;
            string echoText = $"{_terminal.Prompt}{text}";
            target.text = text;
            Print(target, echoText, isError);
        }

        public void StopTyping()
        {
            if (_typingCTS != null)
            {
                try { _typingCTS.Cancel(); } catch { }
                _typingCTS.Dispose();
                _typingCTS = new();
            }
        }

        public void Dispose() { StopTyping(); _typingCTS = null; }

        /// <param name="targetProgress"> From zero to one! </param>
        /// <param name="duration"> null == default duration from configSO </param>
        /// <param name="config"> null == default configSO from this printer class </param>
        public IProgressBar PrintProgressBar(TMP_Text targetObject, float? duration = null, ProgressBarConfigSO config = null, float targetProgress = 1f, bool isError = false, Action callback = null)
        {
            ProgressBar bar = new(config ?? _barConfig);
            _performer.Run(bar.StartAnimation(_typingCTS.Token, targetProgress, duration));
            bar.OnTextUpdated += (str) => Print(targetObject, str, isError, false);
            bar.OnCompleted += (success) =>
            {
                if (!success)
                {
                    string text = ($"{targetObject.text} {TextDictionary.Get(Text.CancelError, true)}");
                    Print(targetObject, text, true, false);
                }
                _audioWriteService.Value.PlayUISound(UISoundType.Beep, 0.65f);
                callback?.Invoke();
            };
            return bar;
        }

        private IEnumerator TypeRoutine(TMP_Text target, string planned, Action callback, CancellationToken token, bool isError)
        {
            target.color = isError ? _textConfig.ErrorColor : _textConfig.DefaultColor;
            var sb = new StringBuilder();
            for (int i = 0; i < planned.Length; i++)
            {
                if (target.IsDestroyed() || target == null) yield break;
                _audioWriteService.Value.PlayUISound(UISoundType.TextTyping, 0.016f);
                if (token != null && token.IsCancellationRequested)
                {
                    string cancelError = TextDictionary.Get(Text.CancelError, true);
                    target.text = $"{sb.ToString()}... {cancelError}]";
                    yield break;
                }
                AddCharToTextWithGlitches(target, planned, sb, i, _typingConfig.EndTypedSymbol);
                float wait = Random.Range(_typingConfig.MinCharDelay, _typingConfig.MaxCharDelay);
                yield return new WaitForSeconds(wait);
            }
            callback?.Invoke();
        }

        private void AddCharToTextWithGlitches(TMP_Text newLine, string planned, StringBuilder offCycleSB, int index, char endSymbol)
        {
            if (index != 0 && offCycleSB.Length != 0)
                if (offCycleSB[index] == endSymbol)
                    offCycleSB.Remove(index, 1);
            if (_corruptionConfig.CorruptChance != 0f &&
                _corruptionConfig.CorruptedCharsWithoutSpaces.Length != 0 &&
                !char.IsWhiteSpace(planned[index]) &&
                TryGetRandomBrokenChar(out char corruptedChar))
            {
                offCycleSB.Append(corruptedChar);
                _performer.Run(ScheduleFix(newLine, offCycleSB, index, planned[index]));
            }
            else
                offCycleSB.Append(planned[index]);

            if (index != planned.Length - 1) offCycleSB.Append(endSymbol);
            newLine.text = offCycleSB.ToString();
        }

        private void AddCharToTextSimple(TMP_Text newLine, string planned, StringBuilder offCycleSB, int index, char endSymbol)
        {
            if (index != 0 && offCycleSB.Length != 0)
                if (offCycleSB[index] == endSymbol)
                    offCycleSB.Remove(index, 1);
            offCycleSB.Append(planned[index]);

            if (index != planned.Length - 1) offCycleSB.Append(endSymbol);
            newLine.text = offCycleSB.ToString();
        }

        private IEnumerator ScheduleFix(TMP_Text target, StringBuilder sb, int index, char original)
        {
            float wait = Random.Range(_corruptionConfig.MinFixDelay, _corruptionConfig.MaxFixDelay);
            yield return new WaitForSeconds(wait);
            if (sb.Length > index && target != null && target.text.Length > index)
            {
                sb[index] = original;
                target.text = sb.ToString();
            }
        }

        private bool TryGetRandomBrokenChar(out char corruptChar)
        {
            float random = Random.Range(0f, 1f);
            bool needCorrupted = random <= _corruptionConfig.CorruptChance;
            if (needCorrupted)
            {
                corruptChar = _corruptionConfig.CorruptedCharsWithoutSpaces[Random.Range(0, _corruptionConfig.CorruptedCharsWithoutSpaces.Length)];
                return true;
            }
            corruptChar = new();
            return false;
        }
    }
}