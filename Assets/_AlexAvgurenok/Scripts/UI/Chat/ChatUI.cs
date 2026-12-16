using Avgurenok.API;
using System;
using TMPro;
using UnityEngine;
using UnityEngine.Serialization;
using UnityEngine.UI;
using Avgurenok.Gameplay;

namespace Avgurenok.UI
{
    /// <summary>Crew notes on the crew form: history on enable, live messages from IChatService, send line.</summary>
    [DefaultExecutionOrder(300)]
    public class ChatUI : MonoBehaviour
    {
        [FormerlySerializedAs("ScrollRect")]
        [SerializeField, RequiredValue] private ScrollRect _scrollRect;
        [FormerlySerializedAs("MessagesContainer")]
        [SerializeField, RequiredValue] private Transform _messagesContainer;
        [FormerlySerializedAs("MessagePrefab")]
        [SerializeField, RequiredValue] private GameObject _messagePrefab;
        [FormerlySerializedAs("InputField")]
        [SerializeField, RequiredValue] private TMP_InputField _inputField;
        [FormerlySerializedAs("SendButton")]
        [SerializeField, RequiredValue] private Button _sendButton;

        private IChatService _chatService;
        private readonly Lazy<IRuntimeRegistry> _runtimeRegistry = new(() => ServiceLocator.Resolve<IRuntimeRegistry>());
        private readonly CompositeDisposable _disposables = new();

        private void Awake()
        {
            _sendButton.onClick.AddListener(Send);
            _inputField.onSubmit.AddListener(_ => Send());
            _disposables.Add(_runtimeRegistry.Value.Subscribe<IChatService>(Bind, Unbind));
        }

        private void OnEnable()
        {
            if (_chatService == null) return;
            foreach (var msg in _chatService.GetHistory())
                DisplayMessage(msg);
        }

        private void OnDisable()
        {
            for (int i = _messagesContainer.childCount - 1; i >= 0; i--)
                Destroy(_messagesContainer.GetChild(i).gameObject);
        }

        private void OnDestroy()
        {
            _sendButton.onClick.RemoveAllListeners();
            _inputField.onSubmit.RemoveAllListeners();
            _disposables.Dispose();
        }

        private void Bind(IChatService chatService)
        {
            _chatService = chatService;
            _chatService.OnMessageReceived += DisplayMessage;
        }

        private void Unbind(IChatService chatService)
        {
            chatService.OnMessageReceived -= DisplayMessage;
            _chatService = null;
        }

        private void Send()
        {
            if (_chatService == null) return;
            string text = _inputField.text.Trim();
            if (string.IsNullOrEmpty(text)) return;

            _chatService.SendNewMessage(text);
            _inputField.text = string.Empty;
            _inputField.ActivateInputField();
        }

        // The sender's name in the hair color the sender picked (from the synced registry), else plain.
        private static string ColoredSender(ChatMessage message)
        {
            string name = message.SenderName.ToString();
            if (!ServiceLocator.TryResolve(out IPlayerRegistry registry) || !registry.IsActive) return name;
            if (!registry.TryResolve(message.SenderId, out PlayerInfo info) || !info.HasHairColor) return name;
            return "<color=#" + HairPalette.ToHex(HairPalette.ForPaper(HairPalette.ColorOf(info.HairColor))) + ">" + name + "</color>";
        }

        private void DisplayMessage(ChatMessage message)
        {
            var entry = Instantiate(_messagePrefab, _messagesContainer);
            var label = entry.GetComponentInChildren<TMP_Text>();

            // The game never states when anything happens: a role tag instead of a time stamp.
            label.text = message.IsSystem
                ? Loc.F("[SYSTEM]: {0}", message.Text)
                : $"[{(message.IsHost ? Loc.T("HOST") : Loc.T("CREW"))}] {ColoredSender(message)}: {message.Text}";

            // A layout pass first, so scrolling to the bottom sees the new entry.
            Canvas.ForceUpdateCanvases();
            _scrollRect.verticalNormalizedPosition = 0f;
        }
    }
}
