using System.Text;

namespace Avgurenok.API
{
    /// <summary>Why a signature was refused. Drives the authored refusal line in SignCommandSO. ✍️</summary>
    public enum SignatureRejection
    {
        None = 0,
        TooShort = 1,
        TooLong = 2,
        Unreadable = 3,
    }

    /// <summary>
    /// The single source of truth for what may be written on the register line — the
    /// operator name the SIGN command commits through IPlayerInfoWriteService. 📇
    ///
    /// MaxLength is not a taste call, it is the tightest thing the name has to fit into:
    ///   • OPERATOR RECORD card — 59 inner columns, 30 of them eaten by "  NAME" + leaders,
    ///     leaving 29. A longer name is hard-cut by the card, which reads as a bug.
    ///   • Briefing crew manifest — BriefingPrinter sanitises to 28 characters before the
    ///     column width is derived, so 28 is where the two limits actually meet.
    ///   • PlayerInfo.Nickname — FixedString64Bytes, 61 UTF-8 bytes. 28 Cyrillic characters
    ///     cost 56 bytes and still fit; the byte check below covers anything heavier.
    /// Change MaxLength only together with the card width and the manifest sanitiser.
    /// </summary>
    public static class OperatorSignature
    {
        public const int MinLength = 1;
        public const int MaxLength = 28;

        /// <summary>
        /// Trims, collapses whitespace runs and drops everything a terminal line cannot
        /// carry. Rich-text angle brackets are stripped rather than refused: the nickname
        /// is printed into TMP labels all over the game, and "&lt;color=red&gt;" in a name
        /// would silently eat the rest of a line. 🖋️
        /// </summary>
        public static bool TryNormalize(string raw, out string normalized, out SignatureRejection rejection)
        {
            normalized = Clean(raw);

            if (!HasReadableMark(normalized))
            {
                rejection = SignatureRejection.Unreadable;
                return false;
            }
            if (normalized.Length < MinLength)
            {
                rejection = SignatureRejection.TooShort;
                return false;
            }
            if (normalized.Length > MaxLength || Encoding.UTF8.GetByteCount(normalized) > PlayerInfo.NicknameMaxBytes)
            {
                rejection = SignatureRejection.TooLong;
                return false;
            }

            rejection = SignatureRejection.None;
            return true;
        }

        private static string Clean(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return string.Empty;

            var builder = new StringBuilder(raw.Length);
            bool lastWasSpace = false;

            foreach (char character in raw.Trim())
            {
                if (char.IsControl(character)) continue;
                if (character == '<' || character == '>') continue;

                bool isSpace = char.IsWhiteSpace(character);
                if (isSpace && (lastWasSpace || builder.Length == 0)) continue;
                lastWasSpace = isSpace;

                builder.Append(isSpace ? ' ' : character);
            }

            return builder.ToString().TrimEnd();
        }

        // A line of punctuation is not a signature — the register wants a hand, not a mark.
        private static bool HasReadableMark(string value)
        {
            foreach (char character in value)
                if (char.IsLetterOrDigit(character)) return true;

            return false;
        }
    }
}
