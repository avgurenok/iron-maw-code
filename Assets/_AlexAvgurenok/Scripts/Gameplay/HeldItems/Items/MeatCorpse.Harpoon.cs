namespace Avgurenok.Gameplay
{
    /// <summary>Harpoon catch of a body: drag/landing lives in HeldItemBase.Harpoon.</summary>
    public abstract partial class MeatCorpse
    {
        // A frozen statue stands in a mid-stride pose it can't balance in: pinned, as it was where it froze.
        protected override bool HarpoonLandsPinned => IsFrozenSolid;
    }
}
