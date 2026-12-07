using StellarWorks.API;
using StellarWorks.Gameplay;
using StellarWorks.Localization;

namespace StellarWorks.Input
{
    /// <summary>Selects the local input contexts where an action can run.</summary>
    [Flags]
    public enum InputContext
    {
        /// <summary>The title screen.</summary>
        Title = 1,

        /// <summary>Active gameplay.</summary>
        Gameplay = 2,

        /// <summary>An open game menu or options screen.</summary>
        Interface = 4,

        /// <summary>A modal interface context.</summary>
        Modal = 8,

        /// <summary>All defined context flags.</summary>
        Any = 15
    }

    /// <summary>Represents the modifier keys of a shortcut.</summary>
    [Flags]
    public enum KeyModifiers
    {
        /// <summary>The shortcut requires no modifier keys.</summary>
        None = 0,

        /// <summary>The Control key.</summary>
        Ctrl = 1,

        /// <summary>The Alt key.</summary>
        Alt = 2,

        /// <summary>The Shift key.</summary>
        Shift = 4
    }

    /// <summary>Represents one key with optional modifiers, or an unbound shortcut.</summary>
    public readonly record struct KeyChord
    {
        private static readonly HashSet<string> Named = new(StringComparer.OrdinalIgnoreCase)
        {
            "Backquote", "Minus", "Equals", "LeftBracket", "RightBracket", "Backslash", "Semicolon", "Quote",
            "Comma", "Period", "Slash", "Insert", "Home", "End", "PageUp", "PageDown", "Delete", "Space"
        };

        private KeyChord(string key, KeyModifiers modifiers) => (Key, Modifiers) = (key, modifiers);
        /// <summary>Gets the normalized key name, or <see langword="null"/> for an unbound shortcut.</summary>
        public string? Key { get; }
        /// <summary>Gets the modifiers required with the key.</summary>
        public KeyModifiers Modifiers { get; }
        /// <summary>Gets whether this shortcut contains a key.</summary>
        public bool IsBound => Key != null;

        /// <summary>Parses a keybinding such as <c>Ctrl+K</c>.</summary>
        /// <param name="text">Case-insensitive shortcut text. Pass <see langword="null"/> or blank text to leave the action unbound.</param>
        /// <returns>The normalized shortcut.</returns>
        /// <exception cref="FormatException">The shortcut exceeds 40 characters, repeats a modifier, or contains an unsupported key or modifier.</exception>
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

        /// <summary>Formats the shortcut in canonical order with Control, Alt and Shift before the key.</summary>
        /// <returns>The shortcut text, or an empty string when unbound.</returns>
        public override string ToString() => Key == null ? "" :
            (Modifiers.HasFlag(KeyModifiers.Ctrl) ? "Ctrl+" : "") +
            (Modifiers.HasFlag(KeyModifiers.Alt) ? "Alt+" : "") +
            (Modifiers.HasFlag(KeyModifiers.Shift) ? "Shift+" : "") + Key;
    }

    /// <summary>Defines a local input action and its default shortcut.</summary>
    /// <param name="DisplayName">The localized label shown in keybinding settings.</param>
    /// <param name="DefaultBinding">The initial shortcut used when no valid user binding has been saved.</param>
    public sealed record InputActionDefinition(LocalizedText DisplayName, KeyChord DefaultBinding)
    {
        /// <summary>Gets or sets the contexts in which this action can receive input. Defaults to <see cref="InputContext.Gameplay"/>.</summary>
        public InputContext Contexts { get; init; } = InputContext.Gameplay;
        /// <summary>Gets or sets whether the action can run while a text field has focus.</summary>
        public bool AllowDuringTextEntry { get; init; }
    }

    /// <summary>Carries the input action whose held state changed.</summary>
    /// <param name="Action">The action pressed or released.</param>
    public sealed record InputActionEvent(ModInputAction Action);
    /// <summary>Reports a change to an action's shortcut.</summary>
    /// <param name="Action">The action whose binding changed.</param>
    /// <param name="Previous">The previous shortcut.</param>
    /// <param name="Binding">The newly assigned shortcut.</param>
    public sealed record BindingChangedEvent(ModInputAction Action, KeyChord Previous, KeyChord Binding);

    /// <summary>Represents a registered input action and its current local binding.</summary>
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

        /// <summary>Gets the action's namespaced ID.</summary>
        public ContentId Id { get; }
        /// <summary>Gets the definition supplied when registering the action.</summary>
        public InputActionDefinition Definition { get; }
        /// <summary>Gets the current shortcut, including user changes.</summary>
        public KeyChord Binding => CurrentBinding;
        /// <summary>Gets whether the action has been pressed and has yet to be released.</summary>
        public bool IsHeld { get; internal set; }
        /// <summary>Gets or sets whether the action can receive input. Disabling a held action releases it.</summary>
        /// <remarks>Change this property on the game thread.</remarks>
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

        /// <summary>Gets the event for an accepted press of the current shortcut.</summary>
        public ModEvent<InputActionEvent> Pressed => new(PressedStream, Id.Owner);
        /// <summary>Gets the event for the end of a held action, including when its context or binding changes.</summary>
        public ModEvent<InputActionEvent> Released => new(ReleasedStream, Id.Owner);
        /// <summary>Gets the event raised after this action's shortcut changes.</summary>
        public ModEvent<BindingChangedEvent> BindingChanged => new(ChangedStream, Id.Owner);

        /// <summary>Assigns and saves a new shortcut on the game thread.</summary>
        /// <param name="binding">The shortcut to assign. Use the default <see cref="KeyChord"/> value to unbind.</param>
        /// <exception cref="InvalidOperationException">The binding conflicts with another action or native binding, local configuration cannot be written, or the call is on a different thread.</exception>
        public void Rebind(KeyChord binding) => _service.Rebind(this, binding);
        /// <summary>Changes the current shortcut back to the definition's default and saves it.</summary>
        /// <exception cref="InvalidOperationException">The default now conflicts or the current binding cannot be written.</exception>
        public void ResetBinding() => Rebind(Definition.DefaultBinding);
        /// <summary>Checks whether a shortcut conflicts with an existing binding.</summary>
        /// <param name="binding">The shortcut to test for this action's contexts.</param>
        /// <returns>A description of the conflict, or <see langword="null"/> if the binding can be used.</returns>
        public string? FindConflict(KeyChord binding) => _service.FindConflict(this, binding);
    }

    /// <summary>Registers client-local input actions for a mod.</summary>
    public sealed class ModInput
    {
        private readonly InputService _service;
        private readonly string _owner;
        internal ModInput(InputService service, string owner) => (_service, _owner) = (service, owner);

        /// <summary>Registers an input action on the game thread during initialization.</summary>
        /// <param name="id">The action's local ID.</param>
        /// <param name="definition">The label, default shortcut and valid contexts.</param>
        /// <returns>The action used to manage the binding and subscribe to input events.</returns>
        /// <exception cref="ArgumentException">The ID or input contexts are invalid.</exception>
        /// <exception cref="InvalidOperationException">Registration is closed, the action ID is in use, the registry is full, the default conflicts, or the call is on a different thread.</exception>
        public ModInputAction RegisterAction(string id, InputActionDefinition definition) =>
            _service.Register(new ContentId(_owner, id), definition);
    }
}
