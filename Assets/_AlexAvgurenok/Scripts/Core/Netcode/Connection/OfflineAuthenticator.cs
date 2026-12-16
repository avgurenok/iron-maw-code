using Avgurenok.API;
using Cysharp.Threading.Tasks;
using System;
using System.Threading;
using Unity.Services.Core;

namespace Avgurenok.Core
{
    /// <summary>
    /// IAuthenticator stub for DevLaunchSettingsSO.OfflineNetcode. UGS has no offline mode, so it is never
    /// touched; PlayerId is a local fake id that PlayerRegistry also uses as LobbyPlayerId.
    /// </summary>
    public class OfflineAuthenticator : IAuthenticator
    {
        public string PlayerId { get; } = "offline_" + Guid.NewGuid().ToString("N").Substring(0, 12);
        public bool IsSignedIn => true;
        public bool IsServicesInitialized => true;
        public ServicesInitializationState InitializationState => ServicesInitializationState.Initialized;

        public UniTask InitializeServicesAsync(CancellationToken ct = default) => UniTask.CompletedTask;
    }
}
