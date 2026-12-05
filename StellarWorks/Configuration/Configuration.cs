using Newtonsoft.Json.Linq;
using StellarWorks.API;
using StellarWorks.Core;
using StellarWorks.Localization;

namespace StellarWorks.Configuration
{
    public enum SettingScope { ClientLocal, Server, World, Startup }

    public readonly record struct SettingRange(double Minimum, double Maximum);

    public sealed record SettingOptions<T>
    {
        public LocalizedText DisplayName { get; init; }
        public LocalizedText Description { get; init; }
        public string Category { get; init; } = "General";
        public SettingScope Scope { get; init; }
        public SettingRange? Range { get; init; }
        public int MaximumLength { get; init; } = 256;
        public bool ReadOnly { get; init; }
        public Func<T, string?>? Validate { get; init; }
    }

    public sealed record SettingChangedEvent(Setting Setting, bool RequiresRestart);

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
        public ContentId Id { get; }
        public LocalizedText DisplayName { get; }
        public LocalizedText Description { get; }
        public string Category { get; }
        public SettingScope Scope { get; }
        public SettingRange? Range { get; }
        public int MaximumLength { get; }
        public bool IsReadOnly { get; }
        public bool RequiresRestart => Scope == SettingScope.Startup;
        public bool IsAvailable => Configuration.Available(Scope);
        public bool CanEdit => IsAvailable && !IsReadOnly && Configuration.CanWrite(Scope);

        public void Reset() => Configuration.Apply(new Dictionary<Setting, object> { [this] = DefaultObject });

        internal abstract Type ValueType { get; }
        internal abstract object DefaultObject { get; }
        internal abstract object Read(bool pending);
        internal abstract JToken Encode(object value);
    }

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

        public T DefaultValue { get; }
        public T Value => (T)Read(pending: false);
        public T PendingValue => (T)Read(pending: true);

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
