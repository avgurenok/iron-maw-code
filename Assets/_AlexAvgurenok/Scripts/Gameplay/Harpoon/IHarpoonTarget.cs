using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// A body the harpoon can hook and reel in (player, carcass). A player is not hurt: the harpoon just rides the
    /// body (creatures that die from it implement IHarpoonLethal). On reel, the machine that moves the body
    /// (IsHarpoonDriver: the owner for players and items) hands it to the harpoon until it lands beside the launcher.
    /// Must sit on the root of the body's NetworkObject or be reachable through HarpoonTargets.Resolve.
    /// </summary>
    public interface IHarpoonTarget
    {
        /// <summary>The moving root the harpoon sticks to and drags.</summary>
        Transform HarpoonBody { get; }

        /// <summary>Alive and draggable right now. False: the harpoon tears out instead of pulling.</summary>
        bool CanBeDragged { get; }

        /// <summary>True on the machine that moves this body.</summary>
        bool IsHarpoonDriver { get; }

        /// <summary>
        /// Driver only, valid after BeginDrag. 0: lands standing (player, statue). Above 0: lands lying, needing free
        /// floor this far around the drop spot.
        /// </summary>
        float HarpoonLyingRadius { get; }

        /// <summary>Driver only: the harpoon takes over the body (own movement stops).</summary>
        void Harpoon_BeginDrag();

        /// <summary>Driver only: put the root here this frame.</summary>
        void Harpoon_DragTo(Vector3 rootPosition);

        /// <summary>Driver only: landed beside the launcher; root here, velocity zero, own control back.</summary>
        void Harpoon_EndDrag(Vector3 rootPosition);

        /// <summary>Driver only: the harpoon lost the body mid-drag; own control back where it is.</summary>
        void Harpoon_AbortDrag();
    }

    /// <summary>What a creature does with a harpoon hit: keep holding it, move it onto a carcass, or send it back.</summary>
    public readonly struct HarpoonHitResult
    {
        /// <summary>The spawned body the harpoon holds from now on; null keeps it in the creature.</summary>
        public Unity.Netcode.NetworkObject Body { get; }

        /// <summary>The creature survived (or refused the hit): the launcher reels the harpoon back at once.</summary>
        public bool ReelsBack { get; }

        private HarpoonHitResult(Unity.Netcode.NetworkObject body, bool reelsBack)
        {
            Body = body;
            ReelsBack = reelsBack;
        }

        public static HarpoonHitResult Hold => default;
        public static HarpoonHitResult Recall => new(null, true);
        public static HarpoonHitResult OnBody(Unity.Netcode.NetworkObject body) => new(body, false);
    }

    /// <summary>
    /// A creature a harpoon hit damages (meat dog dies outright, owl loses 1 HP). Must sit on the root of its
    /// NetworkObject. Server only.
    /// </summary>
    public interface IHarpoonLethal
    {
        /// <summary>
        /// Server: the harpoon went in at <paramref name="at"/>. The result says where the harpoon stays: on the
        /// carcass, in the creature, or reeled back at once.
        /// </summary>
        HarpoonHitResult Server_TakeHarpoonHit(Vector3 at);
    }

    public static class HarpoonTargets
    {
        /// <summary>The harpoon target a hit collider belongs to: a component up the hierarchy, or a player's tether.</summary>
        public static IHarpoonTarget Resolve(Component hit)
        {
            if (hit == null) return null;
            IHarpoonTarget target = hit.GetComponentInParent<IHarpoonTarget>();
            if (target != null) return target;
            PlayerComponentsContainer player = PlayerComponentsContainer.Of(hit);
            return player != null ? player.HarpoonTether : null;
        }
    }
}
