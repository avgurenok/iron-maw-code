using Avgurenok.API;
using System;
using UnityEngine;
using UnityEngine.UI;

namespace Avgurenok.UI
{
    /// <summary>
    /// Boots a typed-command terminal on its own Canvas. Dormant: no scene uses it since the
    /// paper main menu (2026-11). Kept as the entry point for a future in-world terminal.
    /// </summary>
    [RequireComponent(typeof(Canvas))]
    [RequireComponent(typeof(TerminalUIStorage))]
    [RequireComponent(typeof(GraphicRaycaster))]
    public class EntryTerminalHost : MonoBehaviour
    {
        [Header("References")]
        [SerializeField, RequiredValue] private LifecycleRunner _runner;
        [SerializeField, RequiredValue] private TerminalUIStorage _UIStorage;

        [Header("Configurations")]
        [SerializeField, RequiredValue] private InterfaceReference<ICommandLibrary, ScriptableObject> _commandLibrary;
        [SerializeField, RequiredValue] private TextConfigSO _textConfigSO;
        [SerializeField, RequiredValue] private UIConfigSO _UIConfigSO;
        [SerializeField, RequiredValue] private TypingConfigSO _typingConfigSO;
        [SerializeField, RequiredValue] private CorruptionConfigSO _corruptionConfigSO;
        [SerializeField, RequiredValue] private ProgressBarConfigSO _progressBarConfigSO;
        [SerializeField, RequiredValue] private CommandSO _helloCommand;
        [SerializeField, RequiredValue] private LoadingCommandSO _loadingCommand;

        private IPlayerLocalProfile PlayerInfoQuery => _lazyPlayerInfoQuery.Value;
        private readonly Lazy<IPlayerLocalProfile> _lazyPlayerInfoQuery = new(() => ServiceLocator.Resolve<IPlayerLocalProfile>());
        private IGameStateWriteService GameStateCommand => _lazyGameStateCommand.Value;
        private readonly Lazy<IGameStateWriteService> _lazyGameStateCommand = new(() => ServiceLocator.Resolve<IGameStateWriteService>());
        private IInputWriteService InputCommand => _lazyInputCommand.Value;
        private readonly Lazy<IInputWriteService> _lazyInputCommand = new(() => ServiceLocator.Resolve<IInputWriteService>());
        private IInputReadService InputQuery => _lazyInputQuery.Value;
        private readonly Lazy<IInputReadService> _lazyInputQuery = new(() => ServiceLocator.Resolve<IInputReadService>());
        private ICoroutinePerformer CoroutinePerformer => _lazyCoroutinePerformer.Value;
        private readonly Lazy<ICoroutinePerformer> _lazyCoroutinePerformer = new(() => ServiceLocator.Resolve<ICoroutinePerformer>());
        private IRuntimeRegistry RuntimeRegistry => _lazyRuntimeRegistry.Value;
        private readonly Lazy<IRuntimeRegistry> _lazyRuntimeRegistry = new(() => ServiceLocator.Resolve<IRuntimeRegistry>());

        private TerminalManager _manager;
        private CompositeDisposable _compositeDisposable;

        private void Awake()
        {
            try
            {
                EntryTerminalFactory terminalFactory = new(
                    CoroutinePerformer,
                    PlayerInfoQuery,
                    GameStateCommand,
                    InputQuery,
                    InputCommand,
                    _runner,
                    RuntimeRegistry);

                TerminalConfig config = new(
                    _UIStorage,
                    _textConfigSO.GetCopy(),
                    _typingConfigSO.GetCopy(),
                    _UIConfigSO.GetCopy(),
                    _corruptionConfigSO.GetCopy(),
                    _progressBarConfigSO,
                    _commandLibrary.Value,
                    UIHost: null);

                terminalFactory.TryCreate(config, true, out TerminalManager manager, out Exception ex, out CompositeDisposable disposables);
                _compositeDisposable = disposables;
                _manager = Guard.NotNullAssign(manager);
            }
            catch (Exception ex)
            {
                Debug.LogException(ex);
            }
        }

        private void Start()
        {
            if (_manager == null)
            {
                Debug.LogWarning("TerminalManager == null. Cancel initialization.");
                return;
            }

            _manager.HandleOverlayInstruction(OverlayInstruction.CloseAllOverlays);

            if (_helloCommand != null)
            {
                _manager.DisableInput();
                _manager.HideInput();
                //_manager.RunCommand(_loadingCommand, (afterLoading) =>
                _manager.RunCommand(_helloCommand, (callback) =>
                {
                    _manager.ShowInput();
                    _manager.EnableInput();
                });
            }
            else
            {
                _manager.ShowInput();
                _manager.EnableInput();
            }
        }

        private void OnDestroy()
        {
            _compositeDisposable?.Dispose();
            _compositeDisposable = null;
        }
    }
}