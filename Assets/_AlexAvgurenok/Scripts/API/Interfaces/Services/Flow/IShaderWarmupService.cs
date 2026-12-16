namespace Avgurenok.API
{
    /// <summary>
    /// Web shader warmup (first-draw compile freezes). Light variants trickle in while the menu is idle; the loading
    /// screen calls <see cref="BeginAggressive"/> at dispatch and keeps the view up until <see cref="IsComplete"/>.
    /// Off (IsComplete = true) outside WebGL: the collections are WebGL-only.
    /// </summary>
    public interface IShaderWarmupService : IService
    {
        /// <summary>True when every variant is warmed, or when warmup does not apply on this platform.</summary>
        bool IsComplete { get; }

        /// <summary>0..1 over all variants (1 when not applicable).</summary>
        float Progress { get; }

        /// <summary>Warms everything left, a frame budget at a time (yields every frame). Idempotent.</summary>
        void BeginAggressive();
    }
}
