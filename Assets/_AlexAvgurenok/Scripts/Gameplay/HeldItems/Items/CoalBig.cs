namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Big coal chunk; fuels the furnace. ItemSize.Big on the prefab makes it hand-only:
    /// holding it locks out further pickup/switch input until it's dropped.
    /// </summary>
    public class CoalBig : HeldItemBase
    {
        /// <summary>
        /// Marked from afar: coal is the only fuel worth leaving the train for. Branches and trash
        /// stay unmarked on purpose so they don't drown the signal in noise.
        /// </summary>
        protected override bool IsWorldMarkable => true;

        // Not OnEnable/OnDisable: a dormant item disables its own component.
        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();
            CoalItemRegistry.Add(this);
        }

        public override void OnNetworkDespawn()
        {
            CoalItemRegistry.Remove(this);
            base.OnNetworkDespawn();
        }
    }
}
