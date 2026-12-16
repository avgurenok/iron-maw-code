using Avgurenok.API;
using Cysharp.Threading.Tasks;
using System;
using System.Threading;

namespace Avgurenok.GameFlow
{
    /// <summary>
    /// Counts how long the local host has kept its crew form open without starting the run and calls
    /// onExpired once the limit is reached. The clock restarts with every new lobby and while a run is on.
    /// </summary>
    internal sealed class HostIdleWatch : IDisposable
    {
        private static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(10);

        private readonly ILobbyReadService _lobbyRead;
        private readonly IAuthenticator _authenticator;
        private readonly Func<bool> _isRunInPlay;
        private readonly TimeSpan _limit;
        private readonly Action _onExpired;
        private readonly CancellationTokenSource _cts = new();

        private string _lobbyId;
        private float _openedAt;

        public HostIdleWatch(ILobbyReadService lobbyRead, IAuthenticator authenticator, Func<bool> isRunInPlay,
            TimeSpan limit, Action onExpired)
        {
            _lobbyRead = lobbyRead;
            _authenticator = authenticator;
            _isRunInPlay = isRunInPlay;
            _limit = limit;
            _onExpired = onExpired;
            WatchAsync(_cts.Token).Forget();
        }

        public void Dispose() => CTSExtensions.SafeCancel(_cts);

        private async UniTaskVoid WatchAsync(CancellationToken ct)
        {
            while (!await UniTask.Delay(CheckInterval, DelayType.Realtime, PlayerLoopTiming.Update, ct).SuppressCancellationThrow())
            {
                var lobby = _lobbyRead.CurrentActualLobby;
                bool waitingAsHost = lobby != null
                                     && _lobbyRead.SessionState == LobbySessionState.InLobby
                                     && lobby.HostId == _authenticator.PlayerId
                                     && !_isRunInPlay();
                if (!waitingAsHost)
                {
                    _lobbyId = null;
                    continue;
                }

                float now = UnityEngine.Time.realtimeSinceStartup;
                if (_lobbyId != lobby.Id)
                {
                    _lobbyId = lobby.Id;
                    _openedAt = now;
                    continue;
                }

                if (now - _openedAt < _limit.TotalSeconds) continue;
                _lobbyId = null; // fire once per lobby
                _onExpired();
            }
        }
    }
}
