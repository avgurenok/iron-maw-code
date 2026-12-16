using Unity.Scripting.LifecycleManagement;
using Avgurenok.Boot;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// Guard that forces the game to start from Persistent. Placed in every non-persistent scene.
/// In the editor PlayFromPersistent usually sets playModeStartScene; this is the runtime safety net when that is off.
/// </summary>
[DefaultExecutionOrder(-5000)]
public class PersistentSceneChecker : MonoBehaviour
{
    [NoAutoStaticsCleanup]
    private static bool _redirecting;

    [NoAutoStaticsCleanup]
    private static GameObject _bridgeListener;

    private void Awake()
    {
        if (Bootstrapper.IsBootstrapped) return;

        // Several guarded scenes may arrive in one load; reload only once.
        if (!_redirecting)
        {
            _redirecting = true;
            Debug.Log($"[{nameof(PersistentSceneChecker)}] Not bootstrapped — reloading from Persistent (Single).");

            // Single, not Additive: Additive left the start scene loaded beside the ones Bootstrapper loads,
            // so MainMenu got loaded twice and Game leaked forever (SceneFlowService does not know about it).
            SceneManager.LoadScene(Avgurenok.API.ScenesKeys.Persistent, LoadSceneMode.Single);

            // The deactivated roots below take this scene's listener with them, and Persistent only arrives
            // next frame: a stand-in listener bridges the gap (no "no audio listeners" warning).
            _bridgeListener = new GameObject("[PersistentBridgeListener]");
            _bridgeListener.AddComponent<AudioListener>();
            DontDestroyOnLoad(_bridgeListener);
            SceneManager.sceneLoaded += ResetRedirectFlag;
        }

        // Deactivate this scene so objects ordered after the guard (-5000) get no Awake/OnEnable
        // and cannot touch ServiceLocator before Bootstrapper fills it.
        foreach (GameObject root in gameObject.scene.GetRootGameObjects())
            root.SetActive(false);
    }

    private static void ResetRedirectFlag(Scene scene, LoadSceneMode mode)
    {
        if (scene.name != Avgurenok.API.ScenesKeys.Persistent) return;
        SceneManager.sceneLoaded -= ResetRedirectFlag;

        // Immediate: Persistent's own listener is already live, two at once would warn.
        if (_bridgeListener != null) DestroyImmediate(_bridgeListener);
        _bridgeListener = null;
        _redirecting = false;
    }

#if UNITY_EDITOR
    // Domain reload may be disabled; the static flag must not survive Stop/Play.
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        _redirecting = false;
        _bridgeListener = null;
    }
#endif
}
