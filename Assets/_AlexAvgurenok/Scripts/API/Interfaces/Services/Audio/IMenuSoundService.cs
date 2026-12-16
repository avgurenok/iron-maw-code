namespace Avgurenok.API
{
    /// <summary>
    /// Single entry point for main/pause menu sounds. Callers say what happened; clips, variants and
    /// volumes live in MenuSoundsSO, so no button or panel picks a sound itself.
    /// </summary>
    public interface IMenuSoundService : IService
    {
        void Play(MenuSoundEvent sound);
    }
}
