using Avgurenok.API;
using Cysharp.Threading.Tasks;
using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

namespace Avgurenok.Core
{
    /// <summary>
    /// IUserDataResetService: PlayerPrefs.DeleteAll, then the profile and settings services rebuild their
    /// in-memory state from the empty store. Remote erasers are run in registration order.
    /// </summary>
    internal class UserDataResetService : IUserDataResetService
    {
        private readonly List<IRemoteUserDataEraser> _remoteErasers = new();

        public event Action OnLocalUserDataReset;

        public void ResetLocalData()
        {
            // Everything the game writes lives here, the Unity Authentication session token included,
            // so the next launch signs in as a new anonymous player.
            PlayerPrefs.DeleteAll();
            PlayerPrefs.Save();

            if (ServiceLocator.TryResolve(out IPlayerInfoWriteService profile)) profile.ForgetUser();

            if (ServiceLocator.TryResolve(out ISettingsWriteService settings))
            {
                settings.ResetToDefaults();
                settings.SaveCurrentSettings();
                if (ServiceLocator.TryResolve(out IInputWriteService input) && ServiceLocator.TryResolve(out IAudioWriteService audio))
                    settings.ApplyCurrentSettings(input, audio);
            }

            Debug.Log($"[{nameof(UserDataResetService)}] Local user data wiped.");
            OnLocalUserDataReset?.Invoke();
        }

        public async UniTask<IReadOnlyList<string>> ResetRemoteDataAsync(CancellationToken ct = default)
        {
            var report = new List<string>();
            foreach (IRemoteUserDataEraser eraser in _remoteErasers.ToArray())
            {
                try
                {
                    await eraser.EraseAsync(ct);
                    report.Add($"{eraser.Name}: erased");
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[{nameof(UserDataResetService)}] {eraser.Name} failed: {ex.Message}");
                    report.Add($"{eraser.Name}: FAILED ({ex.Message})");
                }
            }
            return report;
        }

        public IDisposable RegisterRemoteEraser(IRemoteUserDataEraser eraser)
        {
            if (eraser == null) throw new ArgumentNullException(nameof(eraser));
            _remoteErasers.Add(eraser);
            return new DisposableAction(() => _remoteErasers.Remove(eraser));
        }
    }
}
