using System;
using System.Collections.Generic;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Local cosmetic: every living player breathes a small pale puff every few seconds (hard frost), through the same
    /// SmokePuffSystem as cigarette smoke (Settings/Smoke/SmokePuff_Breath.asset). One system per player so each
    /// simulates in the car it rides. The local player's breath leaves a little ahead of the camera, like the exhale.
    /// </summary>
    public sealed class BreathVapor : IDisposable
    {
        private sealed class Breather
        {
            public SmokePuffSystem System;
            public float Next;
        }

        private readonly SmokePuffProfileSO _profile;
        private readonly Vector2 _interval;
        private readonly Dictionary<PlayerComponentsContainer, Breather> _breathers = new();
        private readonly List<PlayerComponentsContainer> _gone = new();

        public int Count => _breathers.Count;

        public BreathVapor(SmokePuffProfileSO profile, Vector2 interval)
        {
            _profile = profile;
            _interval = interval;
        }

        public void Tick(IReadOnlyList<PlayerComponentsContainer> players)
        {
            if (_profile == null) return;
            float now = Time.time;
            for (int i = 0; i < players.Count; i++)
            {
                PlayerComponentsContainer p = players[i];
                if (p == null || !p.IsSpawned) continue;
                if (!_breathers.TryGetValue(p, out Breather b))
                {
                    b = new Breather
                    {
                        System = new SmokePuffSystem(_profile, $"Breath {p.OwnerClientId}"),
                        Next = now + UnityEngine.Random.Range(0f, _interval.y), // out of step with each other
                    };
                    _breathers[p] = b;
                }
                if (now < b.Next) continue;
                b.Next = now + UnityEngine.Random.Range(_interval.x, _interval.y);
                bool dead = p.Health != null && p.Health.IsDead;
                if (dead || PlayerGhostOf(p) || !p.TryGetMouth(out Vector3 mouth, out Vector3 forward)) continue;
                b.System.SetSpace(HeldItemTrainSpace.ResolveRiddenAnchor(p));
                b.System.Exhale(mouth, (forward + Vector3.down * 0.35f).normalized);
            }

            _gone.Clear();
            foreach (PlayerComponentsContainer p in _breathers.Keys)
                if (p == null || !p.IsSpawned) _gone.Add(p);
            foreach (PlayerComponentsContainer p in _gone)
            {
                _breathers[p].System.Dispose();
                _breathers.Remove(p);
            }
        }

        private static bool PlayerGhostOf(PlayerComponentsContainer p) => p.Ghost != null && p.Ghost.IsGhost;

        public void Dispose()
        {
            foreach (Breather b in _breathers.Values) b.System.Dispose();
            _breathers.Clear();
        }
    }
}
