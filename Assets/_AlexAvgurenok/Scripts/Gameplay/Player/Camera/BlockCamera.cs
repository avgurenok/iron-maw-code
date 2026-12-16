using Unity.Netcode;
using UnityEngine;

public class BlockCamera : NetworkBehaviour
{
    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();
        if (IsOwner && IsLocalPlayer)
        {
            this.gameObject.layer = LayerMask.NameToLayer("BlockCamera");
        }
    }
}
