using Avgurenok.API;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace Avgurenok.UI
{
    /// <summary>
    /// Substitution tokens shared by the terminal's authored text blocks (HELLO, SIGN,
    /// RECORD), same convention as BriefingDocumentSO. Kept in one place so a token added
    /// for one command is immediately available to the others. 🔤
    ///
    ///   {BUILD}     — Application.version
    ///   {OPERATOR}  — local profile nickname, uppercased
    ///   {MIN}/{MAX} — signature length limits (OperatorSignature)
    /// </summary>
    public static class TerminalTokens
    {
        public static Dictionary<string, string> Build()
        {
            var profile = ServiceLocator.Resolve<IPlayerLocalProfile>();
            return new Dictionary<string, string>
            {
                { "{BUILD}", Application.version },
                { "{OPERATOR}", profile.Nickname.ToUpperInvariant() },
                { "{MIN}", OperatorSignature.MinLength.ToString(CultureInfo.InvariantCulture) },
                { "{MAX}", OperatorSignature.MaxLength.ToString(CultureInfo.InvariantCulture) },
            };
        }

        public static string Substitute(string source, Dictionary<string, string> tokens)
        {
            if (string.IsNullOrEmpty(source)) return source;

            foreach (var pair in tokens)
                source = source.Replace(pair.Key, pair.Value);

            return source;
        }
    }
}
