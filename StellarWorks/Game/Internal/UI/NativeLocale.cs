using StellarWorks.Core;
using UnityEngine.Localization;
using UnityEngine.Localization.Settings;

namespace StellarWorks.Game.Internal.UI
{
    internal sealed class NativeLocale : IDisposable
    {
        private readonly Framework _framework;

        internal NativeLocale(Framework framework)
        {
            _framework = framework;
            LocalizationSettings.SelectedLocaleChanged += Changed;
        }

        private void Changed(Locale locale)
        {
            try
            {
                if (locale != null)
                {
                    _framework.Localization.Change(locale.Identifier.Code);
                }
            }
            catch (Exception error)
            {
                _framework.Log($"Could not apply the selected native locale. {error.Message}");
            }
        }

        public void Dispose() => LocalizationSettings.SelectedLocaleChanged -= Changed;
    }
}
