using System;
using Avgurenok.API;
using Unity.Netcode;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Network channel for the in-place game restart (GameRestartCoordinator). Lives in Persistent next to
    /// CheatManager as an in-scene NetworkObject, so it stays the same across runs.
    ///
    /// Protocol (host decides, everyone else executes and replies):
    ///   Begin(epoch)         -> all: fade out, block input
    ///   [host destroys train, players, items, monster; NGO sends despawns]
    ///   Rebuild(epoch, seed) -> all: rebuild world for the seed, reset scene singletons, Ack(epoch) to host
    ///   [host waits for all Acks, spawns train and players]
    ///   Play(epoch)          -> all: intro sequence, then GameState.Playing
    ///
    /// RPCs stay ordered after despawn messages (single NGO send stream), so by Rebuild a client has
    /// already received every despawn it needed.
    /// </summary>
    public class GameRestartRelay : NetworkBehaviour, IRuntimable
    {
        /// <summary>On every machine: the host announced a restart.</summary>
        public event Action<int> BeginRequested;

        /// <summary>On every machine: rebuild the world for the seed.</summary>
        public event Action<int, ulong> RebuildRequested;

        /// <summary>On every machine: the new game is ready, play the intro.</summary>
        public event Action<int> PlayRequested;

        /// <summary>Server only: client clientId finished Rebuild for the given epoch.</summary>
        public event Action<ulong, int> Acked;

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();
            ServiceLocator.Resolve<IRuntimeRegistry>().Register(this);
        }

        public override void OnNetworkDespawn()
        {
            base.OnNetworkDespawn();
            if (ServiceLocator.TryResolve(out IRuntimeRegistry registry))
                registry.Unregister(this);
        }

        // ─── Server → everyone ────────────────────────────────────────────────────

        public void Server_Begin(int epoch)
        {
            if (!IsServer) return;
            BeginRpc(epoch);
        }

        public void Server_Rebuild(int epoch, ulong seed)
        {
            if (!IsServer) return;
            RebuildRpc(epoch, seed);
        }

        public void Server_Play(int epoch)
        {
            if (!IsServer) return;
            PlayRpc(epoch);
        }

        [Rpc(SendTo.Everyone, InvokePermission = RpcInvokePermission.Server)]
        private void BeginRpc(int epoch) => BeginRequested?.Invoke(epoch);

        [Rpc(SendTo.Everyone, InvokePermission = RpcInvokePermission.Server)]
        private void RebuildRpc(int epoch, ulong seed) => RebuildRequested?.Invoke(epoch, seed);

        [Rpc(SendTo.Everyone, InvokePermission = RpcInvokePermission.Server)]
        private void PlayRpc(int epoch) => PlayRequested?.Invoke(epoch);

        // ─── Run end (the crew lost) ──────────────────────────────────────────────

        /// <summary>On every machine: the run is lost; build the shift report, cover the screen, wait for Game to unload.</summary>
        public event Action<CrewLossCause, int> RunEndRequested;

        public void Server_EndRun(CrewLossCause cause, int incidentNumber)
        {
            if (!IsServer) return;
            EndRunRpc(cause, incidentNumber);
        }

        [Rpc(SendTo.Everyone, InvokePermission = RpcInvokePermission.Server)]
        private void EndRunRpc(CrewLossCause cause, int incidentNumber) => RunEndRequested?.Invoke(cause, incidentNumber);

        // ─── Everyone → server ────────────────────────────────────────────────────

        public void SendAck(int epoch)
        {
            if (!IsSpawned) return;
            AckRpc(epoch);
        }

        // The relay is server-owned, so Owner permission would reject clients; everyone must be able to ack.
        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        private void AckRpc(int epoch, RpcParams rpcParams = default)
            => Acked?.Invoke(rpcParams.Receive.SenderClientId, epoch);
    }
}
