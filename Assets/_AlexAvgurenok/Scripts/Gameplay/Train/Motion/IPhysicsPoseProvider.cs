namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Implemented by whatever drives a TrainCarAnchor's Transform (TrainCarBody, TrainCoupling,
    /// etc.) — exposes the physics tier of that motion: un-interpolated, updated once per
    /// FixedUpdate, safe for CharacterController/Rigidbody consumers to read. Kept separate from
    /// the render tier (transform.position/rotation, smoothed, Update-driven, camera-only) —
    /// see TrainAuthority.PhysicsPathOffset's doc comment for why physics must never read a
    /// value smoothed against Time.time/Time.deltaTime.
    /// </summary>
    public interface IPhysicsPoseProvider
    {
        UnityEngine.Vector3 PhysicsPosition { get; }
        UnityEngine.Quaternion PhysicsRotation { get; }
    }
}