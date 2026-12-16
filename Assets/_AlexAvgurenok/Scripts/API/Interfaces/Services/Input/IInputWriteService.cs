namespace Avgurenok.API
{
    public interface IInputWriteService : IService
    {
        void SetActionMapToPlayer();
        void SetActionMapToUI();

        /// <summary>
        /// Disables BOTH Player and UI action maps and locks/hides the cursor —
        /// for windows where no input should reach anything (e.g. the Game-scene
        /// intro/loading sequence, before GameState even reaches a value where
        /// EnterPauseMenu()/EnterGame() would succeed). See InputManager for the
        /// full reasoning: this exists specifically to make it impossible for
        /// OnPlayerCancel (or anything else) to fire during that window at all,
        /// rather than relying on callers to individually guard against it.
        /// </summary>
        void SetActionMapToBlocked();

        void SetMouseSensitivity(float value);
        void PushUIHandler(IUIInputHandler handler);
        void PopUIHandler(IUIInputHandler handler);

    }
}