using Avgurenok.API;
using ExitGames.Client.Photon;
using Photon.Realtime;
using Photon.Voice;
using Photon.Voice.Unity;
using POpusCodec.Enums;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace Avgurenok.Core
{
    /// <summary>
    /// Photon Voice backend. Lives in Persistent (Bootstrap → VoiceBackend) next to UnityVoiceClient
    /// and Recorder and keeps the voice room in sync with the lobby session.
    ///
    /// Photon is a separate cloud (NGO/Relay carry no voice), so:
    /// • Room = "ironmaw-" + Lobby.Id, captured on entering InLobby and kept while
    ///   SessionState == InLobby (the lobby may close at game start; voice must not).
    /// • Region = the host's Relay region from lobby data (Keys.RelayRegion) mapped to Photon.
    ///   Per-player best-region would split players into different rooms and voice would silently fail.
    /// • Speaker identity = LobbyPlayerId in Recorder.UserData, delivered with the stream.
    ///
    /// Reconciliation, not events: each frame compare the desired room with client state and take
    /// ONE step (connect / join / leave / disconnect), avoiding races with Photon callbacks.
    ///
    /// Voice never blocks the game: failures become a status in IVoiceChatAvailabilityService
    /// plus backoff retries, not exceptions in the lobby chain.
    /// </summary>
    [DefaultExecutionOrder(-180)]
    [RequireComponent(typeof(UnityVoiceClient), typeof(Recorder))]
    public class PhotonVoiceBackend : MonoBehaviour
    {
        private const string ROOM_PREFIX = "ironmaw-";

        [Tooltip("Photon region used when the lobby has no Relay region (old host, offline mode).")]
        [SerializeField] private string _fallbackRegion = "eu";

        [Tooltip("Offline Netcode: join a private room with DebugEchoMode to hear yourself through " +
                 "the server. Tests the mic and effects without a second player.")]
        [SerializeField] private bool _echoTestInOfflineMode = true;

        [SerializeField, RequiredValue] private DevLaunchSettingsSO _devLaunchSettings;

        [Tooltip("Delays between connect attempts, seconds. The last one repeats forever.")]
        [SerializeField] private float[] _retryBackoffSeconds = { 2f, 4f, 8f, 15f, 30f };

        [Tooltip("Photon peer DisconnectTimeout, ms (Photon default 10000). Survives editor stalls and hidden tabs.")]
        [SerializeField, Range(10000, 60000)] private int _disconnectTimeoutMs = 30000;

        public event Action<IronMawVoiceSpeaker> OnSpeakerLinked;

        public IReadOnlyList<IronMawVoiceSpeaker> Speakers => _speakers;

        public bool IsInRoom => _client != null && _client.Client.InRoom;

        private UnityVoiceClient _client;
        private Recorder _recorder;
        private SamplingRate _preferredSamplingRate;
        private IAudioDesc _mic;
        private bool _wasJoined;

        private readonly List<IronMawVoiceSpeaker> _speakers = new();
        // Not Lazy<T>: it caches the exception forever if the service isn't registered yet.
        private ILobbyReadService _lobbyService;

        private Target? _target;
        private int _failures;
        private float _nextAttemptTime;
        private bool _connectAttemptInFlight;
        private bool _transmitEnabled = true;

        private readonly struct Target : IEquatable<Target>
        {
            public readonly string Room;
            public readonly string Region;
            public readonly int MaxPlayers;
            public readonly bool Echo;

            public Target(string room, string region, int maxPlayers, bool echo)
            {
                Room = room;
                Region = region;
                MaxPlayers = maxPlayers;
                Echo = echo;
            }

            public bool Equals(Target other) => Room == other.Room && Region == other.Region && Echo == other.Echo;
            public override string ToString() => $"{Room} @ {Region}{(Echo ? " (echo)" : "")}";
        }

        private void Awake()
        {
            _client = GetComponent<UnityVoiceClient>();
            _recorder = GetComponent<Recorder>();
            _preferredSamplingRate = _recorder.SamplingRate;

            // Persistent is never unloaded; DDOL would only move the object into a separate DDOL scene.
            _client.ApplyDontDestroyOnLoad = false;
            _client.PrimaryRecorder = _recorder;

            // Own mic factory so we can read its Error: on web, denial arrives async and Recorder hides it.
            _recorder.SourceType = Recorder.InputSourceType.Factory;
            _recorder.InputFactory = CreateMicrophone;
            _recorder.RecordWhenJoined = true;
            // Open the mic only in a voice room so the browser permission prompt appears in the lobby, not the title screen.
            _recorder.RecordingEnabled = false;
            _recorder.TransmitEnabled = _transmitEnabled;

            _client.SpeakerLinked += HandleSpeakerLinked;
        }

        private void OnDestroy()
        {
            if (_client != null) _client.SpeakerLinked -= HandleSpeakerLinked;
        }

        /// <summary>False = the mic records but nothing is sent over the network (a true mute).</summary>
        public void SetTransmitEnabled(bool enabled)
        {
            _transmitEnabled = enabled;
            if (_recorder != null) _recorder.TransmitEnabled = enabled;
        }

        public bool TryGetSpeaker(string lobbyPlayerId, out IronMawVoiceSpeaker speaker)
        {
            for (int i = _speakers.Count - 1; i >= 0; i--)
            {
                var s = _speakers[i];
                if (s == null) { _speakers.RemoveAt(i); continue; }
                if (s.LobbyPlayerId == lobbyPlayerId) { speaker = s; return true; }
            }
            speaker = null;
            return false;
        }

        private void Update()
        {
            Target? desired = ResolveDesiredTarget();
            var client = _client.Client;
            ClientState state = client.State;
            bool idle = state is ClientState.PeerCreated or ClientState.Disconnected;

            if (!desired.HasValue)
            {
                _target = null;
                _wasJoined = false;
                if (!idle && state != ClientState.Disconnecting) client.Disconnect();
                ReportIfIdle();
                return;
            }

            if (!_target.HasValue || !_target.Value.Equals(desired.Value))
            {
                Debug.Log($"[{nameof(PhotonVoiceBackend)}] Voice target → {desired.Value}");
                _target = desired;
                _failures = 0;
                _nextAttemptTime = 0f;
                _connectAttemptInFlight = false;
                _wasJoined = false;
                ApplyRecorderTarget(desired.Value);

                if (!idle)
                {
                    if (state != ClientState.Disconnecting) client.Disconnect();
                    return;
                }
            }

            var target = _target.Value;

            if (idle)
            {
                if (_wasJoined)
                {
                    _wasJoined = false;
                    Debug.LogWarning($"[{nameof(PhotonVoiceBackend)}] Voice connection lost ({client.DisconnectedCause}); reconnecting. {client.SystemConnectionSummary}");
                }
                if (_connectAttemptInFlight)
                {
                    _connectAttemptInFlight = false;
                    RegisterFailure($"disconnected: {client.DisconnectedCause}", client.DisconnectedCause);
                }
                if (Time.unscaledTime >= _nextAttemptTime) Connect(target);
                return;
            }

            switch (state)
            {
                case ClientState.ConnectedToMasterServer:
                    if (!SameRegion(client.CloudRegion, target.Region))
                    {
                        client.Disconnect();
                        return;
                    }
                    JoinRoom(client, target);
                    break;

                case ClientState.Joined:
                    if (client.CurrentRoom == null || client.CurrentRoom.Name != target.Room)
                    {
                        client.OpLeaveRoom(false);
                        return;
                    }
                    if (_connectAttemptInFlight)
                    {
                        _connectAttemptInFlight = false;
                        _failures = 0;
                        // The previous room's mic is gone; its Error made the fresh join report
                        // MicrophoneUnavailable before the new mic even asked the browser.
                        _mic = null;
                        Debug.Log($"[{nameof(PhotonVoiceBackend)}] Joined voice room {target} (actor #{client.LocalPlayer?.ActorNumber}).");
                    }
                    _wasJoined = true;
                    ReportJoinedStatus();
                    break;
            }
        }

        private Target? ResolveDesiredTarget()
        {
            // ServiceLocator is empty at startup and when exiting Play Mode; just wait.
            if (_lobbyService == null && !ServiceLocator.TryResolve(out _lobbyService)) return null;
            var lobbyService = _lobbyService;
            if (lobbyService.SessionState != LobbySessionState.InLobby) return null;

            // Keep the room key while the session lives: the lobby may disappear at game start.
            if (_target.HasValue) return _target;

            if (_devLaunchSettings != null && _devLaunchSettings.OfflineNetcode)
            {
                if (!_echoTestInOfflineMode) return null;
                string id = string.IsNullOrEmpty(lobbyService.AuthenticatorPlayerId) ? SystemInfo.deviceUniqueIdentifier : lobbyService.AuthenticatorPlayerId;
                return new Target(ROOM_PREFIX + "offline-" + id, _fallbackRegion, 1, echo: true);
            }

            var lobby = lobbyService.CurrentActualLobby;
            if (lobby == null || string.IsNullOrEmpty(lobby.Id)) return null;

            string relayRegion = null;
            if (lobby.Data != null && lobby.Data.TryGetValue(Keys.RelayRegion, out var regionData))
                relayRegion = regionData?.Value;

            return new Target(ROOM_PREFIX + lobby.Id, MapRelayRegionToPhoton(relayRegion, _fallbackRegion), lobby.MaxPlayers, echo: false);
        }

        private void ApplyRecorderTarget(Target target)
        {
            string lobbyPlayerId = _lobbyService?.AuthenticatorPlayerId ?? string.Empty;
            if (!Equals(_recorder.UserData as string, lobbyPlayerId))
                _recorder.UserData = lobbyPlayerId;
            _recorder.DebugEchoMode = target.Echo;
            _recorder.TransmitEnabled = _transmitEnabled;
            MatchEncoderRateToMic();
        }

        // A source below the encoder rate makes Photon resample and warn on every start.
        private void MatchEncoderRateToMic()
        {
#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
            // Photon's native Windows capture (WindowsAudioInPusher) is fixed at 16 kHz.
            const int maxFreq = 16000;
            SamplingRate rate = _preferredSamplingRate;
#elif !UNITY_WEBGL || UNITY_EDITOR
            if (Microphone.devices.Length == 0) return;
            Microphone.GetDeviceCaps(null, out _, out int maxFreq);
            SamplingRate rate = _preferredSamplingRate;
#endif
#if !UNITY_WEBGL || UNITY_EDITOR
            // maxFreq 0 = any rate; otherwise step down to the highest codec rate the mic can deliver.
            if (maxFreq > 0)
                while ((int)rate > maxFreq && TryStepDown(rate, out SamplingRate lower)) rate = lower;
            _recorder.SamplingRate = rate;
#endif
        }

        private static bool TryStepDown(SamplingRate rate, out SamplingRate lower)
        {
            lower = rate switch
            {
                SamplingRate.Sampling48000 => SamplingRate.Sampling24000,
                SamplingRate.Sampling24000 => SamplingRate.Sampling16000,
                SamplingRate.Sampling16000 => SamplingRate.Sampling12000,
                SamplingRate.Sampling12000 => SamplingRate.Sampling08000,
                _ => rate,
            };
            return lower != rate;
        }

        private void Connect(Target target)
        {
            var settings = _client.Settings;
            if (settings == null || string.IsNullOrWhiteSpace(settings.AppIdVoice))
            {
                Report(VoiceChatAvailability.NotConfigured,
                    "Voice chat is not configured in this build.",
                    "UnityVoiceClient.Settings.AppIdVoice is empty — create a Voice app in the Photon dashboard and paste its AppId.");
                _nextAttemptTime = Time.unscaledTime + 30f;
                return;
            }

            settings.FixedRegion = target.Region;
            // Photon's own DebugReturn prints a TimeoutDisconnect as LogError (Sentry, Error Pause).
            // A voice drop is recoverable: we log it ourselves as a warning and reconnect.
            settings.NetworkLogging = DebugLevel.OFF;
            // Default 10 s drops voice on any editor stall, alt-tab or hidden browser tab (~1 FPS).
            _client.Client.LoadBalancingPeer.DisconnectTimeout = _disconnectTimeoutMs;
            _connectAttemptInFlight = true;
            if (!_client.ConnectUsingSettings())
            {
                _connectAttemptInFlight = false;
                RegisterFailure("ConnectUsingSettings refused to start", DisconnectCause.None);
            }
        }

        private void JoinRoom(LoadBalancingClient client, Target target)
        {
            if (Time.unscaledTime < _nextAttemptTime) return;

            var enter = new EnterRoomParams
            {
                RoomName = target.Room,
                RoomOptions = new RoomOptions
                {
                    IsVisible = false,
                    MaxPlayers = Mathf.Max(0, target.MaxPlayers),
                    PlayerTtl = 0,
                    EmptyRoomTtl = 0,
                },
            };

            if (!client.OpJoinOrCreateRoom(enter))
                RegisterFailure("OpJoinOrCreateRoom refused to start", DisconnectCause.None);
            else
                _nextAttemptTime = Time.unscaledTime + 5f; // don't spam join while the reply is in flight
        }

        private void RegisterFailure(string reason, DisconnectCause cause)
        {
            _failures++;
            float delay = _retryBackoffSeconds.Length == 0
                ? 10f
                : _retryBackoffSeconds[Mathf.Min(_failures - 1, _retryBackoffSeconds.Length - 1)];
            _nextAttemptTime = Time.unscaledTime + delay;

            Debug.LogWarning($"[{nameof(PhotonVoiceBackend)}] Voice connect attempt {_failures} failed ({reason}); retry in {delay:0} s.");

            if (cause is DisconnectCause.InvalidAuthentication or DisconnectCause.InvalidRegion)
            {
                Report(VoiceChatAvailability.NotConfigured,
                    "Voice chat is not configured in this build.",
                    $"Photon rejected the app settings: {cause} (AppIdVoice / region '{_target?.Region}').");
            }
            else if (_failures >= 2)
            {
                Report(VoiceChatAvailability.ServiceUnreachable,
                    "Can't reach the voice server. The game continues without voice; reconnecting.",
                    $"{reason}; region '{_target?.Region}'.");
            }
        }

        private IAudioDesc CreateMicrophone()
        {
            _mic = Platform.CreateDefaultAudioSource(_client.Logger, DeviceInfo.Default, (int)_recorder.SamplingRate, 1);
            return _mic;
        }

        private void ReportJoinedStatus()
        {
            string micError = _mic?.Error;
            if (!string.IsNullOrEmpty(micError))
            {
                Report(VoiceChatAvailability.MicrophoneUnavailable,
#if UNITY_WEBGL && !UNITY_EDITOR
                    "The browser denied microphone access. Allow the microphone for this page; you can still hear others.",
#else
                    "Microphone unavailable. Check the device and OS permissions; you can still hear others.",
#endif
                    micError);
                return;
            }
            Report(VoiceChatAvailability.Available);
        }

        private void ReportIfIdle()
        {
            if (AvailabilityService is { Status: VoiceChatAvailability.Available or VoiceChatAvailability.MicrophoneUnavailable or VoiceChatAvailability.ServiceUnreachable } svc)
                svc.Report(VoiceChatAvailability.Unknown, string.Empty, "Not in a session.");
        }

        private static VoiceChatAvailabilityService AvailabilityService =>
            ServiceLocator.TryResolve(out IVoiceChatAvailabilityService service) ? service as VoiceChatAvailabilityService : null;

        private static void Report(VoiceChatAvailability status, string playerMessage = "", string diagnosis = "") =>
            AvailabilityService?.Report(status, playerMessage, diagnosis);

        private void HandleSpeakerLinked(Speaker speaker)
        {
            if (speaker is not IronMawVoiceSpeaker ours)
            {
                Debug.LogError($"[{nameof(PhotonVoiceBackend)}] SpeakerPrefab must carry {nameof(IronMawVoiceSpeaker)}, got {speaker.GetType().Name}.");
                return;
            }

            _speakers.RemoveAll(s => s == null);
            _speakers.Add(ours);
            ours.name = $"Voice [{ours.LobbyPlayerId}]";
            ours.OnRemoteVoiceRemoveAction += removed => _speakers.Remove(removed as IronMawVoiceSpeaker);

            Debug.Log($"[{nameof(PhotonVoiceBackend)}] Speaker linked: lobbyId={ours.LobbyPlayerId}.");
            OnSpeakerLinked?.Invoke(ours);
        }

        private static bool SameRegion(string connected, string wanted)
        {
            if (string.IsNullOrEmpty(connected)) return false;
            int slash = connected.IndexOf('/');
            string code = slash >= 0 ? connected[..slash] : connected;
            return string.Equals(code, wanted, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Maps a Unity Relay region (GCP-style names) to the nearest Photon Cloud region; unknown or
        /// empty → fallback. Photon regions: asia, au, cae, eu, hk, in, jp, kr, sa, tr, uae, us, ussc, usw, za.
        /// </summary>
        public static string MapRelayRegionToPhoton(string relayRegion, string fallback)
        {
            if (string.IsNullOrWhiteSpace(relayRegion)) return fallback;
            string r = relayRegion.Trim().ToLowerInvariant();

            if (r.StartsWith("europe-")) return "eu";
            if (r.StartsWith("us-west")) return "usw";
            if (r.StartsWith("us-central") || r.StartsWith("us-south")) return "ussc";
            if (r.StartsWith("us-")) return "us";
            if (r.StartsWith("northamerica-")) return "cae";
            if (r.StartsWith("southamerica-")) return "sa";
            if (r.StartsWith("australia-")) return "au";
            if (r.StartsWith("asia-northeast1") || r.StartsWith("asia-northeast2")) return "jp";
            if (r.StartsWith("asia-northeast3")) return "kr";
            if (r.StartsWith("asia-east2")) return "hk";
            if (r.StartsWith("asia-south")) return "in";
            if (r.StartsWith("asia-")) return "asia";
            if (r.StartsWith("me-")) return "uae";
            if (r.StartsWith("africa-")) return "za";
            return fallback;
        }
    }
}
