using Avgurenok.API;
using System.Collections.ObjectModel;

namespace Avgurenok.API
{
    public interface ICommandLibrary
    {
        ReadOnlyCollection<CommandSO> Commands { get; }
        bool TryGet(string idOrAlias, out CommandSO outCommand);
    }
}