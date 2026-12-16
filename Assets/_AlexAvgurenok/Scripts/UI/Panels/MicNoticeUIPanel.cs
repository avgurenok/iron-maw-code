using Unity.Scripting.LifecycleManagement;
using Avgurenok.API;
using UnityEngine;
using UnityEngine.UI;

namespace Avgurenok.UI
{
    /// <summary>
    /// Info-only slip: voice chat uses the microphone, and the browser (not the game) owns the device choice
    /// and the permission prompt. Once per launch; the host opens it under the reports notice, so it shows
    /// right after that one is answered.
    /// </summary>
    public partial class MicNoticeUIPanel : UIPanel
    {
        [AutoStaticsCleanup]
        private static bool s_acknowledged;

        [SerializeField, RequiredValue] private Button _okButton;

        public static bool ShouldShowThisLaunch => !s_acknowledged && !DevLaunchSettingsSO.NoMicNoticeActive;

        protected override void OnInitialize() => _okButton.onClick.AddListener(Acknowledge);

        private void OnDestroy()
        {
            if (_okButton != null) _okButton.onClick.RemoveAllListeners();
        }

        private void Acknowledge()
        {
            s_acknowledged = true;
            RequestClose();
        }
    }
}
