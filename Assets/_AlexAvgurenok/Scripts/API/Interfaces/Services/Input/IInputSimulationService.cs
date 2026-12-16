using UnityEngine;

namespace Avgurenok.API
{
    public enum SimulatedButton
    {
        Jump, Crouch, Interact, UseItem, AltUseItem, DropItem, SwitchItemForward, SwitchItemBack, ToggleWearHat, Cancel, GhostTeleport, GhostNote, GhostSpectate,
    }

    /// <summary>
    /// Dev/cheat input mirror: overrides Player map values and raises the same events a real device would, so
    /// gameplay reads simulated input through IInputReadService unchanged. Overrides win over the device while set.
    /// Buttons fire only while the Player map is enabled, like real input.
    /// </summary>
    public interface IInputSimulationService : IService
    {
        bool IsSimulating { get; }

        /// <summary>WASD vector (x = strafe, y = forward), null returns control to the device.</summary>
        void SetMove(Vector2? move);

        /// <summary>Run button override, null returns control to the device.</summary>
        void SetRunning(bool? running);

        /// <summary>
        /// Look delta for the current frame in degrees (x = yaw, y = pitch up), not scaled by mouse sensitivity.
        /// Must be set every frame; cleared automatically at the end of the frame.
        /// </summary>
        void SetFrameLook(Vector2 degrees);

        void Press(SimulatedButton button);

        /// <summary>Only Interact has a release event (hold interactions).</summary>
        void Release(SimulatedButton button);

        void ResetSimulation();
    }
}
