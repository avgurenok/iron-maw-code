using System;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Everything a remote client needs to animate a player's body, in one ~13-byte packet. The owner writes it only
    /// on retro ticks (see PlayerAnimationSync), so traffic is bounded by the animation rate, not the network tick rate.
    /// </summary>
    public struct PlayerAnimNetState : INetworkSerializable, IEquatable<PlayerAnimNetState>
    {
        public const float VelocityUnit = 0.1f; // m/s per sbyte unit → range ±12.7 m/s

        [Flags]
        public enum StateFlags : byte
        {
            None = 0,
            Grounded = 1 << 0,
            Climbing = 1 << 1,
            Carrying = 1 << 2, // holding a Big item → two-handed pose
            Digging = 1 << 3,  // clearing a track blockage by hand → procedural scoop pose
        }

        /// <summary>Body velocity in ITS local axes (x = right, y = up, z = forward), in VelocityUnit.</summary>
        public sbyte VelX, VelY, VelZ;

        /// <summary>Camera pitch in degrees, positive is down.</summary>
        public sbyte Pitch;

        public PlayerMoveState MoveState;
        public StateFlags Flags;

        /// <summary>Low 4 bits: jump counter, high 4 bits: throw counter. A change in value is an event.</summary>
        public byte EventCounters;

        /// <summary>NetworkObjectId of the item in hand, 0 means empty.</summary>
        public ulong HandItemId;

        public Vector3 LocalVelocity => new Vector3(VelX, VelY, VelZ) * VelocityUnit;
        public int JumpCounter => EventCounters & 0x0F;
        public int ThrowCounter => EventCounters >> 4;
        public bool Has(StateFlags flag) => (Flags & flag) != 0;

        public static sbyte PackVelocity(float metersPerSecond) =>
            (sbyte)Mathf.Clamp(Mathf.RoundToInt(metersPerSecond / VelocityUnit), sbyte.MinValue, sbyte.MaxValue);

        public static byte PackCounters(int jumps, int throws) => (byte)((jumps & 0x0F) | ((throws & 0x0F) << 4));

        public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
        {
            serializer.SerializeValue(ref VelX);
            serializer.SerializeValue(ref VelY);
            serializer.SerializeValue(ref VelZ);
            serializer.SerializeValue(ref Pitch);
            serializer.SerializeValue(ref MoveState);
            serializer.SerializeValue(ref Flags);
            serializer.SerializeValue(ref EventCounters);
            serializer.SerializeValue(ref HandItemId);
        }

        public bool Equals(PlayerAnimNetState other) =>
            VelX == other.VelX && VelY == other.VelY && VelZ == other.VelZ && Pitch == other.Pitch &&
            MoveState == other.MoveState && Flags == other.Flags &&
            EventCounters == other.EventCounters && HandItemId == other.HandItemId;

        public override bool Equals(object obj) => obj is PlayerAnimNetState other && Equals(other);

        public override int GetHashCode() =>
            HashCode.Combine(VelX, VelY, VelZ, Pitch, (byte)MoveState, (byte)Flags, EventCounters, HandItemId);
    }
}
