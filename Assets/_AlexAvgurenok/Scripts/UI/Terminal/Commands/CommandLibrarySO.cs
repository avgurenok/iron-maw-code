using Avgurenok.API;
using System.Collections.ObjectModel;
using UnityEngine;

namespace Avgurenok.UI
{
    [CreateAssetMenu(fileName = "CommandLibrarySO", menuName = "Scriptable Objects/CommandLibrarySO")]
    public class CommandLibrarySO : ScriptableObject, ICommandLibrary
    {
        public ReadOnlyCollection<CommandSO> Commands
        {
            get
            {
                if (_lazyCommands == null)
                    return _lazyCommands = new ReadOnlyCollection<CommandSO>(_commands);
                return _lazyCommands;
            }
        }
        private ReadOnlyCollection<CommandSO> _lazyCommands;

        [SerializeField, OptionalValue] private CommandSO[] _commands;

        public bool TryGet(string idOrAlias, out CommandSO outCommand)
        {
            foreach (var command in _commands)
            {
                if (command == null) continue;
                if (string.Equals(command.CommandId, idOrAlias, System.StringComparison.OrdinalIgnoreCase))
                {
                    outCommand = command;
                    return true;
                }

                foreach (var alias in command.Aliases)
                    if (string.Equals(alias, idOrAlias, System.StringComparison.OrdinalIgnoreCase))
                    {
                        outCommand = command;
                        return true;
                    }
            }
            outCommand = null;
            return false;
        }
    }
}