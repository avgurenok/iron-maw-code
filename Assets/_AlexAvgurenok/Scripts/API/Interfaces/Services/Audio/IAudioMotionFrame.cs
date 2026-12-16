using UnityEngine;

namespace Avgurenok.API
{
    /// <summary>
    /// A moving volume inside which 3D sounds travel with the object instead of staying at their spawn point.
    /// Implemented by train cars.
    /// </summary>
    public interface IAudioMotionFrame
    {
        Transform Root { get; }

        /// <summary>
        /// false = point is outside. Otherwise score: 0 = volume center, 1 = outer padding edge; lower wins.
        /// So "deep inside a car" beats "grazing the edge", and in a coupling gap the closer car wins.
        /// </summary>
        bool TryGetContainmentScore(Vector3 worldPosition, out float score);
    }

    /// <summary>Registry of moving reference frames. Implemented by AudioManager.</summary>
    public interface IAudioMotionFrameService : IService
    {
        void RegisterMotionFrame(IAudioMotionFrame frame);
        void UnregisterMotionFrame(IAudioMotionFrame frame);
    }
}