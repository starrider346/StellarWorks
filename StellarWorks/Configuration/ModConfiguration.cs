using Newtonsoft.Json.Linq;
using StellarWorks.API;
using StellarWorks.Core;
using StellarWorks.Gameplay;

namespace StellarWorks.Configuration
{
    /// <summary>Registers typed settings and versioned configuration file migrations for a mod.</summary>
    public sealed class ModConfiguration
    {
        private readonly Framework _framework;
        private readonly string _owner;
        private readonly Dictionary<ContentId, Setting> _settings = new();
        private readonly Dictionary<SettingScope, ConfigurationFile> _files = new();
        private readonly Dictionary<int, Action<ConfigurationMigration>> _migrations = new();
        private int _schema = 1;
        private bool _applying;

        internal ModConfiguration(Framework framework, string owner)
        {
            (_framework, _owner) = (framework, owner);
            Stream = new(framework.Gameplay, "Configuration.Changed");
        }

        internal EventStream<SettingChangedEvent> Stream { get; }
        internal IEnumerable<Setting> Entries => _settings.Values;
        /// <summary>Gets the event raised after one of this mod's setting values changes.</summary>
        public ModEvent<SettingChangedEvent> Changed => new(Stream, _owner);

        /// <summary>Defines a typed setting under the mod's namespace during initialization.</summary>
        /// <typeparam name="T">A supported type. Use <see cref="bool"/>, <see cref="string"/>, <see cref="int"/>, <see cref="float"/>, <see cref="double"/> or an enum.</typeparam>
        /// <param name="id">The local setting ID, unique within the mod.</param>
        /// <param name="defaultValue">The fallback value, which must satisfy the setting's validation.</param>
        /// <param name="options">The setting metadata and validation. Omit to use client-local defaults.</param>
        /// <returns>The handle used to read or update the setting.</returns>
        /// <exception cref="ArgumentException">The type, local ID, options or default value is invalid.</exception>
        /// <exception cref="InvalidOperationException">The ID is in use, the mod reached its setting limit, registration is closed, or the call is on a different thread.</exception>
        public Setting<T> Define<T>(string id, T defaultValue, SettingOptions<T>? options = null)
        {
            CheckRegistration();
            options ??= new SettingOptions<T>();
            var type = typeof(T);
            var numeric = type == typeof(int) || type == typeof(float) || type == typeof(double);
            if (!numeric && type != typeof(bool) && type != typeof(string) && !type.IsEnum)
            {
                throw new ArgumentException($"Unsupported configuration type '{type.Name}'.");
            }
            if (!Enum.IsDefined(typeof(SettingScope), options.Scope) || options.MaximumLength is < 1 or > 4096 ||
                string.IsNullOrWhiteSpace(options.Category) || options.Category.Length > 80 ||
                options.Range is { } range && (!numeric || !double.IsFinite(range.Minimum) || !double.IsFinite(range.Maximum) ||
                    range.Minimum > range.Maximum))
            {
                throw new ArgumentException("Invalid setting metadata.", nameof(options));
            }
            var key = new ContentId(_owner, id);
            if (_settings.ContainsKey(key))
            {
                throw new InvalidOperationException($"Setting '{key}' already exists.");
            }
            if (_settings.Count >= 256)
            {
                throw new InvalidOperationException($"Mod '{_owner}' has reached its settings limit.");
            }
            var setting = new Setting<T>(this, key, defaultValue, options);
            _settings.Add(key, setting);
            return setting;
        }

        /// <summary>Sets the schema version used by this mod's configuration files.</summary>
        /// <param name="version">A positive version number. The default is 1.</param>
        /// <remarks>Declare this during initialization before reading or writing settings stored in configuration files.</remarks>
        /// <exception cref="InvalidOperationException">The version is invalid, the files have been accessed, or registration is unavailable.</exception>
        public void DefineSchema(int version)
        {
            CheckRegistration();
            if (version < 1 || _files.Count != 0)
            {
                throw new InvalidOperationException("Declare a positive schema before loading configuration.");
            }
            _schema = version;
        }

        /// <summary>Registers a one-version upgrade for this mod's configuration files.</summary>
        /// <param name="fromVersion">The positive schema version the callback upgrades from.</param>
        /// <param name="operation">The synchronous edit that upgrades the file from that version to the next.</param>
        /// <remarks>Register migrations during initialization before the configuration files are loaded.</remarks>
        /// <exception cref="ArgumentException">The version or callback is invalid, the version is already registered, or configuration files have been opened.</exception>
        public void RegisterMigration(int fromVersion, Action<ConfigurationMigration> operation)
        {
            CheckRegistration();
            if (operation == null || fromVersion < 1 || _files.Count != 0 || !_migrations.TryAdd(fromVersion, operation))
            {
                throw new ArgumentException("Register each positive migration version once before loading configuration.");
            }
        }

        internal bool Available(SettingScope scope)
        {
            _framework.CheckThread();
            return scope is SettingScope.ClientLocal or SettingScope.Startup || _framework.World is { Authority: true };
        }

        internal bool CanWrite(SettingScope scope) => Available(scope) && !_applying &&
            (scope is SettingScope.ClientLocal or SettingScope.Startup || _framework.World?.View.CanMutate == true) &&
            (scope == SettingScope.World || !FileFor(scope).Failed);

        internal void CheckReadable(SettingScope scope)
        {
            if (!Available(scope))
            {
                throw new InvalidOperationException($"{scope} configuration requires a local authoritative world.");
            }
        }

        internal JToken? Read(Setting setting) => setting.Scope == SettingScope.World
            ? _framework.World!.Storage.For(_owner, StellarWorks.Persistence.ScopeKey.World).Get<JToken?>("stellarworks.configuration." + setting.Id.Name, null)
            : FileFor(setting.Scope).Read(setting.Id.Name);

        internal void Apply(IReadOnlyDictionary<Setting, object> changes)
        {
            _framework.CheckThread();
            if (changes.Count == 0)
            {
                return;
            }
            var scope = changes.Keys.First().Scope;
            if (!CanWrite(scope))
            {
                throw new InvalidOperationException($"The {scope} settings are currently read-only.");
            }
            _applying = true;
            try
            {
                var encoded = new Dictionary<string, JToken>(StringComparer.Ordinal);
                var changed = new List<Setting>(changes.Count);
                foreach (var (setting, value) in changes)
                {
                    if (setting.Configuration != this || setting.Scope != scope || setting.IsReadOnly)
                    {
                        throw new InvalidOperationException("A settings edit must belong to one writable mod and scope.");
                    }
                    var previous = setting.Read(pending: true);
                    var token = setting.Encode(value);
                    if (Equals(previous, value))
                    {
                        continue;
                    }
                    encoded.Add(setting.Id.Name, token);
                    changed.Add(setting);
                }

                if (encoded.Count == 0)
                {
                    return;
                }
                WriteChanges(scope, encoded);
                foreach (var setting in changed)
                {
                    Stream.Publish(new SettingChangedEvent(setting, setting.RequiresRestart));
                }
            }
            finally
            {
                _applying = false;
            }
        }

        private void WriteChanges(SettingScope scope, Dictionary<string, JToken> encoded)
        {
            if (scope == SettingScope.World)
            {
                _framework.World!.Storage.For(_owner, StellarWorks.Persistence.ScopeKey.World).Batch(batch =>
            {
                foreach (var (key, value) in encoded)
                {
                    batch.Set("stellarworks.configuration." + key, value);
                }
            });
            }
            else
            {
                FileFor(scope).Write(encoded);
            }
        }

        private ConfigurationFile FileFor(SettingScope scope)
        {
            if (_files.TryGetValue(scope, out var found))
            {
                return found;
            }
            var fileName = scope switch
            {
                SettingScope.ClientLocal => "client.json",
                SettingScope.Server => "server.json",
                SettingScope.Startup => "startup.json",
                _ => throw new ArgumentOutOfRangeException(nameof(scope))
            };
            var file = new ConfigurationFile(Path.Combine(_framework.ConfigurationPath, _owner, fileName),
                scope, _schema, _migrations, Log);
            _files.Add(scope, file);
            return file;
        }

        internal void Log(string message) => _framework.Log($"[{_owner}] {message}");

        private void CheckRegistration()
        {
            _framework.CheckThread();
            if (_framework.Frozen)
            {
                throw new InvalidOperationException("Setting registration has closed.");
            }
        }
    }
}
