using Newtonsoft.Json.Linq;
using StellarWorks.API;
using StellarWorks.Core;
using StellarWorks.Localization;

namespace StellarWorks.Configuration
{
    /// <summary>Selects where a setting is stored and when it can be used.</summary>
    public enum SettingScope
    {
        /// <summary>Stored in the local configuration and available outside a world.</summary>
        ClientLocal,

        /// <summary>Stored across worlds on the host and available from an authoritative world session.</summary>
        Server,

        /// <summary>Stored with the current authoritative world.</summary>
        World,

        /// <summary>Stored locally. After the first read, changes take effect on the next game launch.</summary>
        Startup
    }

    /// <summary>Defines inclusive minimum and maximum values for a numeric setting.</summary>
    /// <param name="Minimum">The lowest accepted value.</param>
    /// <param name="Maximum">The highest accepted value.</param>
    public readonly record struct SettingRange(double Minimum, double Maximum);

    /// <summary>Describes how a typed setting is displayed, stored and validated.</summary>
    /// <typeparam name="T">The setting's value type.</typeparam>
    public sealed record SettingOptions<T>
    {
        /// <summary>Gets or sets the label shown for the setting. The default label is the setting's local ID.</summary>
        public LocalizedText DisplayName { get; init; }
        /// <summary>Gets or sets the localized description shown for the setting.</summary>
        public LocalizedText Description { get; init; }
        /// <summary>Gets or sets the group label for the setting. Defaults to <c>General</c>.</summary>
        public string Category { get; init; } = "General";
        /// <summary>Gets or sets the storage and access scope. Defaults to <see cref="SettingScope.ClientLocal"/>.</summary>
        public SettingScope Scope { get; init; }
        /// <summary>Gets or sets the optional inclusive bounds for a numeric value.</summary>
        public SettingRange? Range { get; init; }
        /// <summary>Gets or sets the maximum number of characters accepted for a string setting. Defaults to 256.</summary>
        public int MaximumLength { get; init; } = 256;
        /// <summary>Gets or sets whether callers may only read this setting.</summary>
        public bool ReadOnly { get; init; }
        /// <summary>Gets or sets custom validation. Return <see langword="null"/> to accept the value or a reason to reject it.</summary>
        public Func<T, string?>? Validate { get; init; }
    }

    /// <summary>Reports a setting change after its value has been stored.</summary>
    /// <param name="Setting">The setting that changed.</param>
    /// <param name="RequiresRestart">Whether the new stored value takes effect after a restart.</param>
    public sealed record SettingChangedEvent(Setting Setting, bool RequiresRestart);

    /// <summary>Exposes the common metadata and operations of a mod setting.</summary>
    public abstract class Setting
    {
        private protected Setting(ModConfiguration configuration, ContentId id, LocalizedText title, LocalizedText description,
            string category, SettingScope scope, SettingRange? range, int maximumLength, bool readOnly)
        {
            Configuration = configuration;
            Id = id;
            DisplayName = title.Fallback == null && title.Key == null ? new LocalizedText(id.Name) : title;
            Description = description;
            Category = category;
            Scope = scope;
            Range = range;
            MaximumLength = maximumLength;
            IsReadOnly = readOnly;
        }

        internal ModConfiguration Configuration { get; }
        /// <summary>Gets the namespaced setting ID.</summary>
        public ContentId Id { get; }
        /// <summary>Gets the localized label for this setting.</summary>
        public LocalizedText DisplayName { get; }
        /// <summary>Gets the localized description of the setting.</summary>
        public LocalizedText Description { get; }
        /// <summary>Gets the group label under which the setting appears.</summary>
        public string Category { get; }
        /// <summary>Gets the setting's storage and access scope.</summary>
        public SettingScope Scope { get; }
        /// <summary>Gets the inclusive numeric bounds when supplied.</summary>
        public SettingRange? Range { get; }
        /// <summary>Gets the maximum permitted string length.</summary>
        public int MaximumLength { get; }
        /// <summary>Gets whether the setting was defined as read-only.</summary>
        public bool IsReadOnly { get; }
        /// <summary>Gets whether this setting uses startup semantics.</summary>
        public bool RequiresRestart => Scope == SettingScope.Startup;
        /// <summary>Gets whether the setting can be read in the current session.</summary>
        public bool IsAvailable => Configuration.Available(Scope);
        /// <summary>Gets whether this setting can currently be edited on the game thread.</summary>
        public bool CanEdit => IsAvailable && !IsReadOnly && Configuration.CanWrite(Scope);

        /// <summary>Stores the registered default value for this setting.</summary>
        /// <exception cref="InvalidOperationException">The setting is currently read-only or unavailable, or the call is on a different thread.</exception>
        public void Reset() => Configuration.Apply(new Dictionary<Setting, object> { [this] = DefaultObject });

        internal abstract Type ValueType { get; }
        internal abstract object DefaultObject { get; }
        internal abstract object Read(bool pending);
        internal abstract JToken Encode(object value);
    }

    /// <summary>Provides read and write access to a setting of a specific type.</summary>
    /// <typeparam name="T">The registered value type.</typeparam>
    public sealed class Setting<T> : Setting
    {
        private readonly SettingOptions<T> _options;
        private T _startup = default!;
        private bool _startupRead;
        private bool _reportedInvalid;
        private JToken? _cached;
        private T _cachedValue = default!;

        internal Setting(ModConfiguration configuration, ContentId id, T value, SettingOptions<T> options)
            : base(configuration, id, options.DisplayName, options.Description, options.Category, options.Scope, options.Range,
                options.MaximumLength, options.ReadOnly)
        {
            _options = options;
            DefaultValue = value;
            Validate(value);
        }

        /// <summary>Gets the value used when a valid stored value is unavailable.</summary>
        public T DefaultValue { get; }
        /// <summary>Gets the effective value. A startup setting keeps the value read at its first access.</summary>
        /// <exception cref="InvalidOperationException">The scope is unavailable or the call is on a different thread.</exception>
        public T Value => (T)Read(pending: false);
        /// <summary>Gets the stored value, including changes to startup settings that will take effect after restart.</summary>
        /// <exception cref="InvalidOperationException">The scope is unavailable or the call is on a different thread.</exception>
        public T PendingValue => (T)Read(pending: true);

        /// <summary>Validates and stores a new value for this setting.</summary>
        /// <param name="value">The value to store.</param>
        /// <remarks>For startup settings, the new value is exposed through <see cref="PendingValue"/> until restart.</remarks>
        /// <exception cref="ArgumentException"><paramref name="value"/> fails validation.</exception>
        /// <exception cref="InvalidOperationException">The setting is currently read-only or unavailable, or the call is on a different thread.</exception>
        public void Set(T value) => Configuration.Apply(new Dictionary<Setting, object> { [this] = value! });

        internal override Type ValueType => typeof(T);
        internal override object DefaultObject => DefaultValue!;

        internal override object Read(bool pending)
        {
            Configuration.CheckReadable(Scope);
            if (RequiresRestart && !_startupRead)
            {
                _startup = ReadStored();
                _startupRead = true;
            }
            return RequiresRestart && !pending ? _startup! : ReadStored()!;
        }

        private T ReadStored()
        {
            var token = Configuration.Read(this);
            if (token == null)
            {
                return DefaultValue;
            }
            if (ReferenceEquals(token, _cached))
            {
                return _cachedValue;
            }
            try
            {
                var validType = typeof(T) == typeof(bool) ? token.Type == JTokenType.Boolean :
                    typeof(T) == typeof(string) ? token.Type == JTokenType.String :
                    typeof(T) == typeof(int) ? token.Type == JTokenType.Integer :
                    typeof(T).IsEnum ? token.Type == JTokenType.String : token.Type is JTokenType.Float or JTokenType.Integer;
                if (!validType)
                {
                    throw new InvalidDataException($"Expected a {typeof(T).Name} value.");
                }
                var value = typeof(T).IsEnum ? (T)Enum.Parse(typeof(T), (string)token!, ignoreCase: false) :
                    token.ToObject<T>(JsonData.Serializer())!;
                Validate(value);
                _cached = token;
                return _cachedValue = value;
            }
            catch (Exception error)
            {
                if (!_reportedInvalid)
                {
                    _reportedInvalid = true;
                    Configuration.Log($"Setting '{Id}' used its default. {error.Message}");
                }
                _cached = token;
                return _cachedValue = DefaultValue;
            }
        }

        internal override JToken Encode(object value)
        {
            if (value is not T typed)
            {
                throw new ArgumentException($"Setting '{Id}' needs a {typeof(T).Name} value.");
            }
            Validate(typed);
            return new JValue(typeof(T).IsEnum ? value.ToString() : value);
        }

        private void Validate(T value)
        {
            if (value == null || value is string text && text.Length > MaximumLength ||
                typeof(T).IsEnum && !Enum.IsDefined(typeof(T), value))
            {
                throw new ArgumentException($"Setting '{Id}' has an invalid value.");
            }
            double? number = value switch { int integer => integer, float single => single, double real => real, _ => null };
            if (number.HasValue && (!double.IsFinite(number.Value) ||
                Range is { } range && (number < range.Minimum || number > range.Maximum)))
            {
                throw new ArgumentOutOfRangeException(nameof(value), $"Setting '{Id}' must be finite and within its range.");
            }
            if (_options.Validate?.Invoke(value) is { } error)
            {
                throw new ArgumentException($"Setting '{Id}': {error}");
            }
        }
    }
}
