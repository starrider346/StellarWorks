using StellarWorks.API;
using StellarWorks.Gameplay;

namespace StellarWorks.Localization
{
    public readonly record struct LocalizedText(string Fallback, ContentId? Key = null)
    {
        public static implicit operator LocalizedText(string text) => new(text);
    }

    public sealed record LanguageChangedEvent(string PreviousLocale, string Locale);

    public sealed class ModLocalization
    {
        private readonly LocalizationService _service;
        private readonly string _owner;

        internal ModLocalization(LocalizationService service, string owner) => (_service, _owner) = (service, owner);

        public string Locale => _service.Locale;
        public ModEvent<LanguageChangedEvent> Changed => new(_service.Changed, _owner);

        public void SetDefaultLocale(string locale) => _service.SetDefault(_owner, locale);
        public LocalizedText Text(string key, string fallback) => new(fallback, new ContentId(_owner, key));
        public string Get(string key, string fallback) => _service.Resolve(Text(key, fallback));
        public string Format(string key, string fallback, params object?[] arguments) =>
            _service.Format(Text(key, fallback), arguments);
    }
}
