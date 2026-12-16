using Avgurenok.API;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Food for the Persecutor's Void: meat pieces and whole bodies (player and dog corpses). Registered in IRuntimeRegistry
    /// while spawned so PersecutorFeeding finds them without physics queries (dormant items have no colliders far from players).
    /// The owl carcass is not food: it is not an item and lies where it fell; its butchered pieces are.
    /// </summary>
    public interface IPersecutorFood : IMeatSource, IRuntimable
    {
        /// <summary>The world item the Void pulls and swallows.</summary>
        HeldItemBase FoodItem { get; }

        /// <summary>A whole body: worth clearly more to the Persecutor than the pieces it would butcher into.</summary>
        bool IsWholeBody { get; }
    }
}
