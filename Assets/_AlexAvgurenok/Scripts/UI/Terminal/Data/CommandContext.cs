namespace Avgurenok.API
{
    public record CommandContext
    (
        ITerminalManager Terminal,
        ICommandLibrary CommandLibrary,
        IPlayerLocalProfile PlayerInfoQuery,
        IGameStateWriteService GameStateCommand,
        ICoroutinePerformer CoroutinePerformer,
        System.Threading.CancellationToken CancellationToken
    );
}