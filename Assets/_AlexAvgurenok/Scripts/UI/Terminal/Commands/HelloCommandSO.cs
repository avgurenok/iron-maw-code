using Avgurenok.API;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
using UnityEngine.Serialization;

namespace Avgurenok.UI
{
    /// <summary>
    /// Terminal boot sequence for the main menu. Prints on every return to the menu, so it
    /// stays short. Structure follows a POST screen: vendor, firmware, register, then the
    /// operator's own record. 🖥️
    ///
    /// ✍️ An unsigned terminal gets a different opening: the register is mounted, the card is
    /// NOT printed, and SIGN runs first — there is no record of an operator who has not
    /// signed. The moment the signature lands, the boot continues exactly as it always did:
    /// lookup bar, OPERATOR RECORD, TERMINAL READY.
    ///
    /// The card itself belongs to OperatorRecordCommandSO (the RECORD command) — HELLO only
    /// files it into its own sequence, so both printings are identical by construction.
    ///
    /// Authored blocks support substitution tokens, same convention as BriefingDocumentSO:
    ///   {BUILD}     — Application.version
    ///   {OPERATOR}  — local profile nickname
    ///   {MIN}/{MAX} — signature length limits
    /// </summary>
    [CreateAssetMenu(fileName = "HelloCommand", menuName = "Scriptable Objects/HelloCommand")]
    public class HelloCommandSO : CommandSO
    {
        [Header("Text — supports {BUILD}, {OPERATOR}, {MIN}, {MAX}")]
        [TextArea(15, 30)]
        [SerializeField, RequiredValue]
        [FormerlySerializedAs("_helloMessagePartBeforeBuild")] private string _bootHeader;

        [TextArea(15, 30)]
        [SerializeField, RequiredValue]
        [FormerlySerializedAs("_helloMessagePartAfterBuild")] private string _recordFooter;

        [TextArea(15, 30)]
        [SerializeField, RequiredValue]
        [FormerlySerializedAs("_helloMessagePartAfterBuildAfterWelcome")] private string _readyFooter;

        [Header("Commands")]
        [Tooltip("Run first when the register entry is still unsigned. Without it the boot cannot ask for a name.")]
        [SerializeField, RequiredValue] private SignCommandSO _signCommand;
        [Tooltip("Owns the OPERATOR RECORD card. HELLO prints the same block the RECORD command does.")]
        [SerializeField, RequiredValue] private OperatorRecordCommandSO _recordCommand;

        [Header("Record Formatting")]
        [Tooltip("Column the dot leaders run to. Keep consistent with the authored text blocks.")]
        [SerializeField] private int _leaderColumn = 26;

        [Header("Telegraph Link")]
        [Tooltip("Firmware date the link counter counts from. Never shown to the player directly.")]
        [SerializeField] private string _linkOpenSince = "1991-08-19";
        [Tooltip("Chance the link log notes traffic that should not exist. Keep rare — 0 disables it.")]
        [SerializeField, Range(0f, 0.3f)] private float _keyedTodayChance = 0.06f;

        [Header("Register Lookup")]
        [Tooltip("Progress bar shown while the terminal 'reads the register' before printing the operator record.")]
        [SerializeField, RequiredValue] private ProgressBarConfigSO _registerLookupBarConfig;

        [Header("Debug")]
        [Tooltip("🐛 Editor/dev convenience — skips typing and the register lookup bar, prints everything instantly. The signature step is interactive and still has to be answered.")]
        [SerializeField] private bool _debugInstantSkipAll;

        private bool _keyedToday;

        // ─── Register ─────────────────────────────────────────────────────────────

        private string RegisterHeaderBlock
        {
            get
            {
                var block = new System.Text.StringBuilder();
                block.AppendLine();
                block.AppendLine(DotLeaders.Row("REGISTER", "MOUNTED", _leaderColumn));
                block.AppendLine(DotLeaders.Row("TELEGRAPH LINK", LinkStatus(), _leaderColumn));
                return block.ToString();
            }
        }

        // Counts from the firmware date to the player's own clock. The number is real, grows
        // every day, is never explained, and never goes down. 📡
        private string LinkStatus()
        {
            DateTime.TryParse(_linkOpenSince, CultureInfo.InvariantCulture,
                DateTimeStyles.None, out DateTime since);

            double days = Math.Max(0d, (DateTime.Now - since).TotalDays);
            string count = days.ToString("#,##0.00", CultureInfo.InvariantCulture).Replace(',', ' ');

            return _keyedToday
                ? $"OPEN.  {count} DAYS.  KEYED TODAY"
                : $"OPEN.  {count} DAYS";
        }

        // ─── Execution ────────────────────────────────────────────────────────────

        // A missing RECORD asset must not take the whole main menu down with it — the boot
        // prints without a card and the null-reference scanner reports the unassigned field.
        private string RecordCard
        {
            get
            {
                if (_recordCommand != null) return _recordCommand.BuildCard();

                Debug.LogWarning($"[{nameof(HelloCommandSO)}] No record command assigned — OPERATOR RECORD skipped.");
                return string.Empty;
            }
        }

        public override IEnumerator Execute(CommandContext ctx, Action<CommandResult> onComplete)
        {
            ServiceLocator.Resolve<IInputWriteService>().SetActionMapToPlayer(); // disable cursor input for the boot sequence

            _keyedToday = UnityEngine.Random.value < _keyedTodayChance;

            bool unsigned = !ServiceLocator.Resolve<IPlayerLocalProfile>().HasSignature && _signCommand != null;
            var tokens = TerminalTokens.Build();

            if (_debugInstantSkipAll)
            {
                yield return ExecuteInstant(ctx, tokens, unsigned);
                onComplete(CommandResult.Ok(""));
                ServiceLocator.Resolve<IInputWriteService>().SetActionMapToUI(); // re-enable cursor input after the boot sequence
                yield break;
            }

            yield return UI_Utils.Printing(TerminalTokens.Substitute(_bootHeader, tokens), ctx, null);
            if (Cancelled(ctx, onComplete)) yield break;

            yield return UI_Utils.Printing(RegisterHeaderBlock, ctx, null);
            if (Cancelled(ctx, onComplete)) yield break;

            PrintSingleSpacerLine(ctx);
            PrintSingleSpacerLine(ctx);

            // ✍️ Nothing below this point may print an OPERATOR RECORD for a blank line in the
            // register, so the signature is taken first and the tokens are rebuilt afterwards.
            if (unsigned)
            {
                yield return RunSignature(ctx);
                if (Cancelled(ctx, onComplete)) yield break;
                tokens = TerminalTokens.Build();
            }

            yield return PrintRegisterLookupBar(ctx);
            if (Cancelled(ctx, onComplete)) yield break;

            // Two blank lines above OPERATOR RECORD — mirrored by OperatorRecordCommandSO's
            // own Execute() so the RECORD command reproduces the same spacing standalone.
            PrintSingleSpacerLine(ctx);
            PrintSingleSpacerLine(ctx);

            var messages = new List<string>
            {
                RecordCard,
                TerminalTokens.Substitute(_recordFooter, tokens),
                TerminalTokens.Substitute(_readyFooter, tokens),
            };

            foreach (string message in messages)
            {
                yield return UI_Utils.Printing(message, ctx, null);
                if (Cancelled(ctx, onComplete)) yield break;
            }

            onComplete(CommandResult.Ok(""));

            ServiceLocator.Resolve<IInputWriteService>().SetActionMapToUI(); // re-enable cursor input after the boot sequence
        }

        // Hands the terminal over to SIGN and takes the boot lock back afterwards: the input
        // line goes away again and the cursor stays disabled while the record prints. 🔒
        private IEnumerator RunSignature(CommandContext ctx)
        {
            var input = ServiceLocator.Resolve<IInputWriteService>();

            input.SetActionMapToUI();
            yield return _signCommand.Execute(ctx, _ => { });

            ctx.Terminal.EndLineCapture();
            ctx.Terminal.DisableInput();
            ctx.Terminal.HideInput();
            input.SetActionMapToPlayer();
        }

        // Instant path prints every block via Print (no typewriter) and skips the lookup bar
        // entirely. The signature cannot be faked, so an unsigned terminal still stops here.
        private IEnumerator ExecuteInstant(CommandContext ctx, Dictionary<string, string> tokens, bool unsigned)
        {
            ctx.Terminal.Print(TerminalTokens.Substitute(_bootHeader, tokens));
            ctx.Terminal.Print(RegisterHeaderBlock);

            if (unsigned)
            {
                yield return RunSignature(ctx);
                tokens = TerminalTokens.Build();
            }
            PrintSingleSpacerLine(ctx);
            PrintSingleSpacerLine(ctx);

            ctx.Terminal.Print(RecordCard);
            ctx.Terminal.Print(TerminalTokens.Substitute(_recordFooter, tokens));
            ctx.Terminal.Print(TerminalTokens.Substitute(_readyFooter, tokens));
        }

        private IEnumerator PrintRegisterLookupBar(CommandContext ctx)
        {
            bool isCompleted = false;
            ctx.Terminal.PrintProgressBar(null, _registerLookupBarConfig, 1, false, null, () => isCompleted = true);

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

        // Empty TMP text can collapse to zero preferred height in the layout group — a real
        // glyph (space) forces TMP to reserve a full line's height, an empty string does not.
        private void PrintSingleSpacerLine(CommandContext ctx)
        {
            ctx.Terminal.InstantiateInvisible();
        }

        private bool Cancelled(CommandContext ctx, Action<CommandResult> onComplete)
        {
            if (!ctx.CancellationToken.IsCancellationRequested) return false;

            ctx.Terminal.StopTyping();
            onComplete(CommandResult.Cancelled(""));
            return true;
        }
    }
}
