using Avgurenok.API;
using System;
using System.Collections;
using UnityEngine;

namespace Avgurenok.UI
{
    /// <summary>
    /// RELIEVE — the operator stands down and clears their own record from PlayerPrefs, so a
    /// different person can sign the same terminal next. Not a deletion in the fictional
    /// sense: the register entry stays exactly where it was, "ENTRIES RETAINED INDEFINITELY"
    /// per the boot header — only the hand on it is cleared. In practice this hands the
    /// terminal straight to SIGN, the same way an unsigned HELLO does. ✍️
    ///
    /// Deliberately narrow: touches Nickname + the signed flag through
    /// IPlayerInfoWriteService.RelieveOperator, nothing else — every settings key
    /// is out of scope by construction.
    ///
    /// Authored blocks support the shared tokens: {BUILD}, {OPERATOR}, {MIN}, {MAX}.
    /// </summary>
    [CreateAssetMenu(fileName = "RelieveCommand", menuName = "Scriptable Objects/RelieveCommand")]
    public class RelieveCommandSO : CommandSO
    {
        [Header("Text — supports {BUILD}, {OPERATOR}, {MIN}, {MAX}")]
        [Tooltip("Printed if the terminal is not currently signed to anyone.")]
        [TextArea(2, 6)]
        [SerializeField, RequiredValue] private string _noOperatorText;

        [Tooltip("Confirmation prompt. {OPERATOR} is the operator about to be relieved.")]
        [TextArea(4, 12)]
        [SerializeField, RequiredValue] private string _confirmPrompt;
        [Tooltip("Word the operator must type back to confirm. Case-insensitive.")]
        [SerializeField, RequiredValue] private string _confirmWord = "CONFIRM";
        [Tooltip("Printed on anything other than the confirm word — the command simply stops here.")]
        [TextArea(2, 6)]
        [SerializeField, RequiredValue] private string _declinedText;

        [Tooltip("Printed once the record is actually cleared, before SIGN takes over.")]
        [TextArea(3, 10)]
        [SerializeField, RequiredValue] private string _relievedText;

        [Header("Register Write")]
        [Tooltip("Optional bar shown while the record is cleared. Leave empty to skip it.")]
        [SerializeField] private ProgressBarConfigSO _clearingBarConfig;

        [Header("Handoff")]
        [Tooltip("Run immediately after the record is cleared so the next operator can sign right here, same as an unsigned HELLO.")]
        [SerializeField, RequiredValue] private SignCommandSO _signCommand;

        // ─── Execution ────────────────────────────────────────────────────────────

        public override IEnumerator Execute(CommandContext ctx, Action<CommandResult> onComplete)
        {
            var profile = ServiceLocator.Resolve<IPlayerLocalProfile>();

            if (!profile.HasSignature)
            {
                onComplete(CommandResult.Fail(TerminalTokens.Substitute(_noOperatorText, TerminalTokens.Build())));
                yield break;
            }

            // Captured before the write so {OPERATOR} in every block below still names the
            // person being relieved, not the placeholder that replaces them.
            var tokens = TerminalTokens.Build();

            yield return UI_Utils.Printing(TerminalTokens.Substitute(_confirmPrompt, tokens), ctx, null);
            if (Cancelled(ctx, onComplete)) yield break;

            string line = null;
            bool received = false;

            ctx.Terminal.BeginLineCapture(text =>
            {
                line = text;
                received = true;
                ctx.Terminal.EndLineCapture();
            });

            while (!received)
            {
                if (ctx.CancellationToken.IsCancellationRequested)
                {
                    ctx.Terminal.EndLineCapture();
                    ctx.Terminal.StopTyping();
                    onComplete(CommandResult.Cancelled(""));
                    yield break;
                }
                yield return null;
            }

            bool confirmed = string.Equals(line?.Trim(), _confirmWord, StringComparison.OrdinalIgnoreCase);
            if (!confirmed)
            {
                yield return UI_Utils.Printing(TerminalTokens.Substitute(_declinedText, tokens), ctx, null);
                if (Cancelled(ctx, onComplete)) yield break;

                onComplete(CommandResult.Ok(""));
                yield break;
            }

            // 🖋️ The erasure itself. Settings are untouched by construction —
            // RelieveOperator only ever writes Nickname and the signed flag.
            ServiceLocator.Resolve<IPlayerInfoWriteService>().RelieveOperator();

            yield return PrintClearingBar(ctx);
            if (Cancelled(ctx, onComplete)) yield break;

            yield return UI_Utils.Printing(TerminalTokens.Substitute(_relievedText, tokens), ctx, null);
            if (Cancelled(ctx, onComplete)) yield break;

            // Hand off right here, same mechanism HELLO uses on an unsigned boot — the
            // terminal is never left mid-session with a placeholder name loose in the game.
            yield return _signCommand.Execute(ctx, _ => { });
            if (Cancelled(ctx, onComplete)) yield break;

            onComplete(CommandResult.Ok(""));
        }

        private IEnumerator PrintClearingBar(CommandContext ctx)
        {
            if (_clearingBarConfig == null) yield break;

            bool isCompleted = false;
            ctx.Terminal.PrintProgressBar(null, _clearingBarConfig, 1, false, null, () => isCompleted = true);

            while (!isCompleted)
            {
                if (ctx.CancellationToken.IsCancellationRequested)
                {
                    ctx.Terminal.StopTyping();
                    yield break;
                }
                yield return null;
            }
        }

        private bool Cancelled(CommandContext ctx, Action<CommandResult> onComplete)
        {
            if (!ctx.CancellationToken.IsCancellationRequested) return false;

            ctx.Terminal.EndLineCapture();
            ctx.Terminal.StopTyping();
            onComplete(CommandResult.Cancelled(""));
            return true;
        }
    }
}
