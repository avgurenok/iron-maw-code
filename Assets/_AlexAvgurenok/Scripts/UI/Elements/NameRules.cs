using Avgurenok.API;
using Avgurenok.Gameplay;

namespace Avgurenok.UI
{
    /// <summary>What the menus say about a contributor name. The rules themselves live in OperatorSignature.</summary>
    public static class NameRules
    {
        public static string Hint => Loc.F("{0} TO {1} LETTERS OR DIGITS. ENTER SAVES.", OperatorSignature.MinLength, OperatorSignature.MaxLength);

        public static string Refusal(SignatureRejection rejection) => rejection switch
        {
            SignatureRejection.TooShort => Loc.F("TOO SHORT. AT LEAST {0} LETTERS.", OperatorSignature.MinLength),
            SignatureRejection.TooLong => Loc.F("TOO LONG. AT MOST {0} LETTERS.", OperatorSignature.MaxLength),
            _ => Loc.T("USE LETTERS OR DIGITS."),
        };
    }
}
