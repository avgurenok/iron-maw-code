using Cysharp.Threading.Tasks;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Core
{
    /// <summary>
    /// Scene-objects placed in Persistent don't get NGO's automatic scene-load spawn
    /// (Persistent is loaded locally via SceneManager, not through NetworkSceneManager),
    /// so this forces Spawn() once a server/host session actually starts.
    /// </summary>
    [RequireComponent(typeof(NetworkObject))]
    public class ForceNetworkSpawnOnServerStart : MonoBehaviour
    {
        private NetworkObject _networkObject;
        private bool _subscribed;

        private void Awake() => _networkObject = GetComponent<NetworkObject>();

        private void OnEnable() => WaitForSingletonAndSubscribeAsync().Forget();

        private void OnDisable() => Unsubscribe();

        private async UniTaskVoid WaitForSingletonAndSubscribeAsync()
        {
            await UniTask.WaitUntil(
                () => NetworkManager.Singleton != null,
                cancellationToken: this.GetCancellationTokenOnDestroy());

            Subscribe();
        }

        private void Subscribe()
        {
            if (_subscribed) return;
            _subscribed = true;

            var nm = NetworkManager.Singleton;
            nm.OnServerStarted += TrySpawn;

            // Race guard: server might have already started while we were waiting.
            if (nm.IsListening && nm.IsServer)
                TrySpawn();
        }

        private void Unsubscribe()
        {
            if (!_subscribed) return;
            _subscribed = false;

            if (NetworkManager.Singleton != null)
                NetworkManager.Singleton.OnServerStarted -= TrySpawn;
        }

        private void TrySpawn()
        {
            if (_networkObject == null || _networkObject.IsSpawned) return;
            _networkObject.Spawn();
        }
    }
}