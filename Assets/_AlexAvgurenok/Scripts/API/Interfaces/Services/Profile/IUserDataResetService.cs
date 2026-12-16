using Cysharp.Threading.Tasks;
using System;
using System.Collections.Generic;
using System.Threading;

namespace Avgurenok.API
{
    /// <summary>
    /// Wipes what the game knows about its user, as if the game was installed fresh. Two halves:
    /// local (this device: PlayerPrefs, which holds the name, ids, settings and the cached sign-in token)
    /// and remote (anything kept for the user on a server). The remote half is an open contract: each
    /// online system that stores user data registers an IRemoteUserDataEraser; none exist yet.
    /// Call only from the main menu with no lobby session: the running session still holds the old identity.
    /// </summary>
    public interface IUserDataResetService : IService
    {
        /// <summary>Raised after the local wipe, once every in-memory profile/setting is back to first-launch state.</summary>
        event Action OnLocalUserDataReset;

        /// <summary>Deletes every local key and reloads profile and settings as for a first launch. Synchronous.</summary>
        void ResetLocalData();

        /// <summary>Runs every registered remote eraser. Never throws (except on cancel); returns one line per eraser.</summary>
        UniTask<IReadOnlyList<string>> ResetRemoteDataAsync(CancellationToken ct = default);

        /// <summary>Adds a remote eraser; dispose the result to remove it.</summary>
        IDisposable RegisterRemoteEraser(IRemoteUserDataEraser eraser);
    }

    /// <summary>One online store of user data (cloud save, account, leaderboards...) that can forget its user.</summary>
    public interface IRemoteUserDataEraser
    {
        string Name { get; }
        UniTask EraseAsync(CancellationToken ct);
    }
}
