using StellarWorks.API;
using StellarWorks.Configuration;

namespace StellarWorks.Core
{
    internal readonly record struct ConsoleLine(string Text, ConsoleTextColor? Color);

    internal sealed class ConsoleService
    {
        private const int HistoryLimit = 100;
        private const int WriteLimit = 4096;
        private static readonly ConsoleTextColor ErrorColor = new(255, 145, 145);
        private readonly Framework _framework;
        private readonly SortedDictionary<string, Command> _commands = new(StringComparer.OrdinalIgnoreCase);
        private readonly Queue<ConsoleLine> _lines = new(HistoryLimit);
        private readonly object _outputLock = new();
        private int _outputLimit = HistoryLimit;
        private long _revision;

        internal ConsoleService(Framework framework)
        {
            _framework = framework;
            Register("stellarworks", "help", "List commands and their descriptions.", ShowHelp);
            Register("stellarworks", "ping", "Check the console with a Pong! response.",
                arguments => WriteLine(arguments.Length == 0 ? "Pong!" : "Usage: ping"));
            Register("stellarworks", "config", "Read or set a mod setting. Usage: config <mod id> <config id> [value].",
                arguments => ConfigurationCommand.Execute(framework, arguments));
        }

        internal void Register(string owner, string name, string description, Action<string> handler)
        {
            _framework.CheckThread();
            ContentId.Segment(name, nameof(name));
            if (string.IsNullOrWhiteSpace(description) || description.Length > 1024 ||
                description.IndexOf('\r') >= 0 || description.IndexOf('\n') >= 0)
            {
                throw new ArgumentException("Provide a description on one line, up to 1,024 characters.", nameof(description));
            }
            if (handler == null)
            {
                throw new ArgumentNullException(nameof(handler));
            }
            if (_commands.TryGetValue(name, out var existing))
            {
                throw new InvalidOperationException($"Console command '{name}' is already registered by '{existing.Owner}'.");
            }
            _commands.Add(name, new Command(owner, description.Trim(), handler));
        }

        private void ShowHelp(string arguments)
        {
            if (arguments.Length != 0)
            {
                WriteLine("Usage: help");
                return;
            }

            var listing = _commands.Select(entry => $"{entry.Key} - {entry.Value.Description}");
            AppendLines(listing, null, _commands.Count + 1);
        }

        internal void Execute(string line)
        {
            _framework.CheckThread();
            line = line.Trim();
            if (line.Length == 0)
            {
                return;
            }

            var end = 0;
            while (end < line.Length && !char.IsWhiteSpace(line[end]))
            {
                end++;
            }
            var name = line.Substring(0, end);
            WriteLine($"> {line}");
            if (!_commands.TryGetValue(name, out var command))
            {
                WriteLine($"Unknown command: {name}", ErrorColor);
                return;
            }

            try
            {
                command.Handler(line.Substring(end).TrimStart());
            }
            catch (Exception error)
            {
                _framework.Log($"[{command.Owner}] Console command '{name}' failed. {error}");
                WriteLine($"Command '{name}' failed. See the game log.", ErrorColor);
            }
        }

        internal string Complete(string input)
        {
            var prefix = input.TrimStart();
            if (prefix.Any(char.IsWhiteSpace))
            {
                return input;
            }

            var matches = _commands.Keys.Where(name => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (matches.Length == 0)
            {
                return input;
            }
            if (matches.Length == 1)
            {
                return matches[0];
            }

            WriteLine("Commands: " + string.Join(", ", matches.Take(20)) + (matches.Length > 20 ? ", …" : ""));
            var first = matches[0];
            var last = matches[matches.Length - 1];
            var length = prefix.Length;
            while (length < first.Length && length < last.Length && first[length] == last[length])
            {
                length++;
            }
            return first.Substring(0, length);
        }

        internal void WriteLine(string message, ConsoleTextColor? color = null)
        {
            if (message == null)
            {
                throw new ArgumentNullException(nameof(message));
            }
            if (message.Length > WriteLimit)
            {
                message = message.Substring(0, WriteLimit - 1) + "…";
            }
            AppendLines(message.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'), color);
        }

        private void AppendLines(IEnumerable<string> lines, ConsoleTextColor? color, int minimumCapacity = HistoryLimit)
        {
            lock (_outputLock)
            {
                _outputLimit = Math.Max(_outputLimit, minimumCapacity);
                foreach (var line in lines)
                {
                    if (_lines.Count == _outputLimit)
                    {
                        _lines.Dequeue();
                    }
                    _lines.Enqueue(new ConsoleLine(line, color));
                }
                _revision++;
            }
        }

        internal ConsoleLine[]? ReadChanges(ref long revision)
        {
            lock (_outputLock)
            {
                if (revision == _revision)
                {
                    return null;
                }
                revision = _revision;
                return _lines.ToArray();
            }
        }

        private sealed record Command(string Owner, string Description, Action<string> Handler);
    }
}
