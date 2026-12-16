using Avgurenok.API;
using System;
using System.Collections;
using System.Threading;
using UnityEngine;

namespace Avgurenok.UI
{
    public class CommandRunner : ICommandRunner, IDisposable, IInitializableByObject<ITerminalManager>
    {
        public ITerminalManager Terminal
        {
            get => _terminal;
            set => Guard.SafeFieldAssigning(ref _terminal, value);
        }
        public IPlayerLocalProfile PlayerInfoQuery
        {
            get => _playerInfoQuery;
            set => Guard.SafeFieldAssigning(ref _playerInfoQuery, value);
        }
        public IGameStateWriteService GameStateCommand
        {
            get => _gameStateCommand;
            set => Guard.SafeFieldAssigning(ref _gameStateCommand, value);
        }
        public ICoroutinePerformer CoroutinePerformer
        {
            get => _coroutinePerformer;
            set => Guard.SafeFieldAssigning(ref _coroutinePerformer, value);
        }

        bool IInitializableByObject<ITerminalManager>.IsInitialized => _managerInitialized;

        private ITerminalManager _terminal;
        private IPlayerLocalProfile _playerInfoQuery;
        private IGameStateWriteService _gameStateCommand;
        private ICoroutinePerformer _coroutinePerformer;

        private CancellationTokenSource _commandCTS;

        private bool _managerInitialized = false;

        public CommandRunner(IPlayerLocalProfile playerInfoQuery,
            IGameStateWriteService stateCommand, ICoroutinePerformer performer)
        {
            (PlayerInfoQuery, GameStateCommand, CoroutinePerformer) =
                (playerInfoQuery, stateCommand, performer);
        }

        public Coroutine Run(CommandSO command, Action<CommandResult> callback = null)
        {
            StopCommands();
            _commandCTS = new CancellationTokenSource();
            CommandContext commandCtx =
                new(_terminal, _terminal.CommandLibrary, _playerInfoQuery, _gameStateCommand, _coroutinePerformer, _commandCTS.Token);
            return commandCtx.CoroutinePerformer.Run(RunRoutine(command, commandCtx, callback));
        }

        public void StopCommands()
        {
            if (_commandCTS != null)
            {
                try { _commandCTS.Cancel(); } catch { }
                _commandCTS.Dispose();
                _commandCTS = null;
            }
        }

        public void Dispose() => StopCommands();

        private IEnumerator RunRoutine(CommandSO command, CommandContext ctx, Action<CommandResult> callback)
        {
            bool completed = false;
            CommandResult result = CommandResult.Fail(TextDictionary.Get(Text.UnexpectedError, true));
            IEnumerator exeEnumerator = null;
            Coroutine exeRoutine = null;
            try
            {
                exeEnumerator = command.Execute(ctx, (r) => { result = r; completed = true; });
                exeRoutine = ctx.CoroutinePerformer.Run(exeEnumerator);
            }
            catch
            {
                ctx.Terminal?.Print(TextDictionary.Get(Text.UnexpectedError, true), null, true);
                Debug.LogWarning("Internal Command Error.");
                yield break;
            }

            if (exeEnumerator == null)
            {
                ctx.Terminal?.Print(TextDictionary.Get(Text.UnexpectedError, true), null, true);
                Debug.LogWarning("Command Enumerator == null.");
                yield break;
            }

            while (!completed)
            {
                if (ctx.CancellationToken.IsCancellationRequested)
                {
                    yield return null;
                    yield return new WaitForEndOfFrame();
                    if (exeRoutine != null) ctx.CoroutinePerformer.Stop(exeRoutine);
                    ctx.Terminal?.Print(TextDictionary.Get(Text.CancelError, true), null, true);
                    yield break;
                }
                yield return null;
            }

            if (!string.IsNullOrEmpty(result.Message))
            {
                ctx.Terminal?.TypingPrint(result.Message, null, command.CommandId, !result.Success);
            }

            ctx.Terminal?.HandleOverlayInstruction(result.Overlay);
            callback?.Invoke(result);
        }

        void IInitializableByObject<ITerminalManager>.Initialize(ITerminalManager manager)
        {
            Guard.SafeFieldAssigning(ref _terminal, manager);
            _managerInitialized = true;
        }
    }
}