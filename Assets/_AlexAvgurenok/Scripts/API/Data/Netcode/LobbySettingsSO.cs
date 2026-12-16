using System;
using UnityEngine;

namespace Avgurenok.API
{
    [CreateAssetMenu(fileName = "LobbySettingsSO", menuName = "Scriptable Objects/LobbySettingsSO")]
    public class LobbySettingsSO : ScriptableObject
    {
        [SerializeField] private string _defaultLobbyNamePrefix = "GameLobby";
        [Range(2, 64)] [SerializeField] private int _maxPlayers = 4;
        [SerializeField] private bool _isPrivate = false;

        [SerializeField] private ConnectionType _connectionType;

        [Tooltip("If true, creating a lobby automatically starts the Host (via Relay).")]
        [SerializeField] private bool _autoStartHostOnCreate = true;

        [Tooltip("Heartbeat send interval in seconds (host only).")]
        [SerializeField] private float _heartbeatInterval = 15f;

        [Tooltip("Lobby polling interval in seconds.")]
        [SerializeField] private float _pollingIntervalSeconds = 3f;
        [SerializeField] private float _maxPollingIntervalSeconds = 10f;

        public string DefaultLobbyNamePrefix => _defaultLobbyNamePrefix;
        public int MaxPlayers => _maxPlayers;
        public bool IsPrivate => _isPrivate;
        public ConnectionType ConnectionType => _connectionType;
        public bool AutoStartHostOnCreate => _autoStartHostOnCreate;
        public float HeartbeatInterval => _heartbeatInterval;
        public float PollingIntervalSeconds => _pollingIntervalSeconds;
        public float MaxPollingIntervalSeconds => _maxPollingIntervalSeconds;
    }
}