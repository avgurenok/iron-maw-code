using Cysharp.Threading.Tasks;
using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using TMPro;
using UnityEngine;
using Random = UnityEngine.Random;

namespace Avgurenok.API
{
    /// <summary>
    /// Character-by-character printer for a SINGLE TMP_Text, with glitch/heal corruption,
    /// scrollback and an inline progress bar. Unlike TerminalTextPrinter it owns no
    /// ITerminalManager, spawns no line prefabs and runs on UniTask — so any scene can use
    /// it (loading screen, in-world monitors, cutscenes) without the main-menu terminal. ⌨️
    ///
    /// Timing is accumulator-based, not one Delay per character: a 8 ms rate would otherwise
    /// be clamped to the frame time. All timing is unscaled — this must survive timeScale 0.
    /// </summary>
    public sealed class TerminalTypewriter
    {
        private readonly struct PendingFix
        {
            public readonly int Index;
            public readonly char Original;
            public readonly float DueTime;

            public PendingFix(int index, char original, float dueTime)
            {
                Index = index;
                Original = original;
                DueTime = dueTime;
            }
        }

        private const int MaxCharsPerFrame = 24; // guards against a burst after a frame spike

        private readonly TMP_Text _target;
        private readonly StringBuilder _render = new(4096);
        private readonly StringBuilder _current = new(128);
        private readonly List<string> _committed = new(64);
        private readonly List<PendingFix> _fixes = new(32);
        private readonly Lazy<IAudioWriteService> _audio =
            new(() => ServiceLocator.Resolve<IAudioWriteService>());

        private CorruptionConfig _corruption;
        private char _cursor = '\u2588';
        private int _maxVisibleLines = 30;
        private int _committedLength;
        private float _lastSoundTime;

        public UISoundType TypingSound { get; set; } = UISoundType.TextTyping;
        public UISoundType CompletionSound { get; set; } = UISoundType.Beep;
        public float TypingSoundVolume { get; set; } = 0.016f;
        public float TypingSoundMinInterval { get; set; } = 0.035f;

        public TerminalTypewriter(TMP_Text target, CorruptionConfig corruption)
        {
            _target = target;
            _corruption = corruption;
        }

        public void Configure(CorruptionConfig corruption, char cursor, int maxVisibleLines)
        {
            _corruption = corruption;
            _cursor = cursor;
            _maxVisibleLines = Mathf.Max(1, maxVisibleLines);
        }

        public void Clear()
        {
            _committed.Clear();
            _current.Clear();
            _fixes.Clear();
            RebuildCommitted();
            Render(false);
        }

        /// <summary>Appends a finished line instantly, no typing — headers, separators, restored state.</summary>
        public void CommitInstantly(string line)
        {
            _current.Clear();
            _current.Append(line ?? string.Empty);
            CommitCurrentLine();
        }

        // 🐇 skipTyping bypasses the per-frame loop entirely rather than shrinking delays —
        // a huge multiplier still ticks once per frame on a long document; this commits
        // the finished (uncorrupted — ApplyAllFixes runs unconditionally) line in one call.
        public async UniTask TypeLineAsync(string text, TypingConfig rate, CancellationToken ct, bool skipTyping = false)
        {
            if (string.IsNullOrEmpty(text))
            {
                CommitInstantly(string.Empty);
                return;
            }

            if (skipTyping)
            {
                CommitInstantly(text);
                return;
            }

            _current.Clear();
            _fixes.Clear();

            float accumulated = 0f;
            float nextDelay = RandomDelay(rate);
            int index = 0;

            while (index < text.Length)
            {
                await UniTask.Yield(PlayerLoopTiming.Update, ct);
                if (_target == null || _target.IsDestroyed()) return;

                accumulated += Time.unscaledDeltaTime;
                index = EmitDueCharacters(text, index, rate, ref accumulated, ref nextDelay);

                SweepFixes();
                Render(true);
            }

            CommitCurrentLine();
        }

        private int EmitDueCharacters(string text, int index, TypingConfig rate, ref float accumulated, ref float nextDelay)
        {
            int emitted = 0;
            while (index < text.Length && accumulated >= nextDelay && emitted < MaxCharsPerFrame)
            {
                accumulated -= nextDelay;
                nextDelay = RandomDelay(rate);
                AppendChar(text[index]);
                index++;
                emitted++;
            }
            return index;
        }

        /// <summary>Animated bar drawn on one line, then committed. Config nulls fall back to a plain label.</summary>
        public async UniTask ProgressBarAsync(string label, float duration, ProgressBarConfigSO config, CancellationToken ct, bool skipTyping = false)
        {
            if (config == null || skipTyping)
            {
                if (config != null)
                {
                    _current.Clear();
                    DrawBar(label, 1f, config);
                    CommitCurrentLine();
                }
                else
                {
                    CommitInstantly(label);
                }
                return;
            }

            _current.Clear();
            _fixes.Clear();

            float elapsed = 0f;
            float total = Mathf.Max(0.01f, duration);

            while (elapsed < total)
            {
                await UniTask.Yield(PlayerLoopTiming.Update, ct);
                if (_target == null || _target.IsDestroyed()) return;

                elapsed += Time.unscaledDeltaTime;
                await ConsumeFakeStallAsync(config, ct); // burns wall time without advancing progress

                DrawBar(label, Mathf.Clamp01(elapsed / total), config);
                Render(false);
            }

            DrawBar(label, 1f, config);
            CommitCurrentLine();
            _audio.Value.PlayUISound(CompletionSound, 0.65f);
        }

        // 💤 The bar freezes but the clock does not — that mismatch is what sells a hang.
        private async UniTask ConsumeFakeStallAsync(ProgressBarConfigSO config, CancellationToken ct)
        {
            if (!config.AllowFakeStalls) return;
            if (Random.value > config.StallChancePerSecond * Time.unscaledDeltaTime) return;

            float stall = Random.Range(config.MinStallDuration, config.MaxStallDuration);
            await UniTask.Delay(TimeSpan.FromSeconds(stall), true, PlayerLoopTiming.Update, ct);
        }

        private void DrawBar(string label, float progress, ProgressBarConfigSO config)
        {
            int filled = Mathf.RoundToInt(progress * config.Width);
            _current.Clear();
            if (!string.IsNullOrEmpty(label)) _current.Append(label).Append(' ');
            _current.Append(config.LeftBracket);
            _current.Append(config.FilledChar, filled);
            _current.Append(config.EmptyChar, Mathf.Max(0, config.Width - filled));
            _current.Append(config.RightBracket);
            if (config.ShowPercent) _current.Append(' ').Append((progress * 100f).ToString(config.PercentFormat)).Append('%');
            if (!string.IsNullOrEmpty(config.ReportOnTheRight)) _current.Append(' ').Append(config.ReportOnTheRight);
        }

        // ── Buffer plumbing ───────────────────────────────────────────────────

        private void AppendChar(char character)
        {
            if (!char.IsWhiteSpace(character) && TryGetCorruptedChar(out char broken))
            {
                _fixes.Add(new PendingFix(_current.Length, character, Time.unscaledTime + RandomFixDelay()));
                _current.Append(broken);
            }
            else
            {
                _current.Append(character);
            }

            if (!char.IsWhiteSpace(character)) PlayTypingSound();
        }

        private void CommitCurrentLine()
        {
            ApplyAllFixes();
            _committed.Add(_current.ToString());
            _current.Clear();
            _fixes.Clear();

            while (_committed.Count > _maxVisibleLines) _committed.RemoveAt(0);

            RebuildCommitted();
            Render(false);
        }

        private void RebuildCommitted()
        {
            _render.Clear();
            for (int i = 0; i < _committed.Count; i++) _render.Append(_committed[i]).Append('\n');
            _committedLength = _render.Length;
        }

        private void Render(bool showCursor)
        {
            if (_target == null || _target.IsDestroyed()) return;
            _render.Length = _committedLength;
            _render.Append(_current);
            if (showCursor) _render.Append(_cursor);
            _target.SetText(_render);
        }

        // ── Corruption ────────────────────────────────────────────────────────

        private void SweepFixes()
        {
            if (!_corruption.CorruptionFixingEnabled) return;
            for (int i = _fixes.Count - 1; i >= 0; i--)
            {
                if (Time.unscaledTime < _fixes[i].DueTime) continue;
                _current[_fixes[i].Index] = _fixes[i].Original;
                _fixes.RemoveAt(i);
            }
        }

        // 🩹 Unconditional repair on commit — a finished line is ALWAYS legible, even with
        // mid-line healing switched off. Legibility of the document is not negotiable.
        private void ApplyAllFixes()
        {
            foreach (var fix in _fixes)
                if (fix.Index < _current.Length) _current[fix.Index] = fix.Original;
            _fixes.Clear();
        }

        private bool TryGetCorruptedChar(out char corrupted)
        {
            corrupted = default;
            string pool = _corruption.CorruptedCharsWithoutSpaces;
            if (_corruption.CorruptChance <= 0f || string.IsNullOrEmpty(pool)) return false;
            if (Random.value > _corruption.CorruptChance) return false;

            corrupted = pool[Random.Range(0, pool.Length)];
            return true;
        }

        private float RandomFixDelay() => Random.Range(_corruption.MinFixDelay, _corruption.MaxFixDelay);

        private static float RandomDelay(TypingConfig rate) => Random.Range(rate.MinCharDelay, rate.MaxCharDelay);

        private void PlayTypingSound()
        {
            if (Time.unscaledTime - _lastSoundTime < TypingSoundMinInterval) return;
            _lastSoundTime = Time.unscaledTime;
            _audio.Value.PlayUISound(TypingSound, TypingSoundVolume);
        }
    }
}