using Avgurenok.API;
using System;
using System.Collections.Generic;
using UnityEngine;
#if UNITY_EDITOR
using UnityEditor;
#endif

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Editor-only visualization of everything TrainProximityService actually believes: where the
    /// consist begins and ends, where each tier threshold physically sits in the world, and where
    /// every tracked player is relative to both.
    ///
    /// Exists because distance tiers are unbalanceable from the inspector — "60 meters" means
    /// nothing until you see it against the treeline and the buildings. Every threshold here is
    /// read from the SAME config and computed through the SAME TrainDistanceSampler the runtime
    /// uses, so what you see is the system's own opinion, not a second implementation that can
    /// silently disagree with it.
    ///
    /// Drop on the same GameObject as TrainProximityService. Play mode only — outside it the
    /// TrainPath has no baked samples and every GetPosition throws, once per editor redraw.
    /// Drawing is compiled out of builds; the registry subscription stays so the component is
    /// harmless if left in a scene.
    /// </summary>
    public class TrainProximityGizmos : MonoBehaviour
    {
        [Header("Config")]
        [Tooltip("Same asset as TrainProximityService, otherwise you'll be looking at someone else's thresholds.")]
        [SerializeField, RequiredValue] private TrainProximityConfig _config;

        [Header("Toggles")]
        // CS0414: gizmo toggles are read only in the Editor-only draw code.
        #pragma warning disable CS0414
        [SerializeField] private bool _drawBody = true;
        [SerializeField] private bool _drawTiers = true;
        [SerializeField] private bool _drawHysteresis = true;
        [SerializeField] private bool _drawPlayers = true;
        [SerializeField] private bool _drawLabels = true;
        #pragma warning restore CS0414

        [Header("Tier Corridors")]
        [Tooltip("Color per tier, in ascending severity. Index 0 = first tier (Warning). " +
                 "Tiers beyond the color count are drawn magenta.")]
        [SerializeField]
        private Color[] _tierColors =
        {
            new(1f, 0.85f, 0.2f, 0.75f),
            new(1f, 0.45f, 0.1f, 0.75f),
            new(1f, 0.15f, 0.15f, 0.85f),
        };

        [Header("Body")]
        [SerializeField] private Color _bodyColor = new(0.4f, 1f, 0.6f, 1f);
        [SerializeField] private Color _rearColor = new(0.3f, 0.6f, 1f, 1f);
        [SerializeField] private Color _frontColor = new(1f, 0.3f, 0.3f, 1f);
        [SerializeField] private Color _anchorColor = new(1f, 1f, 0.2f, 1f);
        // CS0414: read only in the Editor-only draw code.
        #pragma warning disable CS0414
        [SerializeField, Min(0.2f)] private float _endMarkerSize = 2f;
        #pragma warning restore CS0414

        private readonly List<PlayerTrainProximity> _trackedPlayers = new();
        private readonly Lazy<IRuntimeRegistry> _registry =
            new(() => ServiceLocator.Resolve<IRuntimeRegistry>());

        private TrainAuthority _trainAuthority;
        private IDisposable _trainSubscription;
        private IDisposable _playerSubscription;
        private Vector3[] _bodySamples = Array.Empty<Vector3>();

        private void OnEnable()
        {
            _trainSubscription = _registry.Value.Slot<TrainAuthority>().Bind(train => { _trainAuthority = train; return () => _trainAuthority = null; });

            _playerSubscription = _registry.Value.Subscribe<PlayerTrainProximity>(
                onAdd: player => _trackedPlayers.Add(player),
                onRemove: player => _trackedPlayers.Remove(player));
        }

        private void OnDisable()
        {
            _trainSubscription?.Dispose();
            _playerSubscription?.Dispose();
            _trackedPlayers.Clear();
        }

#if UNITY_EDITOR

        private void OnDrawGizmos()
        {
            // Play mode only: outside it TrainPath isn't baked and every GetPosition throws on each editor redraw.
            if (!Application.isPlaying) return;
            if (_config == null || _trainAuthority == null) return;

            int sampleCount = SampleBody(_trainAuthority);
            if (sampleCount < 2) return;

            if (_drawTiers) DrawTierCorridors(sampleCount);
            if (_drawBody) DrawBody(_trainAuthority, sampleCount);
            if (_drawPlayers) DrawPlayers(sampleCount);
        }

        private int SampleBody(TrainAuthority train)
        {
            int desired = Mathf.Max(2, _config.TrainBodySampleCount);
            if (_bodySamples.Length != desired) _bodySamples = new Vector3[desired];

            return TrainDistanceSampler.SampleBody(
                train, _config.TrainBodyLengthMeters, _config.OffsetAnchorAlongBody, _bodySamples);
        }

        private void DrawBody(TrainAuthority train, int sampleCount)
        {
            Gizmos.color = _bodyColor;
            for (int i = 1; i < sampleCount; i++) Gizmos.DrawLine(_bodySamples[i - 1], _bodySamples[i]);

            Vector3 rear = _bodySamples[0];
            Vector3 front = _bodySamples[sampleCount - 1];
            Vector3 anchor = train.Path != null
                ? train.Path.GetPosition(Mathf.Max(0f, train.CurrentPathOffset))
                : train.transform.position;

            Gizmos.color = _rearColor;
            Gizmos.DrawWireCube(rear, Vector3.one * _endMarkerSize);
            Gizmos.color = _frontColor;
            Gizmos.DrawWireCube(front, Vector3.one * _endMarkerSize);
            Gizmos.color = _anchorColor;
            Gizmos.DrawWireSphere(anchor, _endMarkerSize * 0.4f);

            if (!_drawLabels) return;
            DrawLabel(rear, "REAR", _rearColor);
            DrawLabel(front, "FRONT", _frontColor);
            DrawLabel(anchor, $"ANCHOR {_config.OffsetAnchorAlongBody:0.00}\noffset {train.CurrentPathOffset:0.0} m", _anchorColor);
        }

        private void DrawTierCorridors(int sampleCount)
        {
            var tiers = _config.Tiers;
            for (int t = 0; t < tiers.Count; t++)
            {
                Color color = t < _tierColors.Length ? _tierColors[t] : Color.magenta;
                DrawCorridor(sampleCount, tiers[t].MinDistance, color);

                if (_drawHysteresis && _config.DowngradeHysteresisMeters > 0f)
                {
                    Color faded = new(color.r, color.g, color.b, color.a * 0.3f);
                    DrawCorridor(sampleCount, tiers[t].MinDistance - _config.DowngradeHysteresisMeters, faded, ringsOnly: false, sidesOnly: true);
                }

                if (_drawLabels)
                    DrawLabel(_bodySamples[sampleCount / 2] + Vector3.right * tiers[t].MinDistance,
                        $"{t + 1}: {tiers[t].Name}\n{tiers[t].MinDistance:0} m", color);
            }
        }

        /// <summary>
        /// A corridor, not a ring: the threshold is measured from the nearest body point and costs differ
        /// ahead and behind, giving a stretched flat-ended shape — exactly what the player feels.
        /// </summary>
        private void DrawCorridor(int sampleCount, float radius, Color color, bool ringsOnly = false, bool sidesOnly = false)
        {
            if (radius <= 0.01f) return;
            Gizmos.color = color;

            float aheadExtent = radius * _config.AheadAllowanceMultiplier;
            float behindExtent = radius * _config.BehindAllowanceMultiplier;

            Vector3 rear = _bodySamples[0];
            Vector3 front = _bodySamples[sampleCount - 1];
            Vector3 rearForward = (_bodySamples[1] - rear).normalized;
            Vector3 frontForward = (front - _bodySamples[sampleCount - 2]).normalized;

            Vector3 rearCap = rear - rearForward * behindExtent;
            Vector3 frontCap = front + frontForward * aheadExtent;

            if (!sidesOnly)
            {
                DrawCap(rearCap, rearForward, radius);
                DrawCap(frontCap, frontForward, radius);
            }

            if (ringsOnly) return;

            DrawSide(sampleCount, radius, rearCap, rearForward, frontCap, frontForward, 1f);
            DrawSide(sampleCount, radius, rearCap, rearForward, frontCap, frontForward, -1f);
        }

        private void DrawCap(Vector3 center, Vector3 forward, float radius)
        {
            Vector3 side = Vector3.Cross(Vector3.up, forward) * radius;
            Gizmos.DrawLine(center + side, center - side);
        }

        private void DrawSide(int sampleCount, float radius, Vector3 rearCap, Vector3 rearForward,
                              Vector3 frontCap, Vector3 frontForward, float sign)
        {
            Vector3 previous = rearCap + Vector3.Cross(Vector3.up, rearForward) * (radius * sign);

            for (int i = 0; i < sampleCount; i++)
            {
                Vector3 forward = i == 0
                    ? rearForward
                    : (_bodySamples[i] - _bodySamples[i - 1]).normalized;

                Vector3 current = _bodySamples[i] + Vector3.Cross(Vector3.up, forward) * (radius * sign);
                Gizmos.DrawLine(previous, current);
                previous = current;
            }

            Gizmos.DrawLine(previous, frontCap + Vector3.Cross(Vector3.up, frontForward) * (radius * sign));
        }

        private void DrawPlayers(int sampleCount)
        {
            foreach (PlayerTrainProximity player in _trackedPlayers)
            {
                if (player == null) continue;

                Vector3 position = player.transform.position;
                Vector3 closest = TrainDistanceSampler.ClosestPointOnBody(_bodySamples, sampleCount, position);
                Color color = ResolveTierColor(player.TierIndex);

                Gizmos.color = color;
                Gizmos.DrawWireSphere(position, 0.6f);
                Gizmos.DrawLine(position, closest);

                if (!_drawLabels) continue;

                // Show axes separately: one blended number hides whether the player is scouting sideways or left behind.
                var relative = TrainDistanceSampler.Resolve(_bodySamples, sampleCount, position);
                DrawLabel(position + Vector3.up * 2.2f,
                    $"{player.name}\nT{player.TierIndex} {_config.GetTierName(player.TierIndex)}  {player.SecondsInCurrentTierOrWorse:0.0}s\n" +
                    $"net {player.DistanceMeters:0.0} m\n" +
                    $"side {relative.LateralMeters:0} / fwd {relative.AheadMeters:0} / back {relative.BehindMeters:0}\n" +
                    $"lag {player.LagState}",
                    color);
            }
        }

        private Color ResolveTierColor(int tierIndex)
        {
            if (tierIndex <= 0) return new Color(0.4f, 1f, 0.6f, 1f);
            int index = tierIndex - 1;
            return index < _tierColors.Length ? _tierColors[index] : Color.magenta;
        }

        private static void DrawLabel(Vector3 position, string text, Color color)
        {
            var style = new GUIStyle(EditorStyles.boldLabel) { normal = { textColor = color } };
            Handles.Label(position, text, style);
        }

#endif
    }
}