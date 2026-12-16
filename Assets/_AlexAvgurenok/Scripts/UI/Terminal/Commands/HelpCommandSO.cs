using Avgurenok.API;
using System;
using System.Collections;
using System.Text;
using UnityEngine;

namespace Avgurenok.UI
{
    [CreateAssetMenu(fileName = "HelpCommandSO", menuName = "Scriptable Objects/HelpCommandSO")]
    public class HelpCommandSO : CommandSO
    {
        public override IEnumerator Execute(CommandContext ctx, Action<CommandResult> onComplete)
        {
            if (ctx == null)
            {
                onComplete?.Invoke(CommandResult.Fail("INTERNAL ERROR: CommandContext is null."));
                yield break;
            }
            var library = ctx.CommandLibrary;
            if (library == null)
            {
                onComplete?.Invoke(CommandResult.Fail("ERROR: Command library not available."));
                yield break;
            }
            var commands = library.Commands;
            if (commands == null || commands.Count == 0)
            {
                onComplete?.Invoke(CommandResult.Fail("ERROR: No commands available."));
                yield break;
            }

            var messageBuilder = new StringBuilder();
            messageBuilder.AppendLine("AVAILABLE COMMANDS:");
            messageBuilder.AppendLine("╔═════════════════");

            for (int i = 0; i < commands.Count; i++)
            {
                var cmd = commands[i];
                if (cmd == null) continue;
                if (cmd.Hidden) continue;

                var lineBuilder = new StringBuilder();
                lineBuilder.Append("  " + cmd.CommandId);

                if (!string.IsNullOrWhiteSpace(cmd.Description))
                {
                    var description = cmd.Description.Replace("\r\n", " ").Replace("\n", " ").Trim();
                    if (description.Length > 0)
                    {
                        lineBuilder.Append(" — ");
                        lineBuilder.Append(description);
                    }
                    else lineBuilder.Append(" — ");
                }
                else lineBuilder.Append(" — ");

                messageBuilder.AppendLine(lineBuilder.ToString());
            }
            messageBuilder.AppendLine("╚═════════════════");
            string note = "NOTE: some entries are withheld by system policy.";
            messageBuilder.AppendLine(note);
            string message = messageBuilder.ToString();

            onComplete?.Invoke(CommandResult.Ok(message));
        }
    }
}