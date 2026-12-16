using Unity.Scripting.LifecycleManagement;
using Avgurenok.API;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Unity.Netcode;
using Unity.Netcode.Transports.UTP;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;
#if UNITY_WEBGL && !UNITY_EDITOR
using System.Runtime.InteropServices;
#endif

namespace Avgurenok.Core
{
    /// <summary>
    /// ~ (tilde / Backquote key) or \ (Backslash key, for layouts where the tilde is blocked) saves a log for playtest triage, in any build (not only Development).
    /// Web: the heavy lifting is in Plugins/WebGL/IronMawLogExport.jslib (console capture, Sentry upload, hotkey,
    /// download; all survive a wasm crash); this class only pushes game/network state and tester identity every few seconds.
    /// Desktop: state header + Player.log and Player-prev.log (for crashes) into the Downloads folder.
    /// Editor: state header + an in-memory log buffer for this Play Mode session.
    /// Creates itself before the first scene, without Bootstrapper/ServiceLocator, since logs matter most when boot fails.
    /// Tilde because letter keys fire while typing in chat/nickname/lobby code, and ` / ~ are rare in such input.
    /// Cmd+` (macOS window switcher) is ignored.
    /// </summary>
    [NoAutoStaticsCleanup]
    internal sealed class LogExporter : MonoBehaviour
    {
        private const float CONTEXT_PUSH_INTERVAL = 3f;
        private const float TOAST_SECONDS = 5f;
        private const int MEMORY_LOG_MAX = 20000;

        private static LogExporter s_instance;

        // Own buffer for the Editor, and a fallback when Player.log can't be read.
        private static readonly object s_memoryLock = new();
        private static readonly Queue<string> s_memoryLog = new();
        // CS0414: not read in every platform branch of this file.
        #pragma warning disable CS0414
        private static int s_memoryDropped;
        #pragma warning restore CS0414

        private float _nextContextPush;
        private float _smoothedDeltaTime = 1f / 60f;
        private string _toast;
        private float _toastUntil;
        private GUIStyle _toastStyle;

#if UNITY_WEBGL && !UNITY_EDITOR
        [DllImport("__Internal")] private static extern void IronMaw_LogExport_Install(Action<int> beforeDownload);
        [DllImport("__Internal")] private static extern void IronMaw_LogExport_SetContext(string text);
        [DllImport("__Internal")] private static extern void IronMaw_LogExport_SetIdentity(string json);
        [DllImport("__Internal")] private static extern int IronMaw_LogExport_IsUploading();
        [DllImport("__Internal")] private static extern void IronMaw_LogExport_SetTestHook(Action test);
        [DllImport("__Internal")] private static extern void IronMaw_LogExport_SetConsent(int granted);
#endif

#if UNITY_WEBGL && !UNITY_EDITOR
        internal const bool UploadSupported = true;
#else
        internal const bool UploadSupported = false;
#endif

        /// <summary>Opens or closes the Sentry upload (web). The jslib keeps the answer for the next page load,
        /// so it can hold or drop startup lines before C# runs. Saving logs with ~ works either way.</summary>
        internal static void SetUploadConsent(bool granted)
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            try { IronMaw_LogExport_SetConsent(granted ? 1 : 0); }
            catch (Exception ex) { Debug.LogError($"[LogExporter] Passing upload consent ({granted}) to the page failed: {ex}"); }
#endif
        }

        [Serializable]
        private struct Identity
        {
            public string nickname;
            public bool signed;
            public string playerId;
            public string ugsPlayerId;
            public string version;
            public string build;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            s_instance = null;
            lock (s_memoryLock)
            {
                s_memoryLog.Clear();
                s_memoryDropped = 0;
            }
#if !UNITY_WEBGL || UNITY_EDITOR
            // As early as possible. Not needed on Web: the jslib captures the browser console directly.
            Application.logMessageReceivedThreaded -= CaptureLog;
            Application.logMessageReceivedThreaded += CaptureLog;
#endif
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Create()
        {
            if (s_instance != null) return;
            var go = new GameObject("[LogExporter]");
            DontDestroyOnLoad(go);
            s_instance = go.AddComponent<LogExporter>();
        }

        private void Awake()
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            IronMaw_LogExport_Install(OnBeforeWebDownload);
            IronMaw_LogExport_SetTestHook(OnTestError);
#endif
            Debug.Log("[LogExporter] Press '~ (tilde)' or '\\ (backslash)' to save a log file.");
        }

        private void OnDestroy()
        {
            if (s_instance == this) s_instance = null;
        }

        // A frame this long starves every socket: Relay drops a link after ~10 s of silence and the Lobby then removes
        // that player ~2 min later (build 4 playtest, 2026-12-09: a 16 s load freeze, then a solo host was "kicked").
        private const float StallLogSeconds = 2f;

        private void Update()
        {
            _smoothedDeltaTime = Mathf.Lerp(_smoothedDeltaTime, Time.unscaledDeltaTime, 0.05f);

            if (Time.unscaledDeltaTime >= StallLogSeconds)
                Debug.LogWarning($"[FrameStall] One frame took {Time.unscaledDeltaTime:0.0} s (scene '{UnityEngine.SceneManagement.SceneManager.GetActiveScene().name}', " +
                                 $"frame {Time.frameCount}). Network links time out after ~10 s of this.");

#if UNITY_WEBGL && !UNITY_EDITOR
            if (Time.unscaledTime >= _nextContextPush)
            {
                _nextContextPush = Time.unscaledTime + CONTEXT_PUSH_INTERVAL;
                PushContextToWeb();
            }
#else
            var kb = Keyboard.current;
            if (kb != null && (kb.backquoteKey.wasPressedThisFrame || kb.backslashKey.wasPressedThisFrame)
                && !kb.ctrlKey.isPressed && !kb.altKey.isPressed
                && !kb.leftCommandKey.isPressed && !kb.rightCommandKey.isPressed)
                SaveDesktopLog();
#endif
        }

        private void OnGUI()
        {
            if (_toast == null || Time.unscaledTime > _toastUntil) return;

            _toastStyle ??= new GUIStyle(GUI.skin.box)
            {
                fontSize = Mathf.Max(14, Screen.height / 50),
                alignment = TextAnchor.MiddleLeft,
                wordWrap = true,
                padding = new RectOffset(12, 12, 8, 8),
            };
            _toastStyle.normal.textColor = Color.white;

            var oldDepth = GUI.depth;
            GUI.depth = -10000;
            float width = Mathf.Min(Screen.width - 20, 900);
            float height = _toastStyle.CalcHeight(new GUIContent(_toast), width);
            GUI.Box(new Rect(10, 10, width, height), _toast, _toastStyle);
            GUI.depth = oldDepth;
        }

        private void ShowToast(string text)
        {
            _toast = text;
            _toastUntil = Time.unscaledTime + TOAST_SECONDS;
        }

#if UNITY_WEBGL && !UNITY_EDITOR
        private static void PushContextToWeb()
        {
            try
            {
                // Identity first: JS applies it only when the JSON changes, and the state line it
                // may upload right after should already carry the right tester.
                IronMaw_LogExport_SetIdentity(JsonUtility.ToJson(BuildIdentity()));
                IronMaw_LogExport_SetContext(BuildGameState());
            }
            catch (Exception ex) { Debug.LogWarning($"[LogExporter] Context push failed: {ex.Message}"); }
        }

        /// <param name="reason">1 = player requested the log (hotkey/console); 0 = automatic error report that only
        /// needs a fresh snapshot, so no toast.</param>
        [AOT.MonoPInvokeCallback(typeof(Action<int>))]
        private static void OnBeforeWebDownload(int reason)
        {
            PushContextToWeb();
            if (reason != 1) return;
            s_instance?.ShowToast(IronMaw_LogExport_IsUploading() != 0
                ? "Log sent to the developer and saved to your Downloads folder (~ or \\)."
                : "Log saved to your Downloads folder (~ or \\). Please send the file to the developer.");
        }

        /// <summary>ironMawTestError() in the browser console checks how errors and stacks look in Sentry for a build.
        /// Uses a real null dereference rather than throw, since that's what crashes in the game.</summary>
        [AOT.MonoPInvokeCallback(typeof(Action))]
        private static void OnTestError()
        {
            Debug.LogError("[LogExporter] Test error from ironMawTestError()");
            try { Debug.Log($"[LogExporter] unreachable: {DereferenceForTest(null)}"); }
            catch (Exception ex) { Debug.LogException(ex); }
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static int DereferenceForTest(string value) => value.Length;

        private static Identity BuildIdentity()
        {
            var id = new Identity
            {
                version = Application.version,
                build = Debug.isDebugBuild ? "debug" : "release",
            };
            if (ServiceLocator.TryResolve(out IPlayerLocalProfile profile))
            {
                id.nickname = profile.Nickname;
                id.signed = profile.HasSignature;
                id.playerId = profile.PlayerId;
            }
            if (ServiceLocator.TryResolve(out ILobbyReadService lobbyRead))
                id.ugsPlayerId = lobbyRead.AuthenticatorPlayerId;
            return id;
        }
#endif

#if !UNITY_WEBGL || UNITY_EDITOR
        private static void CaptureLog(string message, string stackTrace, LogType type)
        {
            var sb = new StringBuilder(message.Length + 64);
            sb.Append(DateTime.Now.ToString("HH:mm:ss.fff")).Append(" [").Append(type).Append("] ").Append(message);
            if (type != LogType.Log && !string.IsNullOrEmpty(stackTrace))
                sb.Append('\n').Append(stackTrace.TrimEnd());

            lock (s_memoryLock)
            {
                s_memoryLog.Enqueue(sb.ToString());
                while (s_memoryLog.Count > MEMORY_LOG_MAX)
                {
                    s_memoryLog.Dequeue();
                    s_memoryDropped++;
                }
            }
        }

        private void SaveDesktopLog()
        {
            try
            {
                var sb = new StringBuilder(1 << 20);
                sb.AppendLine($"IRON MAW log — saved {DateTime.Now:yyyy-MM-dd HH:mm:ss zzz}");
                sb.AppendLine();
                sb.AppendLine("===== Game state =====");
                sb.AppendLine(BuildGameState());
                sb.AppendLine();

                bool hasPlayerLog = false;
#if !UNITY_EDITOR
                string current = Application.consoleLogPath;
                if (!string.IsNullOrEmpty(current))
                {
                    hasPlayerLog = AppendFile(sb, "Player.log (this run)", current);
                    string prev = Path.Combine(Path.GetDirectoryName(current) ?? string.Empty,
                        Path.GetFileNameWithoutExtension(current) + "-prev" + Path.GetExtension(current));
                    AppendFile(sb, "Player-prev.log (previous run)", prev);
                }
#endif
                if (!hasPlayerLog)
                    AppendMemoryLog(sb);

                string dir = GetDownloadsFolder();
                Directory.CreateDirectory(dir);
                string path = Path.Combine(dir, $"ironmaw_{DateTime.Now:yyyyMMdd_HHmmss}.log");
                File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));

                Debug.Log($"[LogExporter] Log saved: {path}");
                ShowToast($"Log saved: {path}");
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[LogExporter] Saving the log failed: {ex}");
                ShowToast($"Saving the log failed: {ex.Message}");
            }
        }

        private static bool AppendFile(StringBuilder sb, string title, string path)
        {
            if (!File.Exists(path)) return false;
            try
            {
                // The engine holds Player.log open for writing, so read with FileShare.ReadWrite.
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream, Encoding.UTF8);
                sb.AppendLine($"===== {title}: {path} =====");
                sb.AppendLine(reader.ReadToEnd());
                sb.AppendLine();
                return true;
            }
            catch (Exception ex)
            {
                sb.AppendLine($"===== {title}: {path} — unreadable: {ex.Message} =====");
                return false;
            }
        }

        private static void AppendMemoryLog(StringBuilder sb)
        {
            lock (s_memoryLock)
            {
                sb.AppendLine($"===== Captured log ({s_memoryLog.Count} entries{(s_memoryDropped > 0 ? $", {s_memoryDropped} oldest dropped" : "")}) =====");
                foreach (string line in s_memoryLog)
                    sb.AppendLine(line);
            }
        }

        private static string GetDownloadsFolder()
        {
#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
            // The real Downloads folder (often moved to another drive), not %USERPROFILE%\Downloads.
            try
            {
                var downloadsId = new Guid("374DE290-123F-4565-9164-39C4925E467B");
                if (SHGetKnownFolderPath(downloadsId, 0, IntPtr.Zero, out IntPtr ptr) == 0)
                {
                    string known = System.Runtime.InteropServices.Marshal.PtrToStringUni(ptr);
                    System.Runtime.InteropServices.Marshal.FreeCoTaskMem(ptr);
                    if (!string.IsNullOrEmpty(known)) return known;
                }
            }
            catch { /* fall through */ }
#endif
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrEmpty(home))
            {
                string downloads = Path.Combine(home, "Downloads");
                if (Directory.Exists(downloads)) return downloads;
            }
            return Application.persistentDataPath;
        }

#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
        [System.Runtime.InteropServices.DllImport("shell32.dll")]
        private static extern int SHGetKnownFolderPath(
            [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.LPStruct)] Guid rfid,
            uint dwFlags, IntPtr hToken, out IntPtr ppszPath);
#endif
#endif

        /// <summary>Each section has its own try so one broken subsystem doesn't cost the whole snapshot.</summary>
        private static string BuildGameState()
        {
            var sb = new StringBuilder(4096);
            Section(sb, "Build", s =>
            {
                s.AppendLine($"Version: {Application.version} | Unity {Application.unityVersion} | build GUID {Application.buildGUID}");
                s.AppendLine($"Platform: {Application.platform} | debug build: {Debug.isDebugBuild} | editor: {Application.isEditor}");
            });
            Section(sb, "Player", s =>
            {
                if (!ServiceLocator.TryResolve(out IPlayerLocalProfile profile)) { s.AppendLine("Profile: not registered"); return; }
                s.AppendLine($"Nickname: {profile.Nickname}{(profile.HasSignature ? "" : " (unsigned placeholder)")} | PlayerId {profile.PlayerId}");
            });
            Section(sb, "Time", s =>
            {
                float fps = s_instance != null && s_instance._smoothedDeltaTime > 0 ? 1f / s_instance._smoothedDeltaTime : 0f;
                s.AppendLine($"Local: {DateTime.Now:yyyy-MM-dd HH:mm:ss zzz} | since start: {Time.realtimeSinceStartup:F1} s | frame {Time.frameCount}");
                s.AppendLine($"FPS (smoothed): {fps:F1} | timeScale {Time.timeScale} | targetFrameRate {Application.targetFrameRate}");
            });
            Section(sb, "System", s =>
            {
                s.AppendLine($"OS: {SystemInfo.operatingSystem} | device: {SystemInfo.deviceModel} ({SystemInfo.deviceType})");
                s.AppendLine($"CPU: {SystemInfo.processorType} x{SystemInfo.processorCount} | RAM: {SystemInfo.systemMemorySize} MB");
                s.AppendLine($"GPU: {SystemInfo.graphicsDeviceName} | {SystemInfo.graphicsDeviceVendor} | {SystemInfo.graphicsDeviceVersion}");
                s.AppendLine($"GPU API: {SystemInfo.graphicsDeviceType} | shader level {SystemInfo.graphicsShaderLevel} | VRAM {SystemInfo.graphicsMemorySize} MB | max texture {SystemInfo.maxTextureSize}");
            });
            Section(sb, "Display", s =>
            {
                s.AppendLine($"Screen: {Screen.width}x{Screen.height} | {Screen.fullScreenMode} | dpi {Screen.dpi} | refresh {Screen.currentResolution.refreshRateRatio.value:F0} Hz");
                s.AppendLine($"Quality: {QualitySettings.names[QualitySettings.GetQualityLevel()]} | vSync {QualitySettings.vSyncCount}");
            });
            Section(sb, "Scenes", s =>
            {
                var names = new List<string>();
                for (int i = 0; i < SceneManager.sceneCount; i++)
                {
                    var scene = SceneManager.GetSceneAt(i);
                    names.Add(scene.name + (scene.isLoaded ? "" : " (loading)"));
                }
                s.AppendLine($"Loaded: {string.Join(", ", names)} | active: {SceneManager.GetActiveScene().name}");
            });
            Section(sb, "Netcode (NGO)", s =>
            {
                var nm = NetworkManager.Singleton;
                if (nm == null) { s.AppendLine("NetworkManager: none"); return; }
                s.AppendLine($"Listening: {nm.IsListening} | host {nm.IsHost} | server {nm.IsServer} | client {nm.IsClient} | connected client {nm.IsConnectedClient} | shutting down {nm.ShutdownInProgress}");
                s.AppendLine($"LocalClientId: {nm.LocalClientId} | connected clients: {(nm.IsServer ? nm.ConnectedClientsIds.Count.ToString() : "n/a (client)")}");
                if (!string.IsNullOrEmpty(nm.DisconnectReason))
                    s.AppendLine($"Last disconnect reason: {nm.DisconnectReason}");
                var utp = nm.GetComponent<UnityTransport>();
                if (utp != null)
                    s.AppendLine($"Transport: {utp.Protocol} | websockets {utp.UseWebSockets} | connect timeout {utp.ConnectTimeoutMS} ms x{utp.MaxConnectAttempts} | disconnect timeout {utp.DisconnectTimeoutMS} ms");
            });
            Section(sb, "Relay", s => s.AppendLine(RelayRegionSelector.DescribeState()));
            Section(sb, "Lobby", s =>
            {
                if (!ServiceLocator.TryResolve(out ILobbyReadService lobbyRead)) { s.AppendLine("Lobby service: not registered"); return; }
                s.AppendLine($"Session state: {lobbyRead.SessionState} | local player: {lobbyRead.AuthenticatorPlayerId ?? "-"}");
                var lobby = lobbyRead.CurrentActualLobby;
                if (lobby == null) { s.AppendLine("Lobby: none"); return; }
                s.AppendLine($"Lobby: '{lobby.Name}' id {lobby.Id} code {lobby.LobbyCode} | host {lobby.HostId} | private {lobby.IsPrivate} | {lobby.Players?.Count}/{lobby.MaxPlayers}");
                if (lobby.Players != null)
                    foreach (var p in lobby.Players)
                    {
                        string nick = p.Data != null && p.Data.TryGetValue(Keys.Nickname, out var n) ? n.Value : "?";
                        string ready = p.Data != null && p.Data.TryGetValue(Keys.IsReady, out var r) ? r.Value : "?";
                        s.AppendLine($"  - {p.Id} '{nick}' ready={ready} allocation={(string.IsNullOrEmpty(p.AllocationId) ? "-" : p.AllocationId)}");
                    }
            });
            Section(sb, "Session watchdog", s =>
            {
                if (ServiceLocator.TryResolve(out IConnectionWatchdogService watchdog))
                    s.AppendLine($"Pending forced session end: {(watchdog.PendingSessionEndReason?.ToString() ?? "-")}");
            });
            return sb.ToString().TrimEnd();
        }

        private static void Section(StringBuilder sb, string title, Action<StringBuilder> fill)
        {
            sb.Append("-- ").Append(title).AppendLine(" --");
            try { fill(sb); }
            catch (Exception ex) { sb.AppendLine($"({title} unavailable: {ex.GetType().Name}: {ex.Message})"); }
        }
    }
}
