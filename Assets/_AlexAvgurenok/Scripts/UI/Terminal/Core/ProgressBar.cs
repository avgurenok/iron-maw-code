using Avgurenok.API;
using System;
using System.Collections;
using System.Threading;
using UnityEngine;

namespace Avgurenok.UI
{
    public class ProgressBar : IProgressBar
    {
        public ProgressBarConfigSO Config { get; }

        public event Action<string> OnTextUpdated;
        /// <summary>
        /// True if completed successfully (reached 100%), false if stopped before completion
        /// </summary>
        public event Action<bool> OnCompleted;
        public float Progress => Mathf.Clamp01(_progress);
        public bool IsRunning => _running;

        private float _progress; // 0..1
        private bool _running;

        // timing for animation
        private float _elapsed;
        private float _duration;
        private float _start;
        private float _target;

        public ProgressBar(ProgressBarConfigSO config, Action<string> onTextUpdated = null)
        {
            Config = config != null ? config : ScriptableObject.CreateInstance<ProgressBarConfigSO>();
            OnTextUpdated = onTextUpdated;
        }

        public void SetProgressImmediate(float normalized)
        {
            if (!_running) return;
            _progress = Mathf.Clamp01(normalized);
            Send();
        }

        /// <param name="targetProgress">From zero to one</param>
        public IEnumerator StartAnimation(CancellationToken token, float targetProgress = 1f, float? duration = null)
        {
            if (_running) yield break;
            _running = true;

            _start = 0f;
            _elapsed = 0f;
            _progress = 0f;

            _target = Mathf.Clamp01(targetProgress);
            _duration = Mathf.Max(0.0001f, duration ?? Config.DefaultDuration);


            while (_running && (_elapsed < _duration || _progress < _target))
            {
                if (token.IsCancellationRequested)
                {
                    _running = false;
                    Send();
                    OnCompleted?.Invoke(false);
                    yield break;
                }
                _elapsed += Time.deltaTime;
                float t = Mathf.Clamp01(_elapsed / _duration);
                float eased = Mathf.Sin(t * Mathf.PI * 0.5f);
                _progress = Mathf.Lerp(_start, _target, eased);

                if (Config.AllowFakeStalls && _progress > 0.02f && _progress < 0.99f)
                {
                    // Frame-rate independent: per-frame chance = per-second chance * deltaTime.
                    float chance = Config.StallChancePerSecond * Time.deltaTime;
                    if (UnityEngine.Random.value < chance)
                    {
                        float stall = UnityEngine.Random.Range(Config.MinStallDuration, Config.MaxStallDuration);
                        Send();
                        yield return new WaitForSeconds(stall);
                        continue;
                    }
                }

                Send();
                yield return null;
            }

            if (!_running && (_progress < _target))
            {
                Send();
                Debug.Log("Progress bar animation cancelled.");
                OnCompleted?.Invoke(false);
                yield break;
            }

            _progress = _target;
            Send(true);
            if (_progress >= 1f) OnCompleted?.Invoke(true);
            else OnCompleted?.Invoke(false);
            _running = false;
        }

        /// <summary>Manual update path for callers that don't use the coroutine.</summary>
        public void Tick(float deltaTime)
        {
            if (!_running) return;
            _elapsed += deltaTime;
            float t = Mathf.Clamp01(_elapsed / _duration);
            float eased = Mathf.Sin(t * Mathf.PI * 0.5f);
            _progress = Mathf.Lerp(_start, _target, eased);
            Send();
            if (_elapsed >= _duration) { _running = false; if (_progress >= 1f) OnCompleted?.Invoke(true); }
        }

        public void StopAndCancel() => _running = false;
        public void Reset() { _progress = 0f; Send(); }

        private void Send(bool isLastSending = false)
        {
            if (!_running) return;
            string generatedTextBar = BuildString();
            if (isLastSending)
                generatedTextBar = $"{generatedTextBar} {Config.ReportOnTheRight}";
            OnTextUpdated?.Invoke(generatedTextBar);
        }

        private string BuildString()
        {
            int filled = Mathf.RoundToInt(Progress * Config.Width);
            filled = Mathf.Clamp(filled, 0, Config.Width);
            int empty = Config.Width - filled;

            var chars = new char[Config.Width];
            for (int i = 0; i < filled; i++) chars[i] = Config.FilledChar;
            for (int i = filled; i < Config.Width; i++) chars[i] = Config.EmptyChar;
            string bar = new string(chars);

            string percent = "";
            if (Config.ShowPercent)
            {
                percent = $" {(Progress * 100f).ToString(Config.PercentFormat)}%";
            }

            string eta = "";
            if (Config.ShowETA && _running && _progress > 0f)
            {
                float rate = _elapsed / Mathf.Max(0.0001f, _progress);
                float remaining = Mathf.Max(0f, (1f - _progress) * rate);
                TimeSpan ts = TimeSpan.FromSeconds(remaining);
                eta = $" ETA {ts:mm\\:ss}";
            }

            return $"{Config.LeftBracket}{bar}{Config.RightBracket}{percent}{eta}";
        }
    }
}