namespace Avgurenok.Gameplay
{
    /// <summary>Where a world item was spawned from, for Institute requisitions. Server-side only, never sent.</summary>
    public enum ItemOrigin : byte
    {
        None,
        /// <summary>Center loot of a frost field (FrostFieldBuilder).</summary>
        FrostCenter,
        /// <summary>A note sheet on a landmark trash trail.</summary>
        TrailNote,
        /// <summary>Meat cut from a Contributor (living or dead); never valid for a requisition.</summary>
        CrewBody,
    }

    public abstract partial class HeldItemBase
    {
        /// <summary>Server: spawn source of this item; set by the leg loot spawner on every (re)spawn.</summary>
        public ItemOrigin Server_Origin { get; private set; }
        /// <summary>Server: leg the item was spawned on (-1 = not leg loot).</summary>
        public int Server_OriginLeg { get; private set; } = -1;

        public void Server_SetOrigin(ItemOrigin origin, int leg)
        {
            Server_Origin = origin;
            Server_OriginLeg = leg;
        }
    }
}
