using Avgurenok.API;
using System;
using System.Collections.Generic;

namespace Avgurenok.UI
{
    public class EntryTerminalFactory
    {
        private readonly ICoroutinePerformer _performer;
        private readonly IPlayerLocalProfile _playerProfile;
        private readonly IGameStateWriteService _gameStateCommand;
        private readonly IInputReadService _inputQuery;
        private readonly IInputWriteService _inputCommand;
        private readonly LifecycleRunner _runner;
        private readonly IRuntimeRegistry _runtimeRegistry;

        public EntryTerminalFactory(
            ICoroutinePerformer performer,
            IPlayerLocalProfile playerProfile,
            IGameStateWriteService gameStateCommand,
            IInputReadService inputQuery,
            IInputWriteService inputCommand,
            LifecycleRunner runner,
            IRuntimeRegistry runtimeRegistry)
        {
            _performer = performer;
            _playerProfile = playerProfile;
            _gameStateCommand = gameStateCommand;
            _inputQuery = inputQuery;
            _inputCommand = inputCommand;
            _runner = runner;
            _runtimeRegistry = runtimeRegistry;
        }

        public bool TryCreate(TerminalConfig config, bool needThrowException, out TerminalManager manager, out Exception exception, out CompositeDisposable compDisposables)
        {
            manager = null;
            exception = null;
            compDisposables = new CompositeDisposable();

            var disposables = new TypedList<IDisposable>();
            var initializables = new TypedList<IInitializable>();
            var needersOfManager = new TypedList<IInitializableByObject<ITerminalManager>>();
            var lifeCyclers = new TypedList<ILifeCycler>();

            List<object> operables = new();

            try
            {
                TerminalTextPrinter printingAnimator = new(
                    config.TextConfig,
                    config.TypingConfig,
                    config.CorruptionConfig,
                    _performer,
                    config.ProgressBarConfig);
                operables.Add(printingAnimator);

                CommandRunner commandRunner = new(
                    _playerProfile,
                    _gameStateCommand,
                    _performer);
                operables.Add(commandRunner);

                TerminalMainInputHandler inputHandler = new(
                    config.UIStorage.InputField,
                    config.UIStorage.ScrollRect,
                    config.UIStorage.Raycaster,
                    _inputQuery,
                    _inputCommand);
                operables.Add(inputHandler);

                TerminalHistory history = new(
                    config.UIStorage.History,
                    config.UIStorage.InputLine,
                    config.UIConfig,
                    _performer);
                operables.Add(history);

                TerminalUIFeedbacker UIController = new(
                    config.UIStorage,
                    config.TextConfig,
                    config.UIConfig,
                    _performer);
                operables.Add(UIController);

                OtherUtils.AddToLists(operables, disposables, initializables, needersOfManager, lifeCyclers);

                manager = new(
                    config.CommandLibrary,
                    UIController,
                    history,
                    printingAnimator,
                    commandRunner,
                    inputHandler,
                    config.UIHost);
                if (manager is IDisposable disp) disposables.Add(disp);

                foreach (var n in needersOfManager)
                    n.Initialize(manager);

                foreach (var i in initializables)
                    i.Initialize();

                foreach (var l in lifeCyclers)
                    _runner.Register(l);

                if (manager is IInitializable init && !init.IsInitialized)
                    init.Initialize();

                foreach (var d in disposables)
                    compDisposables.Add(d);

                return true;
            }

            catch (Exception ex)
            {
                foreach (var d in disposables) try { d.Dispose(); } catch { }
                if (manager is IDisposable md) try { md.Dispose(); } catch { }
                manager = null;
                if (needThrowException)
                    throw;
                else
                {
                    exception = ex;
                    return false;
                }
            }
        }
    }
}