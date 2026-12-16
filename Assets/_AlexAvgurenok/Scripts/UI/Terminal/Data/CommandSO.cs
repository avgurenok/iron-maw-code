using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace Avgurenok.API
{
    public abstract class CommandSO : ScriptableObject
    {
        public string CommandId => _commandId;
        [SerializeField, RequiredValue] private string _commandId;
        public bool Hidden => _hidden;
        [SerializeField, RequiredValue] private bool _hidden;
        public IReadOnlyList<string> Aliases => _aliases;
        [SerializeField, RequiredValue] private List<string> _aliases;
        public string Description => _description;
        [TextArea, SerializeField, RequiredValue] private string _description;
        public abstract IEnumerator Execute(CommandContext ctx, System.Action<CommandResult> onComplete);
    }
}