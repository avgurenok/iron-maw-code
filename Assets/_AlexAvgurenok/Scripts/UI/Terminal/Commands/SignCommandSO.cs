using Avgurenok.API;
using System;
using System.Collections;
using UnityEngine;

namespace Avgurenok.UI
{
    /// <summary>
    /// SIGN — the operator writes their own name into the register. This is the ONLY way a
    /// nickname enters the game now: nothing is inherited from Windows any more, so the name
    /// on the card is a thing the player did in-fiction, not a thing the OS leaked. ✍️
    ///
    /// Runs in two situations:
    ///   • Automatically, from HelloCommandSO, when the register entry is still unsigned.
    ///     HELLO withholds the OPERATOR RECORD until this returns — there is no record of an
    ///     operator who has not signed — and prints the card right after the feedback line.
    ///   • Typed by the player later (listed in HELP). Then only the feedback line prints;
    ///     the card stays where the player left it.
    ///
    /// The name is committed through IPlayerInfoWriteService.SetNickname, which is the same
    /// value the lobby, the crew manifest and the voice roster read — signing here really
    /// does rename the operator everywhere.
    ///
    /// Authored blocks support the shared tokens: {BUILD}, {OPERATOR}, {MIN}, {MAX}.
    /// </summary>
    [CreateAssetMenu(fileName = "SignCommand", menuName = "Scriptable Objects/SignCommand")]
    public class SignCommandSO : CommandSO
    {
        [Header("Prompt — printed before the line is read")]
        [TextArea(4, 12)]
        [SerializeField, RequiredValue] private string _promptFirstTime;
        [TextArea(4, 12)]
        [SerializeField, RequiredValue] private string _promptResign;

        [Header("Feedback — printed after the register accepts the hand")]
        [Tooltip("First signature. HELLO prints the OPERATOR RECORD immediately after this block.")]
        [TextArea(3, 10)]
        [SerializeField, RequiredValue] private string _acceptedFirstTime;
        [Tooltip("Every later signature. Nothing else is printed after it.")]
        [TextArea(3, 10)]
        [SerializeField, RequiredValue] private string _acceptedResign;

        [Header("Refusals — the line is read again after each one")]
        [TextArea(2, 6)]
        [SerializeField, RequiredValue] private string _refusedTooShort;
        [TextArea(2, 6)]
        [SerializeField, RequiredValue] private string _refusedTooLong;
        [TextArea(2, 6)]
        [SerializeField, RequiredValue] private string _refusedUnreadable;

        [Header("Register Write")]
        [Tooltip("Optional bar shown while the entry is written back. Leave empty to skip it.")]
        [SerializeField] private ProgressBarConfigSO _registerWriteBarConfig;

        // ─── Execution ────────────────────────────────────────────────────────────

        public override IEnumerator Execute(CommandContext ctx, Action<CommandResult> onComplete)
        {
            var profile = ServiceLocator.Resolve<IPlayerLocalProfile>();
            var writer = ServiceLocator.Resolve<IPlayerInfoWriteService>();
            bool firstSignature = !profile.HasSignature;

            // HELLO hides the input line and parks the input on the Player map for its boot
            // sequence — a modal read has to undo both, whoever started us. 🖊️
            ServiceLocator.Resolve<IInputWriteService>().SetActionMapToUI();
            ctx.Terminal.ShowInput();
            ctx.Terminal.EnableInput();

            yield return UI_Utils.Printing(
                TerminalTokens.Substitute(firstSignature ? _promptFirstTime : _promptResign, TerminalTokens.Build()),
                ctx, null);
            if (Cancelled(ctx, onComplete)) yield break;

            string signature = null;
            while (signature == null)
            {
                string line = null;
                bool received = false;

                // The callback ends the capture from inside, so a second Enter landing in the
                // same frame cannot overwrite the line we are about to validate.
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

                if (OperatorSignature.TryNormalize(line, out string normalized, out var rejection))
                {
                    signature = normalized;
                    break;
                }

                yield return UI_Utils.Printing(
                    TerminalTokens.Substitute(RefusalText(rejection), TerminalTokens.Build()), ctx, null, true);
                if (Cancelled(ctx, onComplete)) yield break;
            }

            // 🖋️ The write itself. Everything downstream (lobby player data, crew manifest,
            // voice roster, OPERATOR RECORD) reads this same value.
            writer.SetNickname(signature);

            yield return PrintRegisterWriteBar(ctx);
            if (Cancelled(ctx, onComplete)) yield break;

            // Tokens are rebuilt AFTER the write so {OPERATOR} carries the new hand.
            yield return UI_Utils.Printing(
                TerminalTokens.Substitute(firstSignature ? _acceptedFirstTime : _acceptedResign, TerminalTokens.Build()),
                ctx, null);
            if (Cancelled(ctx, onComplete)) yield break;

            onComplete(CommandResult.Ok(""));
        }

        private string RefusalText(SignatureRejection rejection) => rejection switch
        {
            SignatureRejection.TooShort => _refusedTooShort,
            SignatureRejection.TooLong => _refusedTooLong,
            _ => _refusedUnreadable,
        };

        private IEnumerator PrintRegisterWriteBar(CommandContext ctx)
        {
            if (_registerWriteBarConfig == null) yield break;

            bool isCompleted = false;
            ctx.Terminal.PrintProgressBar(null, _registerWriteBarConfig, 1, false, null, () => isCompleted = true);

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
