using System;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// One code-built ParticleSystem driven by a <see cref="SmokePuffProfileSO"/> (scene root, never under a viewmodel),
    /// emission off: callers Emit a stream or an exhale. Simulates in a ridden car's frame or in world space.
    /// Cosmetic and local. Dispose destroys it.
    /// </summary>
    public sealed class SmokePuffSystem : IDisposable
    {
        private readonly SmokePuffProfileSO _profile;
        private ParticleSystem _system;
        private Transform _space;

        public SmokePuffProfileSO Profile => _profile;
        public bool IsAlive => _system != null;

        public SmokePuffSystem(SmokePuffProfileSO profile, string name)
        {
            _profile = profile;
            if (profile == null)
            {
                Debug.LogError($"[{nameof(SmokePuffSystem)}] {name}: no SmokePuffProfileSO, no smoke.");
                return;
            }
            _system = Build(profile, name);
        }

        public void Dispose()
        {
            if (_system != null) Object.Destroy(_system.gameObject);
            _system = null;
        }

        /// <summary>Simulation frame: the ridden car's anchor, or null for world space.</summary>
        public void SetSpace(Transform space)
        {
            if (_system == null || space == _space) return;
            _space = space;
            ParticleSystem.MainModule main = _system.main;
            if (space != null)
            {
                main.simulationSpace = ParticleSystemSimulationSpace.Custom;
                main.customSimulationSpace = space;
            }
            else main.simulationSpace = ParticleSystemSimulationSpace.World;
        }

        /// <summary>
        /// Call once per frame from the owner's update. Unity applies LimitVelocity dampen per FRAME, so the profile's
        /// value is defined at 60 fps and rescaled to this frame's delta: same rise and exhale reach at 30 fps (WebGL).
        /// </summary>
        public void Tick(float deltaTime)
        {
            if (_system == null || _profile.RiseSpeed.x <= 0f || deltaTime <= 0f) return;
            ParticleSystem.LimitVelocityOverLifetimeModule limit = _system.limitVelocityOverLifetime;
            limit.dampen = 1f - Mathf.Pow(1f - _profile.Dampen, Mathf.Min(deltaTime, 0.1f) * 60f);
        }

        /// <summary>One rising stream particle at <paramref name="worldPosition"/>; <paramref name="sourceVelocity"/> = how the
        /// source itself moves (world m/s), scaled by the profile's inherit share.</summary>
        public void Stream(Vector3 worldPosition, Vector3 sourceVelocity = default)
        {
            if (_system == null) return;
            Vector3 kick = Vector3.up * UnityEngine.Random.Range(_profile.StreamKick.x, _profile.StreamKick.y) + UnityEngine.Random.insideUnitSphere * _profile.StreamJitter;
            Emit(worldPosition, kick + Inherited(sourceVelocity), UnityEngine.Random.Range(_profile.StreamLifetime.x, _profile.StreamLifetime.y), 1f);
        }

        private Vector3 Inherited(Vector3 sourceVelocity) =>
            Vector3.ClampMagnitude(sourceVelocity * _profile.InheritVelocity, _profile.MaxInheritSpeed);

        /// <summary>A breath out of the mouth along <paramref name="direction"/> (world): a fast cone that fills the air.</summary>
        public void Exhale(Vector3 position, Vector3 direction, float countScale = 1f, Vector3 sourceVelocity = default)
        {
            if (_system == null || direction.sqrMagnitude < 1e-6f) return;
            direction.Normalize();
            Vector3 side = Vector3.Cross(direction, Vector3.up);
            if (side.sqrMagnitude < 1e-6f) side = Vector3.right;
            side.Normalize();
            int count = Mathf.RoundToInt(_profile.ExhaleCount * Mathf.Max(0f, countScale));
            Vector3 inherited = Inherited(sourceVelocity);
            for (int i = 0; i < count; i++)
            {
                // Denser in the middle: squared random angle.
                float off = _profile.ExhaleSpread * UnityEngine.Random.value * UnityEngine.Random.value * 1.6f;
                Vector3 dir = Quaternion.AngleAxis(UnityEngine.Random.Range(0f, 360f), direction) * Quaternion.AngleAxis(off, side) * direction;
                Vector3 jitter = UnityEngine.Random.insideUnitSphere * 0.015f;
                Emit(position + jitter, dir * UnityEngine.Random.Range(_profile.ExhaleSpeed.x, _profile.ExhaleSpeed.y) + inherited,
                    UnityEngine.Random.Range(_profile.ExhaleLifetime.x, _profile.ExhaleLifetime.y), _profile.ExhaleSizeScale);
            }
        }

        public void Emit(Vector3 worldPosition, Vector3 worldVelocity, float lifetime, float sizeScale)
        {
            if (_system == null) return;
            var p = new ParticleSystem.EmitParams
            {
                applyShapeToPosition = false,
                position = _space != null ? _space.InverseTransformPoint(worldPosition) : worldPosition,
                velocity = _space != null ? _space.InverseTransformDirection(worldVelocity) : worldVelocity,
                startLifetime = lifetime,
                startSize = UnityEngine.Random.Range(_profile.Size.x, _profile.Size.y) * sizeScale,
                startColor = Color.Lerp(_profile.ColorA, _profile.ColorB, UnityEngine.Random.value),
            };
            _system.Emit(p, 1);
        }

        private static ParticleSystem Build(SmokePuffProfileSO profile, string name)
        {
            var go = new GameObject($"SmokePuff ({name})");
            var system = go.AddComponent<ParticleSystem>();
            system.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

            ParticleSystem.MainModule main = system.main;
            main.playOnAwake = false;
            main.loop = true; // no emission; plays forever so Emit is always simulated
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.maxParticles = profile.MaxParticles;
            main.gravityModifier = profile.Buoyancy;

            ParticleSystem.EmissionModule emission = system.emission;
            emission.enabled = false;
            ParticleSystem.ShapeModule shape = system.shape;
            shape.enabled = false;

            ParticleSystem.LimitVelocityOverLifetimeModule limit = system.limitVelocityOverLifetime;
            limit.enabled = true;
            limit.multiplyDragByParticleSize = false;
            limit.multiplyDragByParticleVelocity = false;
            if (profile.RiseSpeed.x > 0f)
            {
                // Speed cap over life + dampen: buoyancy climbs to the cap (the column's rise speed, slowing as it
                // cools), anything faster (exhale, inherited hand motion) bleeds back down to it, and nothing stops dead.
                float end = Mathf.Max(0f, profile.RiseSpeed.y) / profile.RiseSpeed.x;
                limit.limit = new ParticleSystem.MinMaxCurve(profile.RiseSpeed.x,
                    new AnimationCurve(new Keyframe(0f, 1f), new Keyframe(0.3f, Mathf.Lerp(1f, end, 0.55f)), new Keyframe(1f, end)));
                limit.dampen = profile.Dampen;
                limit.drag = 0f;
            }
            else
            {
                // Legacy: Unity's drag is a constant deceleration, so it beats buoyancy and parks the smoke.
                limit.limit = 1000f;
                limit.dampen = 0f;
                limit.drag = profile.Drag;
            }

            // Curl grows with age: fresh smoke is a thread, old smoke wanders.
            ParticleSystem.NoiseModule noise = system.noise;
            noise.enabled = true;
            noise.strength = new ParticleSystem.MinMaxCurve(profile.CurlStrength, AnimationCurve.Linear(0f, 0.2f, 1f, 1f));
            noise.frequency = profile.CurlFrequency;
            noise.scrollSpeed = 0.25f;
            noise.damping = false;
            noise.quality = ParticleSystemNoiseQuality.Low;

            ParticleSystem.SizeOverLifetimeModule size = system.sizeOverLifetime;
            size.enabled = true;
            var growth = new AnimationCurve(new Keyframe(0f, 1f), new Keyframe(0.35f, 0.55f * profile.Grow), new Keyframe(1f, profile.Grow));
            size.size = new ParticleSystem.MinMaxCurve(1f, growth);

            ParticleSystem.ColorOverLifetimeModule color = system.colorOverLifetime;
            color.enabled = true;
            var fade = new Gradient();
            fade.SetKeys(
                new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                new[]
                {
                    new GradientAlphaKey(0f, 0f), new GradientAlphaKey(1f, 0.04f), new GradientAlphaKey(0.75f, 0.3f),
                    new GradientAlphaKey(0.35f, 0.7f), new GradientAlphaKey(0f, 1f),
                });
            color.color = fade;

            var psr = go.GetComponent<ParticleSystemRenderer>();
            psr.sharedMaterial = profile.Material;
            psr.renderMode = ParticleSystemRenderMode.Billboard;
            psr.minParticleSize = profile.ScreenPixels.x / profile.RetroLines;
            psr.maxParticleSize = profile.ScreenPixels.y / profile.RetroLines;
            psr.shadowCastingMode = ShadowCastingMode.Off;
            psr.receiveShadows = false;

            system.Play();
            return system;
        }
    }
}
