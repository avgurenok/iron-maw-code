#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
// 🌐 Windows-only P/Invoke (Netapi32) — excluded from web/Mac builds.
using System;
using System.Runtime.InteropServices;
using UnityEngine;

namespace Avgurenok.Core
{
    // 🪟 Reads the Windows account's "Full Name" field (Control Panel → User Accounts)
    // via raw WinAPI P/Invoke. System.Management/WMI does not initialize under Mono —
    // this bypasses that entirely by calling Netapi32.dll directly.
    internal static class WindowsFullNameResolver
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct USER_INFO_2
        {
            public string usri2_name;
            public string usri2_password;
            public uint usri2_password_age;
            public uint usri2_priv;
            public string usri2_home_dir;
            public string usri2_comment;
            public uint usri2_flags;
            public string usri2_script_path;
            public uint usri2_auth_flags;
            public string usri2_full_name;
            public string usri2_usr_comment;
            public string usri2_parms;
            public string usri2_workstations;
            public uint usri2_last_logon;
            public uint usri2_last_logoff;
            public uint usri2_acct_expires;
            public uint usri2_max_storage;
            public uint usri2_units_per_week;
            public IntPtr usri2_logon_hours;
            public uint usri2_bad_pw_count;
            public uint usri2_num_logons;
            public string usri2_logon_server;
            public uint usri2_country_code;
            public uint usri2_code_page;
        }

        [DllImport("Netapi32.dll", CharSet = CharSet.Unicode)]
        private static extern int NetUserGetInfo(string servername, string username, uint level, out IntPtr bufptr);

        [DllImport("Netapi32.dll")]
        private static extern int NetApiBufferFree(IntPtr buffer);

        public static string Resolve()
        {
            string fullName = TryReadFullNameViaWinApi();
            return string.IsNullOrWhiteSpace(fullName)
                ? Environment.UserName
                : fullName;
        }

        private static string TryReadFullNameViaWinApi()
        {
            IntPtr bufPtr = IntPtr.Zero;
            try
            {
                int result = NetUserGetInfo(null, Environment.UserName, 2, out bufPtr);
                if (result != 0)
                {
                    Debug.LogWarning($"🪟 NetUserGetInfo failed with error code {result}");
                    return null;
                }

                var info = Marshal.PtrToStructure<USER_INFO_2>(bufPtr);
                Debug.Log($"🪟 WinAPI FullName resolved: '{info.usri2_full_name}'");
                return info.usri2_full_name;
            }
            catch (Exception e)
            {
                Debug.LogWarning($"🪟 NetUserGetInfo threw, falling back to Environment.UserName: {e}");
                return null;
            }
            finally
            {
                if (bufPtr != IntPtr.Zero)
                    NetApiBufferFree(bufPtr);
            }
        }
    }
}
#endif
