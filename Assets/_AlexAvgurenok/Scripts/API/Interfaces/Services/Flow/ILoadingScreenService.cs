using Cysharp.Threading.Tasks;
using System;
using System.Threading;

namespace Avgurenok.API
{
    /// <summary>
    /// Controls the full-screen loading/intro sequence shown during scene transitions.
    ///
    /// Lifecycle:
    ///   1. FadeToBlack()                  — called by consumer when transition begins
    ///   1a. OnSequenceStarted             — fires on every (re)start; re-locks intro-gated UI 🔒
    ///   2. PlayIntroSequence()            — drives quote + hold + audio reveal
    ///   3. OnGameCameraActivationAllowed  — fires once intro FX are off, screen still black 🎥
    ///   4. OnSequenceCompleted            — fires when screen is fully faded back in 🎬
    ///
    /// Return to the menu: BeginReturnToMenuAsync → caller leaves the session and loads MainMenu → EndReturnToMenuAsync.
    /// </summary>
    public interface ILoadingScreenService : IService
    {
        /// <summary>True from PlayIntroSequence() call until OnGameCameraActivationAllowed fires.</summary>
        bool IsIntroPlaying { get; }

        /// <summary>
        /// Fires once loading-screen Volume/CustomPassVolume/camera are fully torn down and the
        /// screen is still solid black. Safe point for gameplay cameras (e.g. PlayerCameraController)
        /// to activate — avoids two HDRP cameras being enabled in the same frame. 🎥
        /// </summary>
        event Action OnGameCameraActivationAllowed;

        /// <summary>
        /// Fires whenever a sequence (re)starts — FadeToBlack, PlayIntroSequence or
        /// PlayForcedDisconnectSequence. The screen is going black again, so anything that
        /// revealed itself on OnSequenceCompleted must hide again until the next completion.
        /// Without it, a second run into the game would still be judged by the FIRST run's
        /// completion flag, which never gets cleared until the new sequence actually starts. 🔒
        /// </summary>
        event Action OnSequenceStarted;

        /// <summary>Fires once the entire intro sequence finishes and the screen is clear.</summary>
        event Action OnSequenceCompleted;

        /// <summary>Instantly blacks out the screen — call before NGO scene load starts.</summary>
        void FadeToBlack(float duration = 0.5f);

        /// <summary>
        /// Drives the dispatch: audio duck → padded hold → game camera on under the screen → shader warmup → reveal.
        /// Call this after the local client has finished loading the new scene.
        /// </summary>
        void PlayIntroSequence();

        /// <summary>Fades the return screen in and ducks world audio; completes once the screen is covered.</summary>
        UniTask BeginReturnToMenuAsync(CancellationToken ct);

        /// <summary>Call after MainMenu is loaded: holds briefly while it settles, then reveals it.</summary>
        UniTask EndReturnToMenuAsync(CancellationToken ct);
    }
}