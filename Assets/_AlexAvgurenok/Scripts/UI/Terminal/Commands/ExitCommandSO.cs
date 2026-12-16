using Avgurenok.API;
using System;
using System.Collections;
using UnityEngine;

namespace Avgurenok.UI
{
    [CreateAssetMenu(fileName = "ExitCommandSO", menuName = "Scriptable Objects/ExitCommandSO")]
    public class ExitCommandSO : CommandSO
    {
        public override IEnumerator Execute(CommandContext ctx, Action<CommandResult> onComplete)
        {
            try
            {
                ctx.GameStateCommand.QuitGame();
            }
            catch
            {
                onComplete.Invoke(CommandResult.Fail(TextDictionary.Get(Text.UnexpectedError, true)));
                yield break;
            }
            yield return null;
            onComplete.Invoke(CommandResult.Fail(TextDictionary.Get(Text.UnexpectedError, true)));
        }
    }
}