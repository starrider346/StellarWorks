using Newtonsoft.Json;
using StellarWorks.Core;

namespace StellarWorks.Configuration
{
    internal static class ConfigurationCommand
    {
        internal static void Execute(Framework framework, string arguments)
        {
            var console = framework.Console;
            var (owner, rest) = TakeWord(arguments);
            var (id, value) = TakeWord(rest);
            if (id.Length == 0)
            {
                console.WriteLine("Usage: config <mod id> <config id> [value]");
                return;
            }

            var mod = framework.Mods.FirstOrDefault(candidate => candidate.Id == owner);
            if (mod == null)
            {
                console.WriteLine($"Unknown mod '{owner}'.");
                return;
            }
            var setting = mod.Configuration.Entries.FirstOrDefault(candidate => candidate.Id.Name == id);
            if (setting == null)
            {
                console.WriteLine($"Unknown configuration setting '{owner}:{id}'.");
                return;
            }
            if (!setting.IsAvailable)
            {
                console.WriteLine($"Setting '{setting.Id}' requires a local authoritative world.");
                return;
            }

            var effective = setting.Read(pending: false);
            if (value.Length != 0)
            {
                if (!setting.CanEdit)
                {
                    console.WriteLine($"Setting '{setting.Id}' is currently read-only.");
                    return;
                }
                try
                {
                    SettingsPage.Save(setting, Parse(setting, value));
                }
                catch (Exception error) when (error is FormatException or ArgumentException or JsonException)
                {
                    console.WriteLine($"Cannot set '{setting.Id}': {error.Message}");
                    return;
                }
                effective = setting.Read(pending: false);
            }

            var pending = setting.Read(pending: true);
            console.WriteLine($"{setting.Id} = {Format(effective)}");
            if (setting.RequiresRestart && !Equals(effective, pending))
            {
                console.WriteLine($"Pending after restart: {Format(pending)}");
            }
        }

        private static (string Word, string Remainder) TakeWord(string text)
        {
            var end = 0;
            while (end < text.Length && !char.IsWhiteSpace(text[end]))
            {
                end++;
            }
            return (text.Substring(0, end), text.Substring(end).TrimStart());
        }

        private static object Parse(Setting setting, string text)
        {
            var type = setting.ValueType;
            if (type == typeof(bool))
            {
                return bool.TryParse(text, out var enabled) ? enabled : throw new FormatException("Enter true or false.");
            }
            if (type.IsEnum)
            {
                var names = Enum.GetNames(type);
                var match = names.FirstOrDefault(name => string.Equals(name, text, StringComparison.OrdinalIgnoreCase));
                return match != null ? Enum.Parse(type, match) : throw new FormatException($"Choose {string.Join(", ", names)}.");
            }
            if (type == typeof(string) && text[0] == '"')
            {
                return JsonConvert.DeserializeObject<string>(text) ?? throw new FormatException("Enter a quoted string.");
            }
            return SettingsPage.ParseText(setting, text);
        }

        private static string Format(object value) => value switch
        {
            string text => JsonConvert.ToString(text),
            bool enabled => enabled ? "true" : "false",
            _ => SettingsPage.Format(value)
        };
    }
}
