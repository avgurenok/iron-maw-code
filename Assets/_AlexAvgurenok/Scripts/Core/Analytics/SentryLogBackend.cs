namespace Avgurenok.Core
{
    /// <summary>
    /// Error reports and the console log uploaded to Sentry. Web only: the browser SDK lives in
    /// IronMawLogExport.jslib, which waits for the first consent before it even loads (startup lines are
    /// held until then) and honours the switch for every later upload. Desktop and Editor upload nothing.
    /// </summary>
    internal sealed class SentryLogBackend : IAnalyticsBackend
    {
        private bool _enabled;

        public string Name => "Sentry";
        public bool IsRunning => _enabled && LogExporter.UploadSupported;

        public void SetEnabled(bool enabled)
        {
            _enabled = enabled;
            LogExporter.SetUploadConsent(enabled);
        }
    }
}
