namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Something worth N meat pieces as furnace fuel: a meat piece is 1, a corpse is whatever it still
    /// holds (see PlayerHealth.MeatPiecesFor). An unbutchered body is worth exactly its meat; butchering
    /// is a convenience, not a multiplier. Must match on server and owner, since the furnace recomputes it on the server.
    /// </summary>
    public interface IMeatSource
    {
        int MeatPieces { get; }
    }
}
