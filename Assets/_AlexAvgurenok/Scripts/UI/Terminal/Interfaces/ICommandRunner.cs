using System;
using UnityEngine;

namespace Avgurenok.API
{
    public interface ICommandRunner
    {
        Coroutine Run(CommandSO command, Action<CommandResult> callback = null);
        void StopCommands();
    }
}