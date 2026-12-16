using System;
using System.Collections.Generic;
using System.Text;

namespace Avgurenok.API
{
    public interface IChatService : IRuntimable
    {
        /// <summary>
        /// Occurs when a new chat message is received.
        /// </summary>
        /// <remarks>Subscribers are notified each time a new message arrives. This event is typically
        /// used to update the user interface or trigger message-related actions.</remarks>
        event Action<ChatMessage> OnMessageReceived;
        void SendNewMessage(string text);
        void SendWhisper(ulong targetId, string text);
        IReadOnlyList<ChatMessage> GetHistory();
    }
}
