using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using StellarWorks.API;
using StellarWorks.Core;

namespace StellarWorks.Configuration
{
    /// <summary>Provides access to the values in one configuration file during a schema upgrade.</summary>
    /// <remarks>Use the migration only within the synchronous callback registered with <see cref="ModConfiguration.RegisterMigration"/>.</remarks>
    public sealed class ConfigurationMigration
    {
        private JObject? _values;
        internal ConfigurationMigration(SettingScope scope, JObject values) => (Scope, _values) = (scope, values);

        /// <summary>Gets the scope of the configuration file being migrated.</summary>
        public SettingScope Scope { get; }
        private JObject Values => _values ?? throw new InvalidOperationException("The configuration migration has ended.");

        /// <summary>Decodes a value by its local setting key.</summary>
        /// <typeparam name="T">The type to deserialize the value as.</typeparam>
        /// <param name="key">The mod-local setting ID.</param>
        /// <param name="fallback">The value to return when the key is absent.</param>
        /// <returns>The decoded value or the supplied fallback.</returns>
        public T Get<T>(string key, T fallback = default!) => Values[ContentId.Segment(key, nameof(key))] is { } value
            ? value.ToObject<T>(JsonData.Serializer())! : fallback;

        /// <summary>Serializes and stores a value under a local setting key.</summary>
        /// <typeparam name="T">The type of value being stored.</typeparam>
        /// <param name="key">The mod-local setting ID.</param>
        /// <param name="value">The value to store. A null value is stored as JSON null.</param>
        public void Set<T>(string key, T value) => Values[ContentId.Segment(key, nameof(key))] =
            value == null ? JValue.CreateNull() : JToken.FromObject(value, JsonData.Serializer());

        /// <summary>Removes a value from the file being migrated.</summary>
        /// <param name="key">The mod-local setting ID.</param>
        /// <returns><see langword="true"/> when an entry was removed.</returns>
        public bool Remove(string key) => Values.Remove(ContentId.Segment(key, nameof(key)));

        /// <summary>Moves a stored value to a new key if the source key exists.</summary>
        /// <param name="from">The current mod-local setting ID.</param>
        /// <param name="to">The new, unused mod-local setting ID.</param>
        /// <exception cref="InvalidDataException">The destination key already exists.</exception>
        public void Rename(string from, string to)
        {
            if (Values[ContentId.Segment(from, nameof(from))] is not { } value)
            {
                return;
            }
            ContentId.Segment(to, nameof(to));
            if (Values.ContainsKey(to))
            {
                throw new InvalidDataException($"Migration destination '{to}' already exists.");
            }
            Values.Remove(from);
            Values.Add(to, value);
        }

        internal void Close() => _values = null;
    }

    internal sealed class ConfigurationFile
    {
        private const int Limit = 256 * 1024;
        private static readonly UTF8Encoding Utf8 = new(false, true);
        private readonly string _path;
        private readonly int _schema;
        private JObject _values = new();

        internal ConfigurationFile(string path, SettingScope scope, int schema, IReadOnlyDictionary<int, Action<ConfigurationMigration>> upgrades,
            Action<string> log)
        {
            (_path, _schema) = (path, schema);
            try
            {
                CheckLinks(path);
                if (!File.Exists(path))
                {
                    return;
                }
                using var buffer = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (buffer.Length > Limit)
                {
                    throw new InvalidDataException("The file exceeds 256 KiB.");
                }
                using var reader = new StreamReader(buffer, Utf8);
                var text = new char[Limit + 1];
                var count = reader.ReadBlock(text, 0, text.Length);
                buffer.Dispose();
                if (count > Limit)
                {
                    throw new InvalidDataException("The file exceeds 256 KiB.");
                }
                var document = JsonData.ParseObject(new string(text, 0, count));
                if (document.Count != 2 || document["schemaVersion"] is not { Type: JTokenType.Integer } version ||
                    (long)version is < 1 or > int.MaxValue || document["values"] is not JObject values)
                {
                    throw new InvalidDataException("Expected schemaVersion and values.");
                }
                var previous = (int)version;
                if (previous > schema)
                {
                    throw new InvalidDataException($"This file uses newer schema {previous}.");
                }
                Validate(values);
                var edit = new ConfigurationMigration(scope, values);
                try
                {
                    for (var number = previous; number < schema; number++)
                    {
                        if (!upgrades.TryGetValue(number, out var upgrade))
                        {
                            throw new InvalidDataException($"No configuration migration from version {number}.");
                        }
                        upgrade(edit);
                    }
                }
                finally
                {
                    edit.Close();
                }
                if (previous != schema)
                {
                    Save(values);
                }
                _values = values;
            }
            catch (Exception error)
            {
                Failed = true;
                log($"Using defaults for '{path}'. Correct the file and restart to enable writes. {error.Message}");
            }
        }

        internal bool Failed { get; }
        internal JToken? Read(string key) => _values[key];

        internal void Write(IReadOnlyDictionary<string, JToken> values)
        {
            if (Failed)
            {
                throw new InvalidOperationException("Resolve the configuration file error before saving changes.");
            }
            var next = (JObject)_values.DeepClone();
            foreach (var (key, value) in values)
            {
                next[key] = value;
            }
            Save(next);
            _values = next;
        }

        internal void Remove(IEnumerable<string> keys)
        {
            var next = (JObject)_values.DeepClone();
            foreach (var key in keys)
            {
                next.Remove(key);
            }
            if (next.Count != _values.Count)
            {
                Save(next);
                _values = next;
            }
        }

        private void Save(JObject values)
        {
            Validate(values);
            var document = new JObject { ["schemaVersion"] = _schema, ["values"] = JsonData.Canonical(values) };
            var bytes = Utf8.GetBytes(document.ToString(Formatting.Indented) + "\n");
            if (bytes.Length > Limit)
            {
                throw new InvalidDataException("Configuration exceeds 256 KiB.");
            }
            CheckLinks(_path);
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var file = File.Open(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    file.Write(bytes, 0, bytes.Length);
                    file.Flush(flushToDisk: true);
                }
                if (File.Exists(_path))
                {
                    File.Replace(temporary, _path, null);
                }
                else
                {
                    File.Move(temporary, _path);
                }
            }
            finally
            {
                if (File.Exists(temporary))
                {
                    File.Delete(temporary);
                }
            }
        }

        private static void Validate(JObject values)
        {
            if (values.Count > 512)
            {
                throw new InvalidDataException("At most 512 keys can be retained in a configuration file.");
            }
            foreach (var property in values.Properties())
            {
                ContentId.Segment(property.Name, nameof(property.Name));
            }
        }

        private static void CheckLinks(string path)
        {
            for (var depth = 0; depth < 3; depth++)
            {
                if ((File.Exists(path) || Directory.Exists(path)) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                {
                    throw new InvalidDataException($"Configuration path '{path}' is a link.");
                }
                path = Path.GetDirectoryName(path)!;
            }
        }
    }
}
