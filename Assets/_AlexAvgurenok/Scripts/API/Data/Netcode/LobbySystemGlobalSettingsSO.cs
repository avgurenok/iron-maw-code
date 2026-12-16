using System;
using UnityEngine;

namespace Avgurenok.API
{
    [CreateAssetMenu(fileName = "LobbySystemGlobalSettings", menuName = "Scriptable Objects/LobbySystemGlobalSettings")]
    public class LobbySystemGlobalSettingsSO : ScriptableObject
    {
        [Tooltip("Maximum number of lobbies returned when refreshing the list (Query).")]
        [SerializeField] private int _maxLobbyQueryResults = 20;
        [SerializeField] private double _minimumLobbyListRefreshCooldownSeconds = 1.0;
        [Tooltip("A host that keeps its crew form open this long without starting the run is closed out, " +
                 "and everyone in the crew is told why. Guards against sleeping hosts and eternal lobbies.")]
        [SerializeField, Min(1f)] private float _hostIdleLimitMinutes = 40f;

        public int MaxLobbyQueryResults => _maxLobbyQueryResults;
        public double MinimumLobbyListRefreshCooldownSeconds => _minimumLobbyListRefreshCooldownSeconds;
        public TimeSpan HostIdleLimit => TimeSpan.FromMinutes(_hostIdleLimitMinutes);
    }
}
