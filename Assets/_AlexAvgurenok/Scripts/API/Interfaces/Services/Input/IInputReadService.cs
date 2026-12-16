using System;
using UnityEngine;
using UnityEngine.EventSystems;

namespace Avgurenok.API
{
    public interface IInputReadService : IService
    {
        float MinMouseSensitivity { get; }
        float MaxMouseSensitivity { get; }
        float MouseSensitivity { get; }
        Vector2 PlayerMoveValue { get; }
        Vector2 PlayerLookValue { get; }
        bool IsPlayerRunning { get; }
        Vector2 UINavigateValue { get; }
        event Action OnPlayerJump;
        event Action OnPlayerCrouch;
        event Action OnPlayerInteract;
        event Action OnPlayerInteractReleased;
        event Action OnPlayerUseItem;
        event Action OnPlayerUseItemReleased;
        event Action OnPlayerAltUseItem;
        event Action OnPlayerAltUseItemReleased;
        event Action OnPlayerDropItem;
        event Action OnPlayerCancel;
        event Action OnPlayerToggleVoiceMute;
        event Action OnPlayerSwitchItemForward;
        event Action OnPlayerSwitchItemBack;
        event Action OnPlayerToggleWearHat;
        event Action OnPlayerGhostTeleport;
        event Action OnPlayerGhostNote;
        event Action OnPlayerGhostSpectate;

        event Action OnUIAnyKey;
        event Action OnUIToggleVoiceMute;

        PointerEventData PointerEventData { get; }
    }
}