namespace Avgurenok.API
{
    public interface IGameStateWriteService : IService
    {
        void ManuallySetState(GameState newState);
        bool EnterPauseMenu();
        bool EnterGame();
        void QuitGame();
    }
}