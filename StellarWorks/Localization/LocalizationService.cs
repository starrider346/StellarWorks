using System.Globalization;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using StellarWorks.API;
using StellarWorks.Assets;
using StellarWorks.Core;
using StellarWorks.Gameplay;

namespace StellarWorks.Localization
{
    internal sealed class LocalizationService
    {
        private static readonly Regex LocalePattern = new(@"\A[A-Za-z]{2,8}(?:-[A-Za-z0-9]{1,8}){0,3}\z", RegexOptions.CultureInvariant);
        private static readonly Regex Placeholder = new(@"\{\{|\}\}|\{[0-9]{1,2}\}", RegexOptions.CultureInvariant);
        private readonly Framework _framework;
        private readonly Dictionary<string, string> _defaults = new(StringComparer.Ordinal);
        private readonly Dictionary<(string Owner, string Locale), Dictionary<string, string>> _translations = new();
        private readonly HashSet<(ContentId Key, string Locale, string Problem)> _reported = new();

        internal LocalizationService(Framework framework)
        {
            _framework = framework;
            Changed = new(framework.Gameplay, "Localization.Changed");
        }

        internal string Locale { get; private set; } = "en";
        internal EventStream<LanguageChangedEvent> Changed { get; }
        internal int Revision { get; private set; }

        internal static bool IsContentKey(string? key)
        {
            if (key == null)
            {
                return true;
            }
            var split = key.IndexOf('/');
            if (split >= 0)
            {
                return split > 0 && key.Length <= 256 && split < key.Length - 1 && !key.Any(char.IsControl);
            }
            try
            {
                ContentId.Segment(key, nameof(key));
                return true;
            }
            catch (ArgumentException)
            {
                return false;
            }
        }

        internal static string Normalize(string locale)
        {
            if (locale == null || !LocalePattern.IsMatch(locale))
            {
                throw new ArgumentException("Use a language tag such as en, en-GB or zh-Hant.", nameof(locale));
            }
            var segments = locale.Split('-');
            segments[0] = segments[0].ToLowerInvariant();
            for (var i = 1; i < segments.Length; i++)
            {
                var segment = segments[i];
                segments[i] = segment.Length == 2 ? segment.ToUpperInvariant() : segment.Length == 4
                    ? char.ToUpperInvariant(segment[0]) + segment.Substring(1).ToLowerInvariant()
                    : segment.ToLowerInvariant();
            }
            return string.Join("-", segments);
        }

        internal void SetDefault(string owner, string locale)
        {
            _framework.CheckThread();
            if (_framework.Frozen)
            {
                throw new InvalidOperationException("Default locales are configured during initialization.");
            }
            _defaults[owner] = Normalize(locale);
            Revision++;
        }

        internal void Change(string locale)
        {
            _framework.CheckThread();
            locale = Normalize(locale);
            if (locale == Locale)
            {
                return;
            }
            var previous = Locale;
            Locale = locale;
            Revision++;
            Changed.Publish(new LanguageChangedEvent(previous, locale));
        }

        internal string Resolve(LocalizedText text)
        {
            _framework.CheckThread();
            if (text.Key is not { } id)
            {
                return text.Fallback ?? "";
            }
            var defaultLocale = _defaults.TryGetValue(id.Owner, out var fallback) ? fallback : "en";
            return Find(id, Locale) ?? (defaultLocale == Locale ? null : Find(id, defaultLocale)) ?? Missing(id, text.Fallback);
        }

        private string Missing(ContentId id, string? fallback)
        {
            Report(id, "missing translation");
            return fallback ?? "";
        }

        private string? Find(ContentId id, string locale)
        {
            while (true)
            {
                if (Load(id.Owner, locale).TryGetValue(id.Name, out var found))
                {
                    return found;
                }
                var split = locale.LastIndexOf('-');
                if (split < 0)
                {
                    return null;
                }
                locale = locale.Substring(0, split);
            }
        }

        private Dictionary<string, string> Load(string owner, string locale)
        {
            if (_translations.TryGetValue((owner, locale), out var cached))
            {
                return cached;
            }
            var values = new Dictionary<string, string>(StringComparer.Ordinal);
            var asset = new AssetReference(owner, $"Localization/{locale}.json");
            if (owner != "stellarworks")
            {
                try
                {
                    var data = JsonData.ParseObject(_framework.Paths.ReadJson(asset));
                    if (data.Count > 4096)
                    {
                        throw new InvalidDataException("A locale supports up to 4096 entries.");
                    }
                    foreach (var property in data.Properties())
                    {
                        var key = ContentId.Segment(property.Name, nameof(property.Name));
                        if (property.Value.Type != JTokenType.String ||
                            (string?)property.Value is not { Length: <= 4096 } value)
                        {
                            throw new InvalidDataException($"Translation '{key}' must be a string of at most 4096 characters.");
                        }
                        values.Add(key, value);
                    }
                }
                catch (FileNotFoundException) { }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or
                    Newtonsoft.Json.JsonException or ArgumentException)
                {
                    values.Clear();
                    _framework.Log($"Could not load translations '{asset}'. {error.Message}");
                }
            }
            _translations.Add((owner, locale), values);
            return values;
        }

        internal string Format(LocalizedText text, object?[] arguments)
        {
            var translated = Resolve(text);
            try
            {
                return FormatTemplate(translated, arguments);
            }
            catch (FormatException)
            {
                if (text.Key is { } id)
                {
                    Report(id, "invalid format");
                }
                try
                {
                    return FormatTemplate(text.Fallback ?? "", arguments);
                }
                catch (FormatException)
                {
                    return text.Fallback ?? "";
                }
            }
        }

        private string FormatTemplate(string text, object?[] arguments)
        {
            var remainder = Placeholder.Replace(text, "");
            if (remainder.IndexOfAny(new[] { '{', '}' }) >= 0)
            {
                throw new FormatException("Use positional placeholders and escaped braces.");
            }
            CultureInfo culture;
            try
            {
                culture = CultureInfo.GetCultureInfo(Locale);
            }
            catch (CultureNotFoundException)
            {
                culture = CultureInfo.InvariantCulture;
            }
            return string.Format(culture, text, arguments);
        }

        private void Report(ContentId id, string problem)
        {
            if (_reported.Count < 1024 && _reported.Add((id, Locale, problem)))
            {
                _framework.Log($"Localization '{id}' for '{Locale}' has a {problem}. Using fallback text.");
            }
        }
    }
}
