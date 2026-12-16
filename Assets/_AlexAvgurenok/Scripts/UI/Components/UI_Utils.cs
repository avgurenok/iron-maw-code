using Avgurenok.API;
using System;
using System.Collections;

namespace Avgurenok.UI
{
    public static class UI_Utils
    {
        public static IEnumerator Printing(string message, CommandContext ctx, Action callback, bool isError = false)
        {
            bool isCompleted = false;
            ctx.Terminal.TypingPrint(message, () => isCompleted = true, null, isError);
            while (!isCompleted)
            {
                if (ctx.CancellationToken.IsCancellationRequested)
                    yield break;
                yield return null;
            }

            callback?.Invoke();
        }
    }
}
