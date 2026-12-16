using Unity.Scripting.LifecycleManagement;
using System;
using System.Reflection;
using Unity.Netcode.Components;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// A NetworkTransform that can truly be removed from the NGO network tick, not just disabled.
    /// NT ticks from a static NetworkTransformTickRegistration set that checks only IsSpawned and activeInHierarchy,
    /// never enabled; with ~1900 world items that cost ~3.5 ms of NetworkPreUpdate per frame on the host.
    /// Setting CanCommitToTransform = false does not work: NT deregisters inside the foreach over that same HashSet
    /// ("Collection was modified", which skips all other NTs that frame), and NGO re-initializes non-authorities
    /// on session sync / post-spawn, re-registering the tick and un-kinematizing the NetworkRigidbody.
    /// Instead we call the private DeregisterForTickUpdate directly, outside that iteration, leaving
    /// CanCommitToTransform honest. The delegate is built once per domain; if the method is renamed, we log once and
    /// degrade to a plain disabled NT. Sleep is re-asserted after each NGO hook that could re-register us.
    /// Adds no serialized fields on purpose: prefab migration swaps m_Script in place (PerfMigrationTools).
    /// </summary>
    [DisallowMultipleComponent]
    [NoAutoStaticsCleanup]
    public class DormantNetworkTransform : NetworkTransform
    {
        // Open-instance delegate (first parameter is the instance), built once per domain.
        private static readonly Action<NetworkTransform> DeregisterFromTick = BuildDeregisterDelegate();
        private static bool s_ReflectionFailureLogged;

        private static Action<NetworkTransform> BuildDeregisterDelegate()
        {
            MethodInfo method = typeof(NetworkTransform).GetMethod(
                "DeregisterForTickUpdate", BindingFlags.Instance | BindingFlags.NonPublic);

            if (method == null) return null;

            try
            {
                return (Action<NetworkTransform>)Delegate.CreateDelegate(
                    typeof(Action<NetworkTransform>), null, method);
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>True while removed from the network tick. Read by HeldItemBase/FrozenItemState.</summary>
        public bool IsDormant { get; private set; }

        /// <summary>
        /// Removes the NT from the network tick and Unity updates. Idempotent.
        /// Freezes the current transform pose, so place the object in its final pose first.
        /// </summary>
        public void Sleep()
        {
            IsDormant = true;
            ApplySleep();
        }

        /// <summary>Returns the NT to service. Call before the object starts moving, or the first frame of motion is not networked.</summary>
        public void Wake()
        {
            if (!IsDormant) return;
            IsDormant = false;

            enabled = true;

            // Recomputes authority, re-registers the tick (or resets interpolators) and restores NetworkRigidbody's isKinematic control.
            Initialize();

            // Observers' interpolation base went stale while asleep; a reliable Teleport resets it at full precision.
            if (CanCommitToTransform && IsSpawned)
                Teleport(transform.position, transform.rotation, transform.localScale);
        }

        private void ApplySleep()
        {
            if (DeregisterFromTick != null)
            {
                DeregisterFromTick(this);
            }
            else if (!s_ReflectionFailureLogged)
            {
                s_ReflectionFailureLogged = true;
                Debug.LogError(
                    $"[{nameof(DormantNetworkTransform)}] NetworkTransform.DeregisterForTickUpdate not found; " +
                    "the NGO package was probably updated and the method renamed. Items will still sleep " +
                    "but will NOT leave the network tick (~3.5 ms per frame returns). Fix the reflection here.");
            }

            // Stops OnUpdate/OnFixedUpdate: NetworkManager checks enabled before calling them.
            enabled = false;
        }

        // NGO may re-initialize the NT after spawn and session sync, both re-registering the tick; stay asleep.

        /// <inheritdoc />
        protected override void InternalOnNetworkPostSpawn()
        {
            base.InternalOnNetworkPostSpawn();
            if (IsDormant) ApplySleep();
        }

        /// <inheritdoc />
        protected override void InternalOnNetworkSessionSynchronized()
        {
            base.InternalOnNetworkSessionSynchronized();
            if (IsDormant) ApplySleep();
        }

        /// <inheritdoc />
        protected override void OnOwnershipChanged(ulong previous, ulong current)
        {
            base.OnOwnershipChanged(previous, current);
            if (IsDormant) ApplySleep();
        }
    }
}
