namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Small coal chunk; fuels the furnace. ItemSize.Small makes it pocketable: picking up a
    /// second item slides it into the belt pocket instead of dropping it.
    /// </summary>
    public class CoalSmall : HeldItemBase
    {
        /// <summary>Marked from afar, same reason as CoalBig.</summary>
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
