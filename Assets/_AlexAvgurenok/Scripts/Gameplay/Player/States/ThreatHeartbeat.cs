namespace Avgurenok.Gameplay
{
    /// <summary>
    /// One racing heart for all monster threats against the local player (MAX of sources). Drives the heartbeat audio
    /// (VoidDreadDirector), its vignette (VoidDreadCameraFX) and the HUD heart BPM. Add new threat sources here.
    /// </summary>
    public static class ThreatHeartbeat
    {
        public static float Intensity => UnityEngine.Mathf.Max(OwlThreat.Intensity, HunterThreat.Intensity);
    }
}
