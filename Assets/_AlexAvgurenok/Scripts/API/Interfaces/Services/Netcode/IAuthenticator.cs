using Cysharp.Threading.Tasks;
using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Unity.Services.Core;

namespace Avgurenok.API
{
    public static class AuthenticatorExtensions
    {
        /// <summary>
        /// Ensures UGS is initialized and signed in. Throws on failure: without a token Lobby/Relay would fail anyway,
        /// just later and less clearly.
        /// </summary>
        public static async UniTask EnsureServicesInitializedAsync(this IAuthenticator authenticator, CancellationToken ct = default)
        {
            if (authenticator.IsServicesInitialized && authenticator.IsSignedIn)
                return;

            await authenticator.InitializeServicesAsync(ct);

            if (!authenticator.IsServicesInitialized || !authenticator.IsSignedIn)
                throw new InvalidOperationException("Unity Services sign-in failed.");
        }
    }
    public interface IAuthenticator : IService
    {
        string PlayerId { get; }
        bool IsSignedIn { get; }
        bool IsServicesInitialized { get; }
        ServicesInitializationState InitializationState { get; }
        /// <summary>
        /// UGS initialization + anonymous sign-in. Single-flight: concurrent calls await the same operation.
        /// The token cancels only the caller's wait, not the sign-in itself.
        /// </summary>
        UniTask InitializeServicesAsync(CancellationToken ct = default);
    }
}