namespace Avgurenok.Gameplay
{
    /// <summary>
    /// What a character stands on; drives footstep, jump and landing sounds. One enum for the world and the train.
    /// Values are serialized (GroundSurfaceTag, TrainSurfaceZone): never renumber, only append.
    /// </summary>
    public enum GroundSurface
    {
        Snow = 0,
        Ice = 1,
        Wood = 2,
        Metal = 3,
        Concrete = 4,
    }
}
