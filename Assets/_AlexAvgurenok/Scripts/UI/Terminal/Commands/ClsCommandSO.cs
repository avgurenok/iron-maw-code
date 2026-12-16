using Avgurenok.API;
using System;
using System.Collections;
using UnityEngine;

namespace Avgurenok.UI
{
    [CreateAssetMenu(fileName = "ClsCommandSO", menuName = "Scriptable Objects/ClsCommandSO")]
    public class ClsCommandSO : CommandSO
    {
        [SerializeField] private float _pauseBeforeCleaning = 0.21f;
        public override IEnumerator Execute(CommandContext ctx, Action<CommandResult> onComplete)
        {
            string text = TextDictionary.Get(Text.ClearingScreenText, false);
            ctx.Terminal.TypingPrint(text, null, text);
            yield return null;
            yield return new WaitForSeconds(_pauseBeforeCleaning);

            if (ctx.CancellationToken.IsCancellationRequested)
            {
                onComplete(CommandResult.Cancelled("Cancelled during clearing."));
                yield break;
            }

            ctx.Terminal.Clear();
            onComplete.Invoke(CommandResult.Ok(""));
        }
    }
}