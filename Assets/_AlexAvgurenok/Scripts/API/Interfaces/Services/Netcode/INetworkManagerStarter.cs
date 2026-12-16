using Cysharp.Threading.Tasks;
using System.Threading;
using Unity.Services.Relay.Models;

namespace Avgurenok.API
{
    internal interface INetworkManagerStarter : IService
    {
        /// <summary>On error or cancellation the NetworkManager is guaranteed to be shut down.</summary>
        UniTask<ulong> StartHostWithAllocationAsync(Allocation allocation, CancellationToken ct = default);
        /// <summary>On error or cancellation the NetworkManager is guaranteed to be shut down.</summary>
        UniTask<ulong> StartClientWithAllocationAsync(JoinAllocation allocation, CancellationToken ct = default);
        /// <summary>Dev only: host on a local UnityTransport without Relay (see DevLaunchSettingsSO.OfflineNetcode).</summary>
        UniTask<ulong> StartOfflineHostAsync(ushort port, CancellationToken ct = default);
        /// <summary>Dev only: client of an offline host on 127.0.0.1 (MPPM loopback crew).</summary>
        UniTask<ulong> StartLoopbackClientAsync(ushort port, CancellationToken ct = default);
    }
}
