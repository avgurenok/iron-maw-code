using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using UnityEngine;

namespace Avgurenok.Boot.Cheats
{
    /// <summary>
    /// Text cheat commands: one line holds one or more ';'-separated commands, e.g. "train.fuel on; persecutor.off; time 4".
    /// Name is "module.command" (or just "command" for shared ones), arguments are space-separated.
    /// Booleans: on/off/1/0/true/false, no argument toggles. Numbers use a dot.
    /// Callable as a string from anywhere:
    ///   - Unity CLI / Pipeline:  Avgurenok.Boot.CheatManager.Cmd("help")
    ///   - browser (web build):   unityInstance.SendMessage("CheatManager", "Run", "tp.train")
    /// Modules register their commands in CheatModule.RegisterCommands.
    /// </summary>
    public class CheatConsole
    {
        private readonly struct Command
        {
            public readonly string Usage;
            public readonly string Help;
            public readonly Func<Args, string> Run;

            public Command(string usage, string help, Func<Args, string> run)
            {
                Usage = usage;
                Help = help;
                Run = run;
            }
        }

        private readonly SortedDictionary<string, Command> _commands = new(StringComparer.OrdinalIgnoreCase);

        /// <param name="name">"train.fuel", no spaces.</param>
        /// <param name="usage">Arguments shown in help: "[on|off]", "&lt;meters&gt;".</param>
        /// <param name="run">Returns the result string (null means "ok").</param>
        public void Add(string name, string usage, string help, Func<Args, string> run) =>
            _commands[name] = new Command(usage, help, run);

        public void Add(string name, string help, Action run) =>
            Add(name, string.Empty, help, _ => { run(); return null; });

        /// <summary>Runs a line; each command's result goes on its own line.</summary>
        public string Execute(string line)
        {
            if (string.IsNullOrWhiteSpace(line)) return Help(null);

            var output = new StringBuilder();
            foreach (string part in line.Split(';'))
            {
                string text = part.Trim();
                if (text.Length == 0) continue;
                if (output.Length > 0) output.Append('\n');
                output.Append(ExecuteOne(text));
            }
            return output.ToString();
        }

        private string ExecuteOne(string text)
        {
            string[] tokens = text.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
            string name = tokens[0];

            if (name.Equals("help", StringComparison.OrdinalIgnoreCase) || name == "?")
                return Help(tokens.Length > 1 ? tokens[1] : null);

            if (!_commands.TryGetValue(name, out Command command))
                return $"> {text}: unknown command. 'help' lists all.";

            try
            {
                string result = command.Run(new Args(tokens));
                return $"> {text}: {result ?? "ok"}";
            }
            catch (ArgumentException e)
            {
                return $"> {text}: {e.Message}. Usage: {name} {command.Usage}";
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                return $"> {text}: failed — {e.GetType().Name}: {e.Message}";
            }
        }

        /// <summary>Help text; filter is a name prefix ("train").</summary>
        public string Help(string filter)
        {
            var builder = new StringBuilder("Cheat commands ('a; b' runs several):");
            foreach (KeyValuePair<string, Command> pair in _commands.Where(p =>
                         filter == null || p.Key.StartsWith(filter, StringComparison.OrdinalIgnoreCase)))
            {
                builder.Append("\n  ").Append(pair.Key);
                if (!string.IsNullOrEmpty(pair.Value.Usage)) builder.Append(' ').Append(pair.Value.Usage);
                builder.Append(" — ").Append(pair.Value.Help);
            }
            return builder.ToString();
        }

        /// <summary>Command arguments; token 0 is the command name.</summary>
        public readonly struct Args
        {
            private readonly string[] _tokens;

            public Args(string[] tokens) => _tokens = tokens;

            public int Count => _tokens.Length - 1;

            public bool Has(int index) => index + 1 < _tokens.Length;

            public string String(int index, string fallback = null)
            {
                if (Has(index)) return _tokens[index + 1];
                return fallback ?? throw new ArgumentException($"argument {index + 1} is missing");
            }

            /// <summary>Rest of the line from this argument (for names with spaces).</summary>
            public string Rest(int index) => Has(index) ? string.Join(" ", _tokens.Skip(index + 1)) : string.Empty;

            public float Float(int index, float? fallback = null)
            {
                if (!Has(index))
                    return fallback ?? throw new ArgumentException($"argument {index + 1} (number) is missing");
                if (float.TryParse(_tokens[index + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out float value))
                    return value;
                throw new ArgumentException($"'{_tokens[index + 1]}' is not a number");
            }

            public int Int(int index, int? fallback = null) => Mathf.RoundToInt(Float(index, fallback));

            /// <summary>Without an argument returns !current (toggle).</summary>
            public bool Bool(int index, bool current)
            {
                if (!Has(index)) return !current;
                switch (_tokens[index + 1].ToLowerInvariant())
                {
                    case "on": case "1": case "true": case "yes": return true;
                    case "off": case "0": case "false": case "no": return false;
                    case "toggle": return !current;
                    default: throw new ArgumentException($"'{_tokens[index + 1]}' is not on/off");
                }
            }
        }
    }
}
