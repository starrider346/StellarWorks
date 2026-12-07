using StellarWorks.API;
using StellarWorks.Gameplay;

namespace StellarWorks.Localization
{
    /// <summary>Pairs display text with an optional lookup key.</summary>
    /// <param name="Fallback">The text to display when a translation is unavailable.</param>
    /// <param name="Key">The namespaced translation key, if supplied.</param>
    public readonly record struct LocalizedText(string Fallback, ContentId? Key = null)
    {
        /// <summary>Wraps literal text for use wherever a localized label is accepted.</summary>
        /// <param name="text">The text to display.</param>
        /// <returns>Display text with no translation key.</returns>
        public static implicit operator LocalizedText(string text) => new(text);
    }

    /// <summary>Reports a change in the local game language.</summary>
    /// <param name="PreviousLocale">The previous language tag.</param>
    /// <param name="Locale">The new language tag.</param>
    public sealed record LanguageChangedEvent(string PreviousLocale, string Locale);

    /// <summary>Resolves display text using translation assets owned by a mod.</summary>
    /// <remarks>Place locale dictionaries at <c>Localization/&lt;locale&gt;.json</c> under the mod's asset root.</remarks>
    public sealed class ModLocalization
    {
        private readonly LocalizationService _service;
        private readonly string _owner;

        internal ModLocalization(LocalizationService service, string owner) => (_service, _owner) = (service, owner);

        /// <summary>Gets the normalized tag for the active game language.</summary>
        public string Locale => _service.Locale;
        /// <summary>Gets the event raised after the local game language changes.</summary>
        public ModEvent<LanguageChangedEvent> Changed => new(_service.Changed, _owner);

        /// <summary>Sets the fallback language used when the active language has no translation.</summary>
        /// <param name="locale">A language tag such as <c>en</c> or <c>en-GB</c>.</param>
        /// <remarks>Set this on the game thread during mod initialization. The default locale is <c>en</c>.</remarks>
        /// <exception cref="ArgumentException">The language tag is invalid.</exception>
        /// <exception cref="InvalidOperationException">Initialization has ended or the call is on a different thread.</exception>
        public void SetDefaultLocale(string locale) => _service.SetDefault(_owner, locale);
        /// <summary>Creates a localizable text reference for use by framework UI.</summary>
        /// <param name="key">The mod-local translation key.</param>
        /// <param name="fallback">The text to use when translations are unavailable.</param>
        /// <returns>The key qualified with this mod's namespace and its fallback text.</returns>
        public LocalizedText Text(string key, string fallback) => new(fallback, new ContentId(_owner, key));
        /// <summary>Resolves a translation on the game thread.</summary>
        /// <param name="key">The mod-local translation key.</param>
        /// <param name="fallback">The text to use when translations are unavailable.</param>
        /// <returns>The first match from the active locale, its parent locales, or the mod's default locale and its parents. Returns the supplied fallback if no match exists.</returns>
        public string Get(string key, string fallback) => _service.Resolve(Text(key, fallback));
        /// <summary>Resolves and formats a translation on the game thread.</summary>
        /// <param name="key">The mod-local translation key.</param>
        /// <param name="fallback">The text or template to use when the translation is missing or invalid.</param>
        /// <param name="arguments">Values for positional placeholders such as <c>{0}</c>.</param>
        /// <returns>The formatted text using the active culture, or the literal fallback if its template is also invalid.</returns>
        public string Format(string key, string fallback, params object?[] arguments) =>
            _service.Format(Text(key, fallback), arguments);
    }
}
