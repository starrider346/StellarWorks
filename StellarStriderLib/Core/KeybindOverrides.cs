using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;

namespace StellarStriderLib.Core
{
    internal sealed class KeybindOverrides
    {
        private readonly ConfigFile _file;
        private readonly Action<string> _warn;
        private readonly string _modId;

        internal KeybindOverrides(string modId, string path, Action<string> warn)
        {
            _modId = modId;
            _warn = warn;
            _file = new ConfigFile(path, warn, legacyPath: null);
        }

        internal string Read(string id, Func<string, bool> isValid)
        {
            if (!_file.Document.TryGetValue(id, out var token)) return null;
            if (token.Type == JTokenType.String && isValid((string)token)) return (string)token;
            _warn($"Invalid saved keybind for {_modId}:{id}. Using its registered default.");
            return null;
        }

        internal void Write(string id, string path)
        {
            if (_file.Document.TryGetValue(id, out var token) &&
                token.Type == JTokenType.String && (string)token == path)
                return;

            var document = (JObject)_file.Document.DeepClone();
            document[id] = path;
            _file.Write(document);
        }

        internal void Reset(IEnumerable<string> ids)
        {
            var document = (JObject)_file.Document.DeepClone();
            foreach (var id in ids) document.Remove(id);
            if (document.Count != _file.Document.Count) _file.Write(document);
        }
    }
}
