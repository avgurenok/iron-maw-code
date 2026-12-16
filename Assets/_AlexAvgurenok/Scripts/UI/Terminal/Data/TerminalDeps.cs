using System;
using System.Collections.Generic;
using System.Text;

namespace Avgurenok.API
{
    public record TerminalDeps
    (
        ICoroutinePerformer Performer,
        IPlayerLocalProfile PlayerInfoQuery,
        IGameStateWriteService GameStateCommand,
        IInputReadService InputQuery
    );
}
