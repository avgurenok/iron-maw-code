namespace Avgurenok.Gameplay
{
    /// <summary>Ghost abilities with their own cooldown. Sent as a byte: append only.</summary>
    public enum GhostAction : byte
    {
        None,
        Horn,
        Printer,
        Note,
        Teleport,
    }

    /// <summary>
    /// An interactable a ghost may use (InteractionPredictor ignores every other one while the local player is a ghost).
    /// <see cref="GhostAction"/> names the cooldown the use spends; None = free (picking an item up).
    /// </summary>
    public interface IGhostInteractable
    {
        GhostAction GhostAction { get; }
    }

    /// <summary>A held item whose LMB/RMB stay available to a ghost (reading and sticking a paper sheet).</summary>
    public interface IGhostUsableItem
    {
    }

    /// <summary>A post-processing source that keeps applying while the local player is a ghost; all others go silent.</summary>
    public interface IGhostVolumeEffectSource : IGlobalVolumeEffectSource
    {
    }
}
