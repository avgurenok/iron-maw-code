using Avgurenok.API;
using System;
using System.Collections;
using System.Globalization;
using UnityEngine;

namespace Avgurenok.UI
{
    /// <summary>
    /// Prints the OPERATOR RECORD card — dry, on demand (RECORD), and as the block HELLO
    /// files under its boot sequence. The card lives here rather than inside HelloCommandSO
    /// so both paths print byte-identical output: one card, one owner. 📇
    ///
    /// The card is filed by register entry; the NAME line is whatever the operator signed
    /// with SIGN. An unsigned terminal has no record to print — see _noSignatureText.
    /// </summary>
    [CreateAssetMenu(fileName = "RecordCommand", menuName = "Scriptable Objects/RecordCommand")]
    public class OperatorRecordCommandSO : CommandSO
    {
        [Header("Record Formatting")]
        [Tooltip("Column the dot leaders run to. Keep consistent with the authored text blocks.")]
        [SerializeField] private int _leaderColumn = 26;

        [Header("Operator Card Frame")]
        [Tooltip("Characters between the two side borders. Long values are cut, not wrapped. 59 leaves 29 chars for a name.")]
        [SerializeField] private int _cardInnerWidth = 59;
        [Tooltip("Swap to Single or Ascii if the terminal font is missing CP437 double-line glyphs.")]
        [SerializeField] private FrameStyle _frameStyle = FrameStyle.Double;
        [Tooltip("Title printed into the top border.")]
        [SerializeField] private string _cardTitle = "OPERATOR RECORD";
        [Tooltip("Right-aligned tag in the bottom border. Empty = plain border.")]
        [SerializeField] private string _cardFooterTag = "SHEET 1 OF 1";
        [Tooltip("Rule between identity fields and service record.")]
        [SerializeField] private bool _ruleAfterIdentity = true;

        [Header("Text — supports {BUILD}, {OPERATOR}, {MIN}, {MAX}")]
        [Tooltip("Printed instead of the card when the operator has never signed the register.")]
        [TextArea(2, 6)]
        [SerializeField, RequiredValue] private string _noSignatureText;

        private const string NoEntries = "NO ENTRIES";

        // ─── Card ─────────────────────────────────────────────────────────────────

        /// <summary>The whole card as one printable block. HelloCommandSO prints this too. 🖨️</summary>
        public string BuildCard()
        {
            bool hasRecord = ServiceLocator.TryResolve<IOperatorRecordService>(out var record);
            var profile = ServiceLocator.Resolve<IPlayerLocalProfile>();
            var glyphs = BoxGlyphs.For(_frameStyle);

            var card = new System.Text.StringBuilder();
            card.AppendLine(TopBorder(glyphs));
            card.AppendLine(BlankLine(glyphs));

            card.AppendLine(CardRow(glyphs, "NAME", profile.Nickname.ToUpperInvariant()));

            if (_ruleAfterIdentity) card.AppendLine(RuleLine(glyphs));

            AppendServiceRows(card, glyphs, hasRecord, record);

            card.AppendLine(BlankLine(glyphs));
            card.AppendLine(BottomBorder(glyphs));
            return card.ToString();
        }

        private void AppendServiceRows(System.Text.StringBuilder card, BoxGlyphs glyphs,
            bool hasRecord, IOperatorRecordService record)
        {
            card.AppendLine(CardRow(glyphs, "GRADE", hasRecord ? record.GradeTitle : "NOT ASSIGNED"));
            card.AppendLine(CardRow(glyphs, "CONSIGNMENTS DELIVERED",
                hasRecord ? record.ConsignmentsDelivered.ToString() : NoEntries));
            card.AppendLine(CardRow(glyphs, "LINE DISTANCE, TOTAL",
                hasRecord ? $"{record.TotalLineDistanceKm:F1} km" : NoEntries));

            // Only printed when there is something to print — a cold start says nothing at all.
            var outcome = hasRecord ? record.LastOutcome : ConsignmentOutcome.Unknown;
            if (outcome == ConsignmentOutcome.Unknown) return;

            card.AppendLine(CardRow(glyphs, "LAST ORDER", OutcomeText(outcome)));
        }

        private static string OutcomeText(ConsignmentOutcome outcome) => outcome switch
        {
            ConsignmentOutcome.Delivered => "DELIVERED",
            ConsignmentOutcome.Lost => "LOST",
            ConsignmentOutcome.Voided => "VOIDED",
            ConsignmentOutcome.Interrupted => "INTERRUPTED",
            _ => NoEntries,
        };

        // ─── Card frame ───────────────────────────────────────────────────────────

        private string CardRow(BoxGlyphs glyphs, string label, string value)
            => BodyLine(glyphs, DotLeaders.Row(label, value, _leaderColumn));

        // ⚠️ char + char is INTEGER addition in C#, not concatenation — two adjacent glyphs
        // would silently print as their summed code point. Every line below interpolates.

        // Two-space inset, hard cut on overflow — a field that ran out of room on the card.
        private string BodyLine(BoxGlyphs glyphs, string content)
        {
            string body = "  " + content;
            if (body.Length > _cardInnerWidth) body = body[.._cardInnerWidth];

            return $"{glyphs.Vertical}{body.PadRight(_cardInnerWidth)}{glyphs.Vertical}";
        }

        private string BlankLine(BoxGlyphs glyphs)
            => $"{glyphs.Vertical}{new string(' ', _cardInnerWidth)}{glyphs.Vertical}";

        private string RuleLine(BoxGlyphs glyphs)
            => $"{glyphs.RuleLeft}{new string(glyphs.RuleFill, _cardInnerWidth)}{glyphs.RuleRight}";

        private string TopBorder(BoxGlyphs glyphs)
        {
            string tag = string.IsNullOrEmpty(_cardTitle) ? string.Empty : $"[ {_cardTitle} ]";
            int fill = Mathf.Max(0, _cardInnerWidth - tag.Length - 1);

            return $"{glyphs.TopLeft}{glyphs.Horizontal}{tag}" +
                   $"{new string(glyphs.Horizontal, fill)}{glyphs.TopRight}";
        }

        private string BottomBorder(BoxGlyphs glyphs)
        {
            string tag = string.IsNullOrEmpty(_cardFooterTag) ? string.Empty : $"[ {_cardFooterTag} ]";
            int fill = Mathf.Max(0, _cardInnerWidth - tag.Length - 1);

            return $"{glyphs.BottomLeft}{new string(glyphs.Horizontal, fill)}{tag}" +
                   $"{glyphs.Horizontal}{glyphs.BottomRight}";
        }

        // ─── Execution ────────────────────────────────────────────────────────────

        // Dry print: no boot header, no register lookup bar, no footers — just the card, typed
        // and spaced exactly the way HELLO files it under its own boot sequence: two blank
        // lines above, two below. Execute prints the card itself (rather than handing it back
        // as CommandResult.Message) so it can place the spacer lines around it precisely.
        public override IEnumerator Execute(CommandContext ctx, Action<CommandResult> onComplete)
        {
            var profile = ServiceLocator.Resolve<IPlayerLocalProfile>();

            if (!profile.HasSignature)
            {
                onComplete(CommandResult.Fail(TerminalTokens.Substitute(_noSignatureText, TerminalTokens.Build())));
                yield break;
            }

            PrintSpacerLine(ctx);
            PrintSpacerLine(ctx);

            yield return UI_Utils.Printing(BuildCard(), ctx, null);
            if (Cancelled(ctx, onComplete)) yield break;

            // BuildCard()'s own trailing newline already reads as one blank line below the
            // border — this adds a second, guaranteed one instead of leaving it to whatever
            // text happens to print after RECORD.
            PrintSpacerLine(ctx);

            onComplete(CommandResult.Ok(""));
        }

        // Empty TMP text can collapse to zero preferred height in the layout group — a real
        // glyph (space) forces TMP to reserve a full line's height, an empty string does not.
        private void PrintSpacerLine(CommandContext ctx) => ctx.Terminal.InstantiateInvisible();

        private bool Cancelled(CommandContext ctx, Action<CommandResult> onComplete)
        {
            if (!ctx.CancellationToken.IsCancellationRequested) return false;

            ctx.Terminal.StopTyping();
            onComplete(CommandResult.Cancelled(""));
            return true;
        }
    }

    /// <summary>Box-drawing set for the operator card. Ascii is the safe fallback. 🧱</summary>
    public enum FrameStyle { Double, Single, Ascii }

    public readonly struct BoxGlyphs
    {
        public readonly char TopLeft, TopRight, BottomLeft, BottomRight;
        public readonly char Horizontal, Vertical;
        public readonly char RuleLeft, RuleRight, RuleFill;

        private BoxGlyphs(string set)
        {
            TopLeft = set[0]; TopRight = set[1]; BottomLeft = set[2]; BottomRight = set[3];
            Horizontal = set[4]; Vertical = set[5];
            RuleLeft = set[6]; RuleRight = set[7]; RuleFill = set[8];
        }

        // Order: TL TR BL BR  H V  RuleL RuleR RuleFill
        public static BoxGlyphs For(FrameStyle style) => style switch
        {
            FrameStyle.Single => new BoxGlyphs("\u250c\u2510\u2514\u2518\u2500\u2502\u251c\u2524\u2500"),
            FrameStyle.Ascii => new BoxGlyphs("++++-|++-"),
            _ => new BoxGlyphs("\u2554\u2557\u255a\u255d\u2550\u2551\u255f\u2562\u2500"),
        };
    }

    /// <summary>Dotted leader row — "LABEL ..... VALUE". Shared by the card and the boot header. 📏</summary>
    public static class DotLeaders
    {
        public static string Row(string label, string value, int leaderColumn)
        {
            int dots = Mathf.Max(2, leaderColumn - label.Length);
            return $"{label} {new string('.', dots)} {value}";
        }
    }
}
