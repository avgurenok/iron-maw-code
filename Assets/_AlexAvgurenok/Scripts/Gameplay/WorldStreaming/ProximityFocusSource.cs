using Avgurenok.API;
using System;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Keeps the world real around this object even with no player nearby: train cars (bogies
    /// raycast the rail every FixedUpdate and would fall through without it), Trail Hunter, and
    /// any scripted object that moves away from players. Registered through
    /// WorldItemActivationDirector, so it affects both dormant items and collider gates.
    ///
    /// Each point keeps a chunk of the world enabled, so use sparingly. Subscribes rather than
    /// looking up once because the network may spawn this before or after the scene director.
    /// </summary>
    [DisallowMultipleComponent]
    public class ProximityFocusSource : MonoBehaviour
    {
        [Tooltip("Point to register. Empty = this transform.")]
        [SerializeField] private Transform _point;

        private WorldItemActivationDirector _director;
        private IDisposable _subscription;
        private Transform Point => _point != null ? _point : transform;

        private readonly Lazy<IRuntimeRegistry> _runtimeRegistry =
            new(() => ServiceLocator.Resolve<IRuntimeRegistry>());

        private void OnEnable()
        {
            _subscription = _runtimeRegistry.Value.Subscribe<WorldItemActivationDirector>(
                onAdd: director =>
                {
                    _director = director;
                    _director?.RegisterFocus(Point);
                },
                onRemove: director =>
                {
                    if (_director != director) return;
                    _director?.UnregisterFocus(Point);
                    _director = null;
                });
        }

        private void OnDisable()
        {
            _director?.UnregisterFocus(Point);
            _director = null;

            _subscription?.Dispose();
            _subscription = null;
        }
    }
}
