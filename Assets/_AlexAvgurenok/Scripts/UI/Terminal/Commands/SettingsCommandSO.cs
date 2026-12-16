using Avgurenok.API;
using System;
using System.Collections;
using UnityEngine;

namespace Avgurenok.UI
{
    [CreateAssetMenu(fileName = "SettingsCommandSO", menuName = "Scriptable Objects/SettingsCommandSO")]
    public class SettingsCommandSO : CommandSO
    {
        [SerializeField] private ProgressBarConfigSO _barConfig = null;
        public override IEnumerator Execute(CommandContext ctx, Action<CommandResult> onComplete)
        {
            bool loaded = false;
            IProgressBar bar = ctx.Terminal.PrintProgressBar(null, _barConfig, 1, false, null);
            bar.OnCompleted += (_) => loaded = true;
            while (!loaded)
                yield return null;
            ctx.Terminal.HandleOverlayInstruction(OverlayInstruction.ShowSettings);
            onComplete(CommandResult.Ok(""));
        }
    }
}