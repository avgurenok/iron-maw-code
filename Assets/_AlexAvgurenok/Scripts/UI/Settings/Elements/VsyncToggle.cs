using Avgurenok.API;
using UnityEngine;
using UnityEngine.UI;

namespace Avgurenok.UI
{
    [RequireComponent(typeof(Toggle))]
    public class VsyncToggle : SettingsUIElementBase
    {
        public Toggle Toggle { get; private set; }

        protected override void OnInitialize()
        {
            Toggle = GetComponent<Toggle>();
            Toggle.onValueChanged.AddListener(_ => RaiseUserChanged());
        }

        protected override void OnSetValue(SettingsData settings) => Toggle.isOn = settings.VSync;

        protected override void OnWriteValue(ref SettingsData settings) => settings.VSync = Toggle.isOn;

        private void OnDestroy()
        {
            if (Toggle != null) Toggle.onValueChanged.RemoveAllListeners();
        }
    }
}