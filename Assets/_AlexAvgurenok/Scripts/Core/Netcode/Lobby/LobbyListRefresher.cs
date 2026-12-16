using Avgurenok.API;
using Cysharp.Threading.Tasks;
using System;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace Avgurenok.Core
{
    internal class LobbyListRefresher : ILobbyListRefresher, IInitializable, IDisposable
    {
        private ILobbyWriteService _lobbyWriteService;
        private ILobbyReadService _lobbyReadService;
        private CancellationTokenSource _refreshingCts;
        private readonly float _refreshingIntervalSeconds = 6f; // Balances responsiveness against request spam.
        private readonly LobbySystemGlobalSettingsSO _globalSettings;

        public LobbyListRefresher(LobbySystemGlobalSettingsSO globalSettings)
        {
            _globalSettings = globalSettings;
        }

        public bool IsInitialized { get; private set; } = false;

        public void Initialize()
        {
            if (IsInitialized) return;
            IsInitialized = true;
            _lobbyWriteService = ServiceLocator.Resolve<ILobbyWriteService>();
            _lobbyReadService = ServiceLocator.Resolve<ILobbyReadService>();
        }

        public void RefreshOnceSafe() => TryRefreshLobbyList();
        public async UniTask<bool> TryRefreshOnceSafeAsync()
        {
            try
            {
                await _lobbyWriteService.RefreshLobbyListAsync(); 
                return true;
            }
            catch (Exception e)
            {
                Debug.LogWarning($"List refresh error: {e.Message}");
                return false;
            }
        }

        public void StartSafeRefreshing()
        {
            StopRefreshing();
            _refreshingCts = new CancellationTokenSource();
            RefreshLoopAsync(_refreshingIntervalSeconds, _refreshingCts.Token).Forget();
        }

        public void StopRefreshing() => CTSExtensions.SafeCancelAndDispose(ref _refreshingCts);

        private async UniTaskVoid RefreshLoopAsync(float interval, CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                if (_lobbyReadService.LastTimeLobbyListRefreshedSeconds > (_globalSettings.MinimumLobbyListRefreshCooldownSeconds * 1.5f))
                    TryRefreshLobbyList();
                else if (_lobbyReadService.TimerFromLastLobbyListRefreshing.Elapsed.TotalSeconds > (_globalSettings.MinimumLobbyListRefreshCooldownSeconds * 1.5f))
                    TryRefreshLobbyList();

                if (await UniTask.Delay(TimeSpan.FromSeconds(interval), DelayType.Realtime, PlayerLoopTiming.Update, token)
                        .SuppressCancellationThrow())
                    break;
            }
        }

        public void Dispose()
        {
            StopRefreshing();
        }

        private void TryRefreshLobbyList()
        {
            // Not awaited to keep the loop going; LobbyManager already raised the error via OnException.
            // The warning below is the only console line for a timeout.
            _lobbyWriteService.RefreshLobbyListAsync()
                .Forget(e => Debug.LogWarning($"List refresh error: {e.Message}"));
        }
    }
}