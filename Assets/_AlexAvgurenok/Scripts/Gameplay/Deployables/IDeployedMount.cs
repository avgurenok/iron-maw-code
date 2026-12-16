namespace Avgurenok.Gameplay
{
    /// <summary>The installed half of a DeployableItem (harpoon launcher, coffin): told where it stands before Spawn.</summary>
    public interface IDeployedMount
    {
        /// <summary>Server, before Spawn.</summary>
        void Server_SetPlacement(MountPlacement placement);
    }
}
