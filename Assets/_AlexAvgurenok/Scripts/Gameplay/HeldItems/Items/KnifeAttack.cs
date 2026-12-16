namespace Avgurenok.Gameplay
{
    /// <summary>Knife attack kind. Sent over RPC as a number, so only append values.</summary>
    public enum KnifeAttack : byte
    {
        Stab,  // forward thrust
        Slash, // diagonal cut, upper right to lower left
    }
}
