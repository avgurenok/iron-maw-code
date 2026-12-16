using Avgurenok.API;
using System;
using System.Collections;
using UnityEngine;

namespace Avgurenok.UI
{
    /// <summary>
    /// Should be used to simulate loading process with a progress bar. Hide this command from the user.
    /// </summary>
    [CreateAssetMenu(fileName = "LoadingCommand", menuName = "Scriptable Objects/LoadingCommand")]
    public class LoadingCommandSO : CommandSO
    {
        [SerializeField, RequiredValue] private ProgressBarConfigSO _barConfig;
        public override IEnumerator Execute(CommandContext ctx, Action<CommandResult> onComplete)
        {
            bool isCompleted = false;

            ctx.Terminal.PrintProgressBar(null, _barConfig, 1, false, null, () => isCompleted = true);

            while (!isCompleted)
            {
                if (ctx.CancellationToken.IsCancellationRequested)
                {
                    ctx.Terminal.StopTyping();
                    onComplete(CommandResult.Cancelled(""));
                    yield break;
                }
                yield return null;
            }
            onComplete(CommandResult.Ok(""));
        }
    }
}