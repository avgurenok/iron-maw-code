using UnityEngine;

namespace Avgurenok.Core
{
    /// <summary>
    /// PlayerPrefs side of a remembered account. The secret (the UGS session token) stays inside Unity
    /// Authentication under the account profile; this keeps only the flag and the username to show.
    /// </summary>
    internal static class AccountSessionMemory
    {
        private const string RememberedKey = "Account.Remembered";
        private const string UsernameKey = "Account.Username";

        public static bool IsRemembered => PlayerPrefs.GetInt(RememberedKey, 0) == 1;
        public static string Username => PlayerPrefs.GetString(UsernameKey, string.Empty);

        public static void Remember(string username)
        {
            PlayerPrefs.SetInt(RememberedKey, 1);
            PlayerPrefs.SetString(UsernameKey, username ?? string.Empty);
            PlayerPrefs.Save();
        }

        public static void Forget()
        {
            PlayerPrefs.DeleteKey(RememberedKey);
            PlayerPrefs.DeleteKey(UsernameKey);
            PlayerPrefs.Save();
        }
    }
}
