using UnityEngine;
#if UNITY_WEBGL && !UNITY_EDITOR
using System.Runtime.InteropServices;
#endif

namespace Avgurenok.Core
{
    /// <summary>
    /// 🌐 Web only. Stops a hidden browser tab from killing the network session. Without it the
    /// browser pauses Unity's frame loop, Unity Transport stops sending keep-alives, and after
    /// DisconnectTimeoutMS everyone disconnects. Most painful when the host alt-tabs.
    /// The mechanism is in Plugins/WebGL/IronMawWebBackgroundTicking.jslib. In a hidden tab the game runs at
    /// about 1 FPS (browser throttling): the connection stays alive, but the host's simulation
    /// visibly stutters for the other players. That's a platform limitation, not a bug.
    /// Does nothing on other platforms.
    /// </summary>
    internal static class WebBackgroundTicking
    {
        // Browsers clamp this to ≥1000 ms in hidden tabs anyway; we request the minimum.
        private const int HIDDEN_TAB_INTERVAL_MS = 16;

#if UNITY_WEBGL && !UNITY_EDITOR
        [DllImport("__Internal")]
        private static extern void IronMaw_InstallBackgroundTicking(int hiddenIntervalMs);

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Install()
        {
            IronMaw_InstallBackgroundTicking(HIDDEN_TAB_INTERVAL_MS);
        }
#endif
    }
}
