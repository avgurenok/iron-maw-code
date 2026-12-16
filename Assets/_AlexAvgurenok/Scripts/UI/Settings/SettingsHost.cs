using Avgurenok.API;
using System;
using UnityEngine;

namespace Avgurenok.UI
{
    public class SettingsHost : MonoBehaviour
    {
        [SerializeField, Range(3, 30)] private int _revertCountdownSeconds = 10;

        private ISettingsWriteService SettingsCommand => _lazySettingsCommand.Value;
        private readonly Lazy<ISettingsWriteService> _lazySettingsCommand = new(() =>
            ServiceLocator.Resolve<ISettingsWriteService>());
        private ISettingsReadService SettingsQuery => _lazySettingsQuery.Value;
        private readonly Lazy<ISettingsReadService> _lazySettingsQuery = new(() =>
            ServiceLocator.Resolve<ISettingsReadService>());
        private IInputWriteService InputCommand => _lazyInputCommand.Value;
        private readonly Lazy<IInputWriteService> _lazyInputCommand = new(() =>
            ServiceLocator.Resolve<IInputWriteService>());
        private IAudioWriteService AudioCommand => _lazyAudioCommand.Value;
        private readonly Lazy<IAudioWriteService> _lazyAudioCommand = new(() =>
            ServiceLocator.Resolve<IAudioWriteService>());

        private ISettingsUIElement[] _elements;
        private ISettingsUIDependent[] _dependents;
        private ISettingsUIInteractive[] _interactives;
        private ISettingsUICommittable[] _committables;

        private DisplaySettingsRevertGuard _revertGuard;

        public bool IsAwaitingDisplayConfirmation => _revertGuard is { IsAwaitingConfirmation: true };

        /// <summary>Open the confirmation panel; the new mode is already applied.</summary>
        public event Action OnDisplayConfirmationRequired;
        /// <summary>Seconds until the automatic revert.</summary>
        public event Action<int> OnDisplayCountdownTick;
        /// <summary>Confirmed, reverted, or no confirmation needed; the UI may close.</summary>
        public event Action OnDisplayConfirmationResolved;

        private void Awake()
        {
            _elements = GetComponentsInChildren<ISettingsUIElement>(true);
            _dependents = GetComponentsInChildren<ISettingsUIDependent>(true);
            _interactives = GetComponentsInChildren<ISettingsUIInteractive>(true);
            _committables = GetComponentsInChildren<ISettingsUICommittable>(true);

            if (_elements.Length == 0)
                Debug.LogWarning("No ISettingsUIElement found in children of SettingsHost", this);
        }

        private void OnEnable()
        {
            foreach (var element in _elements)
            {
                if (!element.IsInitialized) element.Initialize();
                element.SetValueFromSettings(SettingsQuery.CurrentSettings);
            }

            foreach (var interactive in _interactives)
                interactive.OnUserChanged += RefreshDependencies;

            RefreshDependencies();
        }

        private void OnDisable()
        {
            foreach (var interactive in _interactives)
                interactive.OnUserChanged -= RefreshDependencies;
        }

        private void OnDestroy() => _revertGuard?.Dispose();

        public void HandleApplyAndExit()
        {
            if (IsAwaitingDisplayConfirmation) return;

            foreach (var committable in _committables)
                committable.Commit();

            EnsureGuard();
            SettingsData draft = BuildDraft();
            _revertGuard.Apply(in draft);
        }

        public void KeepDisplaySettings() => _revertGuard?.Keep();

        public void RevertDisplaySettings() => _revertGuard?.Revert();

        private void EnsureGuard()
        {
            if (_revertGuard != null) return;

            _revertGuard = new DisplaySettingsRevertGuard(
                SettingsQuery, SettingsCommand, InputCommand, AudioCommand,
                destroyCancellationToken, _revertCountdownSeconds);

            _revertGuard.OnConfirmationRequired += () => OnDisplayConfirmationRequired?.Invoke();
            _revertGuard.OnCountdownTick += seconds => OnDisplayCountdownTick?.Invoke(seconds);
            _revertGuard.OnResolved += HandleGuardResolved;
        }

        // After a revert the UI no longer matches the actual values, so re-read them.
        private void HandleGuardResolved()
        {
            foreach (var element in _elements)
                element.SetValueFromSettings(SettingsQuery.CurrentSettings);

            RefreshDependencies();
            OnDisplayConfirmationResolved?.Invoke();
        }

        private void RefreshDependencies()
        {
            if (_dependents.Length == 0) return;

            SettingsData draft = BuildDraft();
            foreach (var dependent in _dependents)
                dependent.ApplyDependencies(in draft);
        }

        private SettingsData BuildDraft()
        {
            SettingsData draft = SettingsQuery.CurrentSettings;
            foreach (var element in _elements)
                element.WriteValueToSettings(ref draft);
            return draft;
        }
    }
}