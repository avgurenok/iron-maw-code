using Avgurenok.API;
using Avgurenok.Gameplay;
using System;
using UnityEngine;

namespace Avgurenok.GameFlow
{
    /// <summary>
    /// Dev-only start of the core gameplay engines (TrainAuthority + TrainPressureSystem) via
    /// DevLaunchSettings.AutoStartTrain, plus dev launch toggles. The real start is the lever hold
    /// STOP -> MEDIUM at the first station (StationDirector); unlocking a door no longer starts anything.
    /// Only the server's BeginGameplay() calls do anything (they early-return elsewhere).
    /// </summary>
    internal class CoreGameplayStartFlowCoordinator : IDisposable, IInitializable
    {
        private readonly ILobbyReadService _lobbyRead;
        private readonly IRuntimeRegistry _runtimeRegistry;

        private CompositeDisposable _disposables = new();

        private TrainAuthority _trainAuthority;
        private TrainPressureSystem _pressureSystem;
        private MoneyWallet _moneyWallet;

        private bool _hasStarted;

        // NetworkBehaviour spawn order isn't guaranteed, so an engine may register after the start;
        // Attach checks this flag and starts it as a catch-up.
        private bool _startWasRequested;

        public bool IsInitialized { get; private set; }

        private readonly DevLaunchSettingsSO _devLaunchSettings;

        public CoreGameplayStartFlowCoordinator(
            ILobbyReadService lobbyRead,
            IRuntimeRegistry runtimeRegistry,
            DevLaunchSettingsSO devLaunchSettings)
        {
            _devLaunchSettings = devLaunchSettings;
            Guard.SafeFieldAssigning(ref _lobbyRead, lobbyRead);
            Guard.SafeFieldAssigning(ref _runtimeRegistry, runtimeRegistry);
        }

        public void Initialize()
        {
            if (IsInitialized) return;
            IsInitialized = true;

            _disposables.Add(_runtimeRegistry.Subscribe<TrainAuthority>(Attach, Detach));
            _disposables.Add(_runtimeRegistry.Subscribe<TrainPressureSystem>(Attach, Detach));
            _disposables.Add(_runtimeRegistry.Subscribe<MoneyWallet>(Attach, Detach));

            // Dev auto-respawn. VoidExposureState registers only for its owner, i.e. the local player's every new body.
            if (_devLaunchSettings != null && _devLaunchSettings.AutoRespawn)
                _disposables.Add(_runtimeRegistry.Subscribe<VoidExposureState>(
                    voidExposure => voidExposure.Owner_SetAutoRespawn(true)));

            _disposables.AddSubscriptions(
                (() => _lobbyRead.OnResetForNewSessionWhenLeavingLobby += HandleResetForNewSession,
                () => _lobbyRead.OnResetForNewSessionWhenLeavingLobby -= HandleResetForNewSession));

            // In-place restart keeps the room open (no lobby reset signal), yet the new train must wait for its own "go".
            if (ServiceLocator.TryResolve(out IGameRestartService restart))
                _disposables.AddSubscriptions(
                    (() => restart.OnLocalRebuilding += HandleResetForNewSession,
                    () => restart.OnLocalRebuilding -= HandleResetForNewSession));
        }

        private void Attach(TrainAuthority trainAuthority)
        {
            _trainAuthority = trainAuthority;

            if (_startWasRequested)
                _trainAuthority.BeginGameplay();

            // Dev autostart: no lever hold needed; StationDirector sees HasBegunGameplay and departs.
            if (_devLaunchSettings != null && _devLaunchSettings.AutoStartTrain && trainAuthority.IsServer)
                HandleDevAutoStart();
        }

        private void Attach(TrainPressureSystem pressureSystem)
        {
            _pressureSystem = pressureSystem;

            if (_devLaunchSettings != null && _devLaunchSettings.InfiniteTrainFuel)
                _pressureSystem.Server_SetInfiniteFuel(true);

            if (_startWasRequested)
            {
                if (_hasStarted) FillBoilerForDevStart();
                _pressureSystem.BeginGameplay();
            }
        }

        private void Attach(MoneyWallet moneyWallet)
        {
            _moneyWallet = moneyWallet;

            if (_devLaunchSettings != null && _devLaunchSettings.InfiniteMoney && _moneyWallet.IsServer)
            {
                _moneyWallet.Server_Add(int.MaxValue, "DevLaunchSettings.InfiniteMoney. Please note: Make sure this setting does not make it into production.");
            }
        }

        /// <summary>The train starts cold (0) and the lever wants a stoked furnace; dev autostart skips the lever, so it stokes.</summary>
        private void FillBoilerForDevStart()
        {
            if (_pressureSystem.IsServer && !_pressureSystem.HasBegunGameplay && _pressureSystem.CurrentPressure < _pressureSystem.MaxPressure)
                _pressureSystem.Server_SetPressure(_pressureSystem.MaxPressure);
        }

        private void Detach(TrainAuthority _) => _trainAuthority = null;
        private void Detach(TrainPressureSystem _) => _pressureSystem = null;
        private void Detach(MoneyWallet _) => _moneyWallet = null;

        private void HandleDevAutoStart()
        {
            if (_hasStarted) return;
            _hasStarted = true;
            _startWasRequested = true;

            if (_trainAuthority != null)
                _trainAuthority.BeginGameplay();
            else
                Debug.LogWarning($"[{nameof(CoreGameplayStartFlowCoordinator)}] TrainAuthority not registered yet — will start it the moment it registers (see Attach catch-up).");

            if (_pressureSystem != null)
            {
                FillBoilerForDevStart();
                _pressureSystem.BeginGameplay();
            }
            else
                Debug.LogWarning($"[{nameof(CoreGameplayStartFlowCoordinator)}] TrainPressureSystem not registered yet — will start it the moment it registers (see Attach catch-up).");

            TriggerDepartureHorn();
        }

        /// <summary>
        /// Full-session teardown; otherwise the next session would inherit _hasStarted and skip its dev autostart.
        /// </summary>
        private void HandleResetForNewSession()
        {
            _hasStarted = false;
            _startWasRequested = false;
        }

        public void Dispose()
        {
            DisposableExtensions.SafeDispose(ref _disposables);
        }

        /// <summary>
        /// Departure horn. Server_TriggerHorn is server-gated (client call is a no-op) and broadcasts via RPC.
        /// A scripted horn must not charge steam the crew didn't spend.
        /// </summary>
        private void TriggerDepartureHorn()
        {
            if (_runtimeRegistry.TryGetFirst<TrainVoiceAudio>(out var voice))
                voice.Server_TriggerHorn();
        }
    }
}