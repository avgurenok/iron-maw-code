using Avgurenok.API;
using System;
using TMPro;
using Unity.Services.Lobbies.Models;
using UnityEngine;
using UnityEngine.UI;
using Avgurenok.Gameplay;

namespace Avgurenok.UI
{
    /// <summary>One crew line on the "find a crew" sheet.</summary>
    public class LobbyListItemUI : MonoBehaviour
    {
        [SerializeField, RequiredValue] private TMP_Text _name;
        [SerializeField, RequiredValue] private TMP_Text _publicOrPrivate;
        [SerializeField, RequiredValue] private TMP_Text _players;
        [Tooltip("Link to the host: GOOD / FAIR / POOR.")]
        [SerializeField] private TMP_Text _link;
        [SerializeField, RequiredValue] private Button _joinButton;

        public void Setup(Lobby lobby, ConnectionQuality link, Action<Lobby> onJoin)
        {
            _name.text = lobby.Name;
            _publicOrPrivate.text = LobbyFacts.HasPassword(lobby) ? Loc.T("PASSWORD") : Loc.T("OPEN");
            _players.text = $"{LobbyFacts.PlayerCount(lobby)}/{lobby.MaxPlayers}";
            if (_link != null)
            {
                _link.text = LinkLabel(link);
                _link.color = link == ConnectionQuality.Poor ? PaperPalette.Stamp : PaperPalette.Ink;
            }

            _joinButton.onClick.RemoveAllListeners();
            _joinButton.onClick.AddListener(() => onJoin?.Invoke(lobby));
        }

        private static string LinkLabel(ConnectionQuality link) => link switch
        {
            ConnectionQuality.Good => Loc.T("GOOD"),
            ConnectionQuality.Fair => Loc.T("FAIR"),
            ConnectionQuality.Poor => Loc.T("POOR"),
            _ => "?",
        };
    }
}
