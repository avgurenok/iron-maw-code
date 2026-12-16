using Avgurenok.API;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>Simulation frame for cosmetic particles thrown by a held item: the car its holder rides, else world.</summary>
    public static class HeldItemTrainSpace
    {
        /// <summary>Anchor transform the holder rides (synced id, so it works for observers too), or null off the train.</summary>
        public static Transform ResolveRiddenAnchor(PlayerComponentsContainer holder)
        {
            if (holder == null || holder.TrainPassenger == null || !holder.TrainPassenger.IsOnTrain.Value) return null;
            return ServiceLocator.TryResolve(out IRuntimeRegistry registry) && registry.TryGetFirst(out TrainAnchorRegistry anchors)
                   && anchors != null
                ? anchors.Resolve(holder.TrainPassenger.CurrentAnchorId.Value)
                : null;
        }

        /// <summary>Car the item's holder rides, on any machine (observers don't parent the hand item under the player).</summary>
        public static Transform ResolveRiddenAnchor(HeldItemBase item) => ResolveRiddenAnchor(ResolveHolder(item));

        /// <summary>
        /// Player holding the item: its parent chain on the owner, else the player with the item's owner id. Observers
        /// keep the hand item unparented (the body animator places it), so the parent chain alone misses them.
        /// </summary>
        public static PlayerComponentsContainer ResolveHolder(HeldItemBase item)
        {
            if (item == null) return null;
            PlayerComponentsContainer byParent = PlayerComponentsContainer.Of(item);
            if (byParent != null || !item.IsSpawned) return byParent;
            if (!ServiceLocator.TryResolve(out IRuntimeRegistry registry)) return null;
            foreach (PlayerComponentsContainer player in registry.GetAll<PlayerComponentsContainer>())
                if (player != null && player.IsSpawned && player.OwnerClientId == item.OwnerClientId) return player;
            return null;
        }

        /// <summary>
        /// Re-frames a freshly spawned one-shot effect: on the train every World-space system simulates in the car's
        /// frame, so a spray cast in a moving car rides with it instead of streaking backwards.
        /// </summary>
        public static void ApplySpace(ParticleSystem root, Transform trainSpace)
        {
            if (root == null || trainSpace == null) return;
            foreach (ParticleSystem system in root.GetComponentsInChildren<ParticleSystem>(includeInactive: true))
            {
                ParticleSystem.MainModule main = system.main;
                if (main.simulationSpace != ParticleSystemSimulationSpace.World) continue;
                main.simulationSpace = ParticleSystemSimulationSpace.Custom;
                main.customSimulationSpace = trainSpace;
            }
        }
    }
}
