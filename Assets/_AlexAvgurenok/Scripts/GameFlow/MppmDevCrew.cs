using System;
using System.IO;
using UnityEngine;

namespace Avgurenok.GameFlow
{
    /// <summary>
    /// Editor-only Immediate Start for Multiplayer Play Mode: the main editor hosts an online crew and the clones join it.
    /// Instances talk through files in the OS temp folder: each clone announces itself, the host publishes its lobby code.
    /// Entries are stamped with UTC ticks and expire, so files left by an earlier session are ignored.
    /// Builds and non-MPPM editors: IsClone is false and the host finds no announcements.
    /// </summary>
    internal static class MppmDevCrew
    {
        private static readonly TimeSpan Freshness = TimeSpan.FromSeconds(45);

        private static string Folder => Path.Combine(Path.GetTempPath(), "IronMawDev", "mppm");
        private static string CodeFile => Path.Combine(Folder, "lobby_code.txt");

        /// <summary>True in an MPPM additional editor (Player 2..4).</summary>
        public static bool IsClone
        {
            get
            {
#if UNITY_EDITOR
                return !Unity.Multiplayer.PlayMode.CurrentPlayer.IsMainEditor;
#else
                return false;
#endif
            }
        }

        /// <summary>Clone: tells the host one more crew member is coming.</summary>
        public static void Announce()
        {
#if UNITY_EDITOR
            TryWrite(Path.Combine(Folder, $"clone_{System.Diagnostics.Process.GetCurrentProcess().Id}.txt"), string.Empty);
#endif
        }

        /// <summary>
        /// Published instead of a lobby code: the host runs an offline (loopback) crew, clones join 127.0.0.1. Carries the
        /// world seed, which a Relay joiner reads from the lobby data (Keys.WorldSeed); without it the clone built its own
        /// route (paths 430 m apart).
        /// </summary>
        private const string LoopbackPrefix = "loopback:";

        public static string LoopbackCode(ulong seed) => LoopbackPrefix + Avgurenok.API.SeedGenerator.Format(seed);

        public static bool TryParseLoopbackCode(string code, out ulong seed)
        {
            seed = 0;
            return code != null && code.StartsWith(LoopbackPrefix, StringComparison.Ordinal)
                && Avgurenok.API.SeedGenerator.TryParse(code.Substring(LoopbackPrefix.Length), out seed);
        }

        /// <summary>Clone: its stable id in a loopback crew (the announce file's process id; the host pre-registers it).</summary>
        public static string OwnPlayerId() => $"mppm_{System.Diagnostics.Process.GetCurrentProcess().Id}";

        /// <summary>Host: clones announced within the freshness window.</summary>
        public static int FreshCloneCount() => CountClones(Freshness, null);

        /// <summary>
        /// Host: clone editors that are open right now (announce file whose process id is a live Unity editor), so an
        /// offline host knows to wait for their announcements. 0 = no MPPM clones: start at once.
        /// </summary>
        public static int LiveCloneCount()
        {
#if UNITY_EDITOR
            int count = 0;
            try
            {
                if (!Directory.Exists(Folder)) return 0;
                foreach (string file in Directory.GetFiles(Folder, "clone_*.txt"))
                {
                    if (!int.TryParse(Path.GetFileNameWithoutExtension(file).Substring("clone_".Length), out int pid)) continue;
                    try
                    {
                        using var process = System.Diagnostics.Process.GetProcessById(pid);
                        if (!process.HasExited && process.ProcessName.StartsWith("Unity", StringComparison.OrdinalIgnoreCase)) count++;
                    }
                    catch (ArgumentException)
                    {
                        // No such process: a clone editor closed since; its file is stale.
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.LogException(new IOException($"[MPPM] checking clone processes in {Folder} failed", ex));
            }
            return count;
#else
            return 0;
#endif
        }

#if UNITY_EDITOR
        // A clone editor announces itself on every domain load too (playtest.sh recompiles first), so even its first Play
        // after opening is expected by the host, whose own Play may start before the clone's.
        [UnityEditor.InitializeOnLoadMethod]
        private static void AnnounceOnEditorLoad()
        {
            if (IsClone) Announce();
        }
#endif

        /// <summary>Host: player ids of the freshly announced clones (see OwnPlayerId).</summary>
        public static void FreshClonePlayerIds(System.Collections.Generic.List<string> into)
        {
            into.Clear();
            CountClones(Freshness, into);
        }

        private static int CountClones(TimeSpan window, System.Collections.Generic.List<string> ids)
        {
#if UNITY_EDITOR
            int count = 0;
            try
            {
                if (!Directory.Exists(Folder)) return 0;
                foreach (string file in Directory.GetFiles(Folder, "clone_*.txt"))
                {
                    if (DateTime.UtcNow - File.GetLastWriteTimeUtc(file) >= window) continue;
                    count++;
                    ids?.Add("mppm_" + Path.GetFileNameWithoutExtension(file).Substring("clone_".Length));
                }
            }
            catch (Exception ex)
            {
                Debug.LogException(new IOException($"[MPPM] reading clone announcements in {Folder} failed", ex));
            }
            return count;
#else
            return 0;
#endif
        }

        /// <summary>Host: publishes the crew code for the clones.</summary>
        public static void PublishCode(string code)
        {
#if UNITY_EDITOR
            TryWrite(CodeFile, $"{DateTime.UtcNow.Ticks} {code}");
#endif
        }

        /// <summary>Host: drops the last session's code before it opens a new crew.</summary>
        public static void ClearCode()
        {
#if UNITY_EDITOR
            try
            {
                if (File.Exists(CodeFile)) File.Delete(CodeFile);
            }
            catch (Exception ex)
            {
                Debug.LogException(new IOException($"[MPPM] deleting {CodeFile} failed", ex));
            }
#endif
        }

        /// <summary>Clone: the host's code when it was published after notBeforeUtc and within the freshness window.</summary>
        public static bool TryReadCode(DateTime notBeforeUtc, out string code)
        {
            code = null;
#if UNITY_EDITOR
            try
            {
                if (!File.Exists(CodeFile)) return false;
                string[] parts = File.ReadAllText(CodeFile).Trim().Split(' ');
                if (parts.Length != 2 || !long.TryParse(parts[0], out long ticks)) return false;
                var published = new DateTime(ticks, DateTimeKind.Utc);
                if (published < notBeforeUtc || !IsFresh(published)) return false;
                code = parts[1];
                return code.Length > 0;
            }
            catch (IOException)
            {
                return false; // The host is writing it right now: the caller polls again.
            }
#else
            return false;
#endif
        }

        private static bool IsFresh(DateTime utc) => DateTime.UtcNow - utc < Freshness;

        private static void TryWrite(string path, string text)
        {
            try
            {
                Directory.CreateDirectory(Folder);
                File.WriteAllText(path, text);
            }
            catch (Exception ex)
            {
                Debug.LogException(new IOException($"[MPPM] writing {path} failed", ex));
            }
        }
    }
}
