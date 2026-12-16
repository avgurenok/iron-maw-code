using System;
using UnityEngine;

namespace Avgurenok.API
{
    public interface IRenderResolutionReadService : IService
    {
        bool IsActive { get; }
        // A registered camera asked for the low-res target at the last apply (false in the paper main menu).
        bool WantsPixelated { get; }
        Vector2Int CurrentRenderSize { get; }
        Vector2Int CurrentPresentSize { get; }
        RenderTexture CurrentTarget { get; }
        event Action<Vector2Int> OnRenderResolutionChanged;

        // Screen point -> point inside the RenderTexture; needed for ScreenPointToRay while the RT is active.
        Vector2 ScreenToRenderPoint(Vector2 screenPoint);
    }
}