using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    [RequireComponent(typeof(NetworkObject))]
    public class PlayerNetworkObject : NetworkBehaviour
    {
        [SerializeField] private Renderer playerRenderer;
        [SerializeField] private Color[] playerColors = { Color.red, Color.blue, Color.green, Color.yellow };

        private readonly NetworkVariable<int> _colorIndex = new(
            0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();
            gameObject.name = $"Player_{OwnerClientId}{(IsOwner ? "_LOCAL" : "")}";

            if (IsServer)
                _colorIndex.Value = (int)(OwnerClientId % (ulong)playerColors.Length);

            // Every instance colors itself on every peer, not just the owner's.
            _colorIndex.OnValueChanged += ApplyColor;
            ApplyColor(-1, _colorIndex.Value);

            if (IsOwner)
                PlayerSpawnManager.Instance.NotifyLocalPlayerReady(this.NetworkObject);
        }

        public override void OnNetworkDespawn()
        {
            base.OnNetworkDespawn();
            _colorIndex.OnValueChanged -= ApplyColor;
        }

        private void ApplyColor(int oldIndex, int index)
        {
            if (playerRenderer == null || index < 0 || index >= playerColors.Length) return;
            playerRenderer.material.color = playerColors[index];
        }
    }
}