using Avgurenok.API;
using UnityEngine;

namespace Avgurenok.UI
{
    /// <summary>
    /// Removes a menu line that means nothing in the web player: the browser owns the window (size, fullscreen)
    /// and frame pacing, and a tab can't be closed from inside.
    /// </summary>
    public class HideInBrowser : MonoBehaviour
    {
        private void Awake()
        {
            if (DisplayResolutionValidator.BrowserOwnsWindow) gameObject.SetActive(false);
        }
    }
}
