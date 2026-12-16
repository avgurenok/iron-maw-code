using UnityEngine;

namespace Avgurenok.API
{
    /// <summary>
    /// Draws the game's custom on-screen cursor image in place of the OS hardware cursor.
    /// Show()/Hide() are called exclusively by InputManager, at the exact same moments it
    /// used to flip Cursor.visible directly (SetActionMapToPlayer/UI/Blocked) — every other
    /// call site in the project (HelloCommand, PauseMenu, PlayerController, LocalPlayerCanvas,
    /// GameStartFlowCoordinator, ...) goes through those three InputManager methods already,
    /// so cursor visibility tracks action-map state 1:1 without needing to touch any of them.
    /// </summary>
    public interface ICustomCursorService : IService
    {
        bool IsVisible { get; }

        void Show();
        void Hide();

        /// <summary>
        /// Swaps the cursor image and its pivot at runtime. Pivot uses RectTransform.pivot's
        /// normalized (0-1) convention: (0,1) = top-left corner of the image tracks the mouse,
        /// (0.5,0.5) = center, (0,0) = bottom-left, etc.
        /// </summary>
        void SetCursor(Sprite sprite, Vector2 pivot);

        /// <summary>Restores the sprite/pivot from the default CursorSkinSO.</summary>
        void ResetToDefaultCursor();

        /// <summary>
        /// Color of the default skin's tint layer (the hand cursor's coat sleeve); kept across
        /// SetCursor/ResetToDefaultCursor. ContributorCardUI pushes the coat on the Worker Profile
        /// photo, wardrobe try-ons included.
        /// </summary>
        void SetTintColor(Color32 color);
    }
}
