using System;
using System.Collections.Generic;
using UnityEngine.SceneManagement;

namespace Avgurenok.API
{
    internal interface INetworkSceneTransitioner : IService
    {
        /// <summary>
        /// string — Scene Name
        /// </summary>
        event Action<string> OnLocalTransitionCompleted;

        /// <summary>
        /// Occurs when all specified clients have completed loading a scene.
        /// Subscribers can use this event to perform actions after all clients in the provided list have
        /// finished loading the scene. The event provides the scene name, the load mode, the list of client IDs and list of client IDs who did not load
        /// involved in the operation. </summary>
        event Action<string,
               LoadSceneMode,
               List<ulong>,
               List<ulong>> OnAllClientsLoaded;
        bool IsTransitioning { get; }
        void Server_StartGameTransition();
        void ResetTransitionState();
        /// <summary>Host only: NGO-unloads Game everywhere while the session and lobby stay up (lost run).</summary>
        bool Server_StartReturnTransition();
        /// <summary>Back in MainMenu within the same session: clears the transition flags, keeps scene events subscribed.</summary>
        void ResetAfterReturn();
        event Action<string> OnLocalClientUnexpectedDisconnect;
    }
}