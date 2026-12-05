using StellarWorks.API;
using StellarWorks.Gameplay;
using StellarWorks.Localization;

namespace StellarWorks.Input
{
    [Flags]
    public enum InputContext { Title = 1, Gameplay = 2, Interface = 4, Modal = 8, Any = 15 }

    [Flags]
    public enum KeyModifiers { None = 0, Ctrl = 1, Alt = 2, Shift = 4 }

    public readonly record struct KeyChord
    {
        private static readonly HashSet<string> Named = new(StringComparer.OrdinalIgnoreCase)
        {
            "Backquote", "Minus", "Equals", "LeftBracket", "RightBracket", "Backslash", "Semicolon", "Quote",
            "Comma", "Period", "Slash", "Insert", "Home", "End", "PageUp", "PageDown", "Delete", "Space"
        };

        private KeyChord(string key, KeyModifiers modifiers) => (Key, Modifiers) = (key, modifiers);
        public string? Key { get; }
        public KeyModifiers Modifiers { get; }
        public bool IsBound => Key != null;

        public static KeyChord Parse(string? text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return default;
            }
            if (text!.Length > 40)
            {
                throw new FormatException("The shortcut exceeds 40 characters.");
            }
            var pieces = text.Split('+');
            var modifiers = KeyModifiers.None;
            for (var index = 0; index < pieces.Length - 1; index++)
            {
                var flag = pieces[index].Trim().ToLowerInvariant() switch
                {
                    "ctrl" => KeyModifiers.Ctrl,
                    "alt" => KeyModifiers.Alt,
                    "shift" => KeyModifiers.Shift,
                    _ => throw new FormatException("Use Ctrl, Alt or Shift before the key.")
                };
                if ((modifiers & flag) != 0)
                {
                    throw new FormatException("A shortcut cannot repeat a modifier.");
                }
                modifiers |= flag;
            }
            var part = pieces[pieces.Length - 1].Trim();
            var upper = part.ToUpperInvariant();
            if (upper.Length == 1 && upper[0] is >= 'A' and <= 'Z')
            {
                return new(upper, modifiers);
            }
            if (upper.Length == 1 && upper[0] is >= '0' and <= '9')
            {
                return new("Digit" + upper, modifiers);
            }
            if (part.Length == 6 && part.StartsWith("Digit", StringComparison.OrdinalIgnoreCase) && part[5] is >= '0' and <= '9')
            {
                return new("Digit" + part[5], modifiers);
            }
            if (upper.Length is 2 or 3 && upper[0] == 'F' && int.TryParse(upper.Substring(1), out var function) &&
                function is >= 1 and <= 12 && upper == $"F{function}")
            {
                return new(upper, modifiers);
            }
            if (Named.TryGetValue(part, out var named))
            {
                return new(named, modifiers);
            }
            throw new FormatException($"Unsupported or reserved shortcut key '{part}'.");
        }

        public override string ToString() => Key == null ? "" :
            (Modifiers.HasFlag(KeyModifiers.Ctrl) ? "Ctrl+" : "") +
            (Modifiers.HasFlag(KeyModifiers.Alt) ? "Alt+" : "") +
            (Modifiers.HasFlag(KeyModifiers.Shift) ? "Shift+" : "") + Key;
    }

    public sealed record InputActionDefinition(LocalizedText DisplayName, KeyChord DefaultBinding)
    {
        public InputContext Contexts { get; init; } = InputContext.Gameplay;
        public bool AllowDuringTextEntry { get; init; }
    }

    public sealed record InputActionEvent(ModInputAction Action);
    public sealed record BindingChangedEvent(ModInputAction Action, KeyChord Previous, KeyChord Binding);

    public sealed class ModInputAction
    {
        private readonly InputService _service;
        internal KeyChord CurrentBinding;
        private bool _enabled = true;
        internal readonly EventStream<InputActionEvent> PressedStream;
        internal readonly EventStream<InputActionEvent> ReleasedStream;
        internal readonly EventStream<BindingChangedEvent> ChangedStream;

        internal ModInputAction(InputService service, ContentId id, InputActionDefinition definition, KeyChord binding)
        {
            (_service, Id, Definition, CurrentBinding) = (service, id, definition, binding);
            PressedStream = new(service.Gameplay, id + ".Pressed");
            ReleasedStream = new(service.Gameplay, id + ".Released");
            ChangedStream = new(service.Gameplay, id + ".BindingChanged");
        }

        public ContentId Id { get; }
        public InputActionDefinition Definition { get; }
        public KeyChord Binding => CurrentBinding;
        public bool IsHeld { get; internal set; }
        public bool IsEnabled
        {
            get => _enabled;
            set
            {
                _service.Gameplay.CheckThread();
                _enabled = value;
                if (!value)
                {
                    _service.Release(this);
                }
            }
        }

        public ModEvent<InputActionEvent> Pressed => new(PressedStream, Id.Owner);
        public ModEvent<InputActionEvent> Released => new(ReleasedStream, Id.Owner);
        public ModEvent<BindingChangedEvent> BindingChanged => new(ChangedStream, Id.Owner);

        public void Rebind(KeyChord binding) => _service.Rebind(this, binding);
        public void ResetBinding() => Rebind(Definition.DefaultBinding);
        public string? FindConflict(KeyChord binding) => _service.FindConflict(this, binding);
    }

    public sealed class ModInput
    {
        private readonly InputService _service;
        private readonly string _owner;
        internal ModInput(InputService service, string owner) => (_service, _owner) = (service, owner);

        public ModInputAction RegisterAction(string id, InputActionDefinition definition) =>
            _service.Register(new ContentId(_owner, id), definition);
    }
}
