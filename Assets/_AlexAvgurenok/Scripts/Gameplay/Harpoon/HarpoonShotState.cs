using System;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    public enum HarpoonPhase : byte
    {
        Loaded,
        Flying,
        Stuck,
        Reeling,
    }

    /// <summary>What a stuck harpoon is held by, which decides the frame of StuckPosition/StuckRotation.</summary>
    public enum HarpoonHold : byte
    {
        None,
        /// <summary>Static world geometry: shared (unshifted) world space, <see cref="WorldOrigin.ToShared"/>.</summary>
        World,
        /// <summary>The train: TrainCarAnchor space.</summary>
        Car,
        /// <summary>A spawned object (body, item): its root's space. Dragged on reel if it is an IHarpoonTarget.</summary>
        Object,
    }

    /// <summary>
    /// Everything every machine needs to draw the harpoon at any moment, as a few deterministic "events":
    /// a flight is (fire time, origin, velocity) and gravity, a reel is (reel time, start in launcher space) and a
    /// fixed speed, so positions are computed from the synced server clock instead of being streamed.
    /// Server-written; the shooter predicts its own changes with the same Seq the server will assign.
    /// </summary>
    public struct HarpoonShotState : INetworkSerializable, IEquatable<HarpoonShotState>
    {
        /// <summary>Bumped by every accepted change. Prediction and staleness are decided by it.</summary>
        public ushort Seq;
        public HarpoonPhase Phase;

        /// <summary>Client that simulates the flight and reports the hit (the shooter; the server once it leaves).</summary>
        public ulong Shooter;

        public double FireTime;
        /// <summary>Shared (unshifted) world space: read with <see cref="WorldOrigin.FromShared"/>.</summary>
        public Vector3 FireOrigin;
        public Vector3 FireVelocity;

        public HarpoonHold Hold;
        public byte AnchorId;
        public ulong TargetId;
        public Vector3 StuckPosition;
        public Quaternion StuckRotation;

        public double ReelTime;
        /// <summary>Harpoon position at reel start, launcher root space.</summary>
        public Vector3 ReelFrom;
        /// <summary>The held body comes along (IHarpoonTarget that could be dragged when the reel started).</summary>
        public bool Drags;

        public static HarpoonShotState Loaded(ushort seq, ulong shooter) => new()
        {
            Seq = seq,
            Phase = HarpoonPhase.Loaded,
            Shooter = shooter,
            StuckRotation = Quaternion.identity,
        };

        public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
        {
            serializer.SerializeValue(ref Seq);
            serializer.SerializeValue(ref Phase);
            serializer.SerializeValue(ref Shooter);
            if (Phase == HarpoonPhase.Loaded) return;

            serializer.SerializeValue(ref FireTime);
            serializer.SerializeValue(ref FireOrigin);
            serializer.SerializeValue(ref FireVelocity);
            serializer.SerializeValue(ref Hold);
            serializer.SerializeValue(ref AnchorId);
            serializer.SerializeValue(ref TargetId);
            serializer.SerializeValue(ref StuckPosition);
            serializer.SerializeValue(ref StuckRotation);
            serializer.SerializeValue(ref ReelTime);
            serializer.SerializeValue(ref ReelFrom);
            serializer.SerializeValue(ref Drags);
        }

        public bool Equals(HarpoonShotState o) =>
            Seq == o.Seq && Phase == o.Phase && Shooter == o.Shooter && FireTime == o.FireTime && FireOrigin == o.FireOrigin
            && FireVelocity == o.FireVelocity && Hold == o.Hold && AnchorId == o.AnchorId && TargetId == o.TargetId
            && StuckPosition == o.StuckPosition && StuckRotation == o.StuckRotation && ReelTime == o.ReelTime
            && ReelFrom == o.ReelFrom && Drags == o.Drags;

        public override bool Equals(object obj) => obj is HarpoonShotState o && Equals(o);
        public override int GetHashCode() => HashCode.Combine(Seq, Phase, Shooter, FireTime, TargetId);

        /// <summary>Seq comparison that survives the ushort wrap.</summary>
        public static bool IsNewer(ushort a, ushort b) => (short)(a - b) > 0;
    }
}
