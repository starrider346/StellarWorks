using System.Globalization;
using StellarWorks.Core;

namespace StellarWorks.Configuration
{
    internal sealed record SettingsPage(string Owner, SettingsSection[] Sections)
    {
        internal static SettingsPage[] Available(Framework framework) => framework.Mods
            .OrderBy(mod => mod.Id, StringComparer.Ordinal)
            .Select(mod => new SettingsPage(mod.Id, mod.Configuration.Entries.Where(setting => setting.IsAvailable)
                .OrderBy(setting => setting.Id)
                .GroupBy(setting => (setting.Category, setting.Scope))
                .OrderBy(group => group.Key.Category, StringComparer.Ordinal).ThenBy(group => group.Key.Scope)
                .Select(group => new SettingsSection(group.Key.Category, group.Key.Scope, group.ToArray())).ToArray()))
            .Where(page => page.Sections.Length != 0).ToArray();

        internal static object ParseText(Setting setting, string text)
        {
            var type = setting.ValueType;
            if (type == typeof(string))
            {
                return text;
            }
            var culture = CultureInfo.InvariantCulture;
            if (type == typeof(int) && int.TryParse(text, NumberStyles.Integer, culture, out var integer))
            {
                return integer;
            }
            if (type == typeof(float) && float.TryParse(text, NumberStyles.Float, culture, out var single) && float.IsFinite(single))
            {
                return single;
            }
            if (type == typeof(double) && double.TryParse(text, NumberStyles.Float, culture, out var real) && double.IsFinite(real))
            {
                return real;
            }
            throw new FormatException(type == typeof(int) ? "Enter a whole number." : "Enter a number.");
        }

        internal static string Format(object value) => value switch
        {
            float single => single.ToString("R", CultureInfo.InvariantCulture),
            double real => real.ToString("R", CultureInfo.InvariantCulture),
            _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? ""
        };

        internal static void Save(Setting setting, object value) =>
            setting.Configuration.Apply(new Dictionary<Setting, object> { [setting] = value });
    }

    internal sealed record SettingsSection(string Category, SettingScope Scope, Setting[] Settings)
    {
        internal void Reset() => Settings[0].Configuration.Apply(Settings.Where(setting => setting.CanEdit)
            .ToDictionary(setting => setting, setting => setting.DefaultObject));
    }
}
