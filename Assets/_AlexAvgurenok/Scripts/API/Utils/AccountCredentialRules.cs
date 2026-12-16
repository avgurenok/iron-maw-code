namespace Avgurenok.API
{
    /// <summary>
    /// Unity Authentication username/password format, checked before anything is sent: a malformed form never
    /// costs a request or counts as a failed attempt. Messages are player-facing (menu voice).
    /// </summary>
    public static class AccountCredentialRules
    {
        public const int UsernameMin = 3;
        public const int UsernameMax = 20;
        public const int PasswordMin = 8;
        public const int PasswordMax = 30;

        public const string UsernameHint = "3-20 LETTERS, DIGITS OR . - @ _";
        public const string PasswordHint = "8-30 CHARACTERS: A CAPITAL, A SMALL LETTER, A DIGIT AND A SYMBOL";

        public static bool TryValidateUsername(string username, out string refusal)
        {
            refusal = null;
            if (string.IsNullOrEmpty(username)) { refusal = "WRITE YOUR ACCOUNT NAME."; return false; }
            if (username.Length < UsernameMin || username.Length > UsernameMax)
            {
                refusal = $"ACCOUNT NAME: {UsernameMin}-{UsernameMax} CHARACTERS.";
                return false;
            }
            foreach (char c in username)
            {
                bool ok = c < 128 && (char.IsLetterOrDigit(c) || c == '.' || c == '-' || c == '@' || c == '_');
                if (!ok) { refusal = "ACCOUNT NAME: ONLY LETTERS, DIGITS AND . - @ _"; return false; }
            }
            return true;
        }

        /// <summary>Sign-in only checks the length: the full rule set is the server's, and old accounts may predate it.</summary>
        public static bool TryValidatePasswordForSignIn(string password, out string refusal)
        {
            refusal = null;
            if (string.IsNullOrEmpty(password)) { refusal = "WRITE YOUR PASSWORD."; return false; }
            if (password.Length > PasswordMax) { refusal = $"PASSWORD: AT MOST {PasswordMax} CHARACTERS."; return false; }
            return true;
        }

        public static bool TryValidateNewPassword(string password, out string refusal)
        {
            refusal = null;
            if (string.IsNullOrEmpty(password)) { refusal = "CHOOSE A PASSWORD."; return false; }
            if (password.Length < PasswordMin || password.Length > PasswordMax)
            {
                refusal = $"PASSWORD: {PasswordMin}-{PasswordMax} CHARACTERS.";
                return false;
            }

            bool upper = false, lower = false, digit = false, symbol = false;
            foreach (char c in password)
            {
                if (char.IsUpper(c)) upper = true;
                else if (char.IsLower(c)) lower = true;
                else if (char.IsDigit(c)) digit = true;
                else if (!char.IsWhiteSpace(c)) symbol = true;
            }

            if (!upper) refusal = "PASSWORD NEEDS A CAPITAL LETTER.";
            else if (!lower) refusal = "PASSWORD NEEDS A SMALL LETTER.";
            else if (!digit) refusal = "PASSWORD NEEDS A DIGIT.";
            else if (!symbol) refusal = "PASSWORD NEEDS A SYMBOL, LIKE ! OR #.";
            return refusal == null;
        }
    }
}
