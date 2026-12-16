using Unity.Scripting.LifecycleManagement;
using System.Collections.Generic;

namespace Avgurenok.API
{
    public enum Text
    {
        ClearingScreenText,
        CancelError,
        UnexpectedError,
        InvisibleLine,
        TextLine,
        Indent,
    }
    public static class TextDictionary
    {
        private static readonly string[] _clearingTexts = new string[]
        {
        "[CLEARING]",
        "Clearing the screen...",
        "Clearing..."
        };
        private static readonly string[] _infoCorruptedErrors = new string[]
        {
        "[ERROR: INFORMATION_IS_CORRUPTED_ERROR]",
        };
        private static readonly string[] _cancelErrors = new string[]
        {
        "[CANCELLED]",
        "[CANCE",
        "CANCELLED",
        "[CANCELLED_]",
        "[ERROR: UNEXPECTED_INTERRUPT_ERROR]"
        };
        private static readonly string[] _unexpectedErrors = new string[]
        {
        "[ERROR: UNEXPECTED_FAILURE]",
        "[UNEXPECTED_ERROR]",
        "[UNEXPECTED_ERROR_]",
        "UNEXPECTED_FAILURE_",
        };

        [NoAutoStaticsCleanup]
        private static readonly Dictionary<Text, string[]> _textDictionary = new()
    {
        { Text.ClearingScreenText, _clearingTexts },
        { Text.CancelError, _cancelErrors },
        { Text.UnexpectedError, _unexpectedErrors },
    };

        public static string Get(Text key, bool randomize) => randomize ? Random(_textDictionary[key]) : _textDictionary[key][0];

        private static string Random(params string[] args)
        {
            int count = args.Length;
            int index = UnityEngine.Random.Range(0, count);
            return index < count ? args[index] : "";
        }
    }
}