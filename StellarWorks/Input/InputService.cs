using StellarWorks.API;
using StellarWorks.Configuration;
using StellarWorks.Core;
using StellarWorks.Gameplay;

namespace StellarWorks.Input
{
    internal readonly record struct KeySample(bool Pressed, bool Held);

    internal sealed class InputService : IDisposable
    {
        private readonly Framework _framework;
        private readonly SortedDictionary<ContentId, ModInputAction> _actions = new();
        private readonly Dictionary<string, ConfigurationFile> _files = new(StringComparer.Ordinal);
        private static readonly Dictionary<int, Action<ConfigurationMigration>> NoMigrations = new();

        internal InputService(Framework framework) => _framework = framework;
        internal GameplayServices Gameplay => _framework.Gameplay;
        internal IEnumerable<ModInputAction> Actions => _actions.Values;
        internal Func<KeyChord, bool>? NativeConflict { get; set; }
        internal Func<KeyChord, bool>? NativeConsumes { get; set; }

        internal ModInputAction Register(ContentId id, InputActionDefinition definition)
        {
            Gameplay.CheckThread();
            if (_framework.Frozen)
            {
                throw new InvalidOperationException("Input registration has closed.");
            }
            if (definition == null || definition.Contexts == 0 || (definition.Contexts & ~InputContext.Any) != 0)
            {
                throw new ArgumentException("Choose a valid input context.", nameof(definition));
            }
            if (_actions.ContainsKey(id) || _actions.Count >= 256)
            {
                throw new InvalidOperationException($"Input action '{id}' is a duplicate or the registry is full.");
            }
            var overlap = _actions.Values.FirstOrDefault(action => action.Definition.DefaultBinding == definition.DefaultBinding &&
                definition.DefaultBinding.IsBound && (action.Definition.Contexts & definition.Contexts) != 0);
            if (overlap != null)
            {
                throw new InvalidOperationException($"Default binding '{definition.DefaultBinding}' conflicts with '{overlap.Id}'.");
            }
            var binding = definition.DefaultBinding;
            if (FileFor(id.Owner).Read(id.Name) is { } stored)
            {
                try
                {
                    if (stored.Type != Newtonsoft.Json.Linq.JTokenType.String)
                    {
                        throw new FormatException("Expected a string.");
                    }
                    binding = KeyChord.Parse((string?)stored);
                }
                catch (FormatException error)
                {
                    Gameplay.Log($"Input action '{id}' used its default. {error.Message}");
                }
            }
            var created = new ModInputAction(this, id, definition, binding);
            _actions.Add(id, created);
            return created;
        }

        internal string? FindConflict(ModInputAction action, KeyChord binding)
        {
            Gameplay.CheckThread();
            if (!binding.IsBound)
            {
                return null;
            }
            var conflict = _actions.Values.FirstOrDefault(other => other != action && other.Binding == binding &&
                (other.Definition.Contexts & action.Definition.Contexts) != 0);
            if (conflict != null)
            {
                return $"Shortcut '{binding}' is also used by '{conflict.Id}'.";
            }
            return NativeConflict?.Invoke(binding) == true
                ? $"Shortcut '{binding}' overlaps a native gameplay binding." : null;
        }

        internal void Rebind(ModInputAction action, KeyChord binding)
        {
            Gameplay.CheckThread();
            var previous = action.Binding;
            if (previous == binding)
            {
                return;
            }
            if (FindConflict(action, binding) is { } conflict)
            {
                throw new InvalidOperationException(conflict);
            }
            FileFor(action.Id.Owner).Write(new Dictionary<string, Newtonsoft.Json.Linq.JToken>
                { [action.Id.Name] = new Newtonsoft.Json.Linq.JValue(binding.ToString()) });
            Release(action);
            action.CurrentBinding = binding;
            action.ChangedStream.Publish(new BindingChangedEvent(action, previous, binding));
        }

        internal void ResetBindings()
        {
            Gameplay.CheckThread();
            var changes = new List<BindingChangedEvent>();
            foreach (var group in _actions.Values.GroupBy(action => action.Id.Owner))
            {
                try
                {
                    FileFor(group.Key).Remove(group.Select(action => action.Id.Name));
                }
                catch (Exception error)
                {
                    Gameplay.Log($"Could not reset keybindings for '{group.Key}'. {error}");
                    continue;
                }

                foreach (var action in group)
                {
                    var previous = action.Binding;
                    var binding = action.Definition.DefaultBinding;
                    if (previous != binding)
                    {
                        action.CurrentBinding = binding;
                        changes.Add(new BindingChangedEvent(action, previous, binding));
                    }
                }
            }

            foreach (var change in changes)
            {
                Release(change.Action);
                change.Action.ChangedStream.Publish(change);
            }
        }

        internal void Poll(InputContext context, bool textFocus, Func<KeyChord, KeySample> sample, bool capturingBinding = false)
        {
            Gameplay.CheckThread();
            if (capturingBinding)
            {
                ReleaseAll();
                return;
            }
            foreach (var action in _actions.Values)
            {
                if (!action.IsEnabled || !action.Binding.IsBound || (action.Definition.Contexts & context) == 0 ||
                    textFocus && !action.Definition.AllowDuringTextEntry)
                {
                    Release(action);
                    continue;
                }
                var value = sample(action.Binding);
                if (!value.Held)
                {
                    Release(action);
                    continue;
                }
                if (!value.Pressed || action.IsHeld || NativeConsumes?.Invoke(action.Binding) == true ||
                    HasEarlierBinding(action, context))
                {
                    continue;
                }
                action.IsHeld = true;
                if (action.PressedStream.Any)
                {
                    action.PressedStream.Publish(new InputActionEvent(action));
                }
            }
        }

        private bool HasEarlierBinding(ModInputAction action, InputContext context)
        {
            foreach (var other in _actions.Values)
            {
                if (other == action)
                {
                    return false;
                }
                if (other.IsEnabled && other.Binding == action.Binding && (other.Definition.Contexts & context) != 0)
                {
                    return true;
                }
            }
            return false;
        }

        internal void Release(ModInputAction action)
        {
            if (!action.IsHeld)
            {
                return;
            }
            action.IsHeld = false;
            if (action.ReleasedStream.Any)
            {
                action.ReleasedStream.Publish(new InputActionEvent(action));
            }
        }

        private ConfigurationFile FileFor(string owner)
        {
            if (!_files.TryGetValue(owner, out var file))
            {
                file = new ConfigurationFile(Path.Combine(_framework.ConfigurationPath, owner, "bindings.json"),
                    SettingScope.ClientLocal, 1, NoMigrations, Gameplay.Log);
                _files.Add(owner, file);
            }
            return file;
        }

        internal void ReleaseAll()
        {
            foreach (var action in _actions.Values)
            {
                Release(action);
            }
        }

        public void Dispose()
        {
            ReleaseAll();
            NativeConflict = null;
            NativeConsumes = null;
            _actions.Clear();
            _files.Clear();
        }
    }
}
