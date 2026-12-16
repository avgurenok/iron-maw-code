using Unity.Scripting.LifecycleManagement;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Gameplay entry point for camera shake. All shakes are impulses on the local player's
    /// <see cref="PlayerStunFeedback"/> stack and ADD together (capped there).
    ///
    /// <see cref="Local"/>: this machine only. <see cref="Emit"/>: shakes everyone within a radius, from any peer:
    /// applies here at once, a client sends to the server, the server relays to every other client (named message,
    /// no NetworkObject needed). Call Emit on ONE peer per event, never from code that already runs on every peer.
    /// </summary>
    public static partial class CameraShake
    {
        public static class Strength
        {
            public const float Tiny = 0.012f;
            public const float Light = 0.025f;
            public const float Medium = 0.045f;
            public const float Heavy = 0.08f;
        }

        private const string MessageName = "IronMaw.CameraShake";

        [AutoStaticsCleanup] internal static PlayerStunFeedback LocalReceiver;
        [AutoStaticsCleanup] private static CustomMessagingManager _registeredOn;

        /// <summary>This machine only.</summary>
        public static void Local(float amplitude, float seconds, float frequency = 0f)
        {
            EnsureHandler();
            if (LocalReceiver != null) LocalReceiver.Shake(amplitude, seconds, frequency);
        }

        /// <summary>This machine only, faded by the local player's distance. For events that already run on every peer.</summary>
        public static void LocalAt(Vector3 position, float radius, float amplitude, float seconds, bool smooth = false)
        {
            EnsureHandler();
            ApplyAtPoint(position, radius, amplitude, seconds, smooth);
        }

        /// <summary>
        /// Shakes every player within <paramref name="radius"/> of <paramref name="position"/>, fading with distance.
        /// <paramref name="localMultiplier"/> scales it on THIS machine only (e.g. the harpoon operator feels it harder).
        /// </summary>
        public static void Emit(Vector3 position, float radius, float amplitude, float seconds, float localMultiplier = 1f)
        {
            EnsureHandler();
            ApplyAtPoint(position, radius, amplitude * localMultiplier, seconds);

            NetworkManager net = NetworkManager.Singleton;
            if (net == null || !net.IsListening || net.CustomMessagingManager == null) return;

            if (net.IsServer) Relay(net, position, radius, amplitude, seconds, net.LocalClientId);
            else Send(net, NetworkManager.ServerClientId, position, radius, amplitude, seconds);
        }

        private static void ApplyAtPoint(Vector3 position, float radius, float amplitude, float seconds, bool smooth = false)
        {
            if (LocalReceiver == null || radius <= 0f) return;
            float distance = Vector3.Distance(LocalReceiver.transform.position, position);
            if (distance >= radius) return;
            // Full strength in the inner quarter, then a smooth fade to zero at the edge.
            float falloff = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(radius * 0.25f, radius, distance));
            LocalReceiver.Shake(amplitude * falloff, seconds, 0f, smooth);
        }

        private static void Relay(NetworkManager net, Vector3 position, float radius, float amplitude, float seconds, ulong except)
        {
            foreach (ulong clientId in net.ConnectedClientsIds)
                if (clientId != except && clientId != NetworkManager.ServerClientId)
                    Send(net, clientId, position, radius, amplitude, seconds);
        }

        private static void Send(NetworkManager net, ulong target, Vector3 position, float radius, float amplitude, float seconds)
        {
            using var writer = new FastBufferWriter(sizeof(float) * 6, Allocator.Temp);
            writer.WriteValueSafe(position);
            writer.WriteValueSafe(radius);
            writer.WriteValueSafe(amplitude);
            writer.WriteValueSafe(seconds);
            net.CustomMessagingManager.SendNamedMessage(MessageName, target, writer, NetworkDelivery.Unreliable);
        }

        /// <summary>Registers the receive handler on the current session's messaging manager (re-registers after a restart).</summary>
        internal static void EnsureHandler()
        {
            NetworkManager net = NetworkManager.Singleton;
            CustomMessagingManager messaging = net != null && net.IsListening ? net.CustomMessagingManager : null;
            if (messaging == null || ReferenceEquals(messaging, _registeredOn)) return;
            messaging.RegisterNamedMessageHandler(MessageName, OnMessage);
            _registeredOn = messaging;
        }

        private static void OnMessage(ulong senderId, FastBufferReader reader)
        {
            reader.ReadValueSafe(out Vector3 position);
            reader.ReadValueSafe(out float radius);
            reader.ReadValueSafe(out float amplitude);
            reader.ReadValueSafe(out float seconds);

            ApplyAtPoint(position, radius, amplitude, seconds);

            NetworkManager net = NetworkManager.Singleton;
            if (net != null && net.IsServer) Relay(net, position, radius, amplitude, seconds, senderId);
        }
    }
}
