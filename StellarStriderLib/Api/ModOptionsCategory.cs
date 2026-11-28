using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using StellarStriderLib.Core;

namespace StellarStriderLib
{
    /// <summary>A mod-owned category in the game's Options menu.</summary>
    public sealed class ModOptionsCategory
    {
        private static int _nextOrder;
        private readonly List<IOptionsEntry> _options = new();

        public string Key { get; }
        public string Label { get; }
        internal int Order { get; }
        internal ModConfig Config { get; }
        internal IReadOnlyList<IOptionsEntry> Options => _options;

        internal ModOptionsCategory(ModConfig config, string key, string label)
        {
            Config = config;
            Key = key;
            Label = label;
            Order = Interlocked.Increment(ref _nextOrder);
        }

        /// <summary>Binds an int or float setting to a slider with inclusive bounds.</summary>
        public void RegisterSlider(string label, string configKey, float min, float max) =>
            Add(configKey, new ConfigOption(label, ConfigControl.Slider, min, max));

        /// <summary>
        /// Adds a named group of whole-number sliders. The provider runs on the Unity main thread
        /// while the panel is open. Return a new snapshot when rows change and retain it otherwise.
        /// IDs must be unique in the group. An empty snapshot hides the group.
        /// </summary>
        public void RegisterSliderList(string heading, int min, int max,
            Func<IReadOnlyList<ModOptionsSliderRow>> getRows, string suffix = "")
        {
            if (string.IsNullOrWhiteSpace(heading))
                throw new ArgumentException("A slider list requires a heading.", nameof(heading));
            const int maxExactInteger = 1 << 24;
            if (min >= max || min < -maxExactInteger || max > maxExactInteger)
                throw new ArgumentOutOfRangeException(nameof(max), "Slider bounds must be distinct and exactly representable.");
            if (getRows == null) throw new ArgumentNullException(nameof(getRows));
            _options.Add(new OptionsSliderList(heading, min, max, getRows, suffix ?? ""));
        }

        /// <summary>Binds a string setting to a single-line text field.</summary>
        public void RegisterText(string label, string configKey) =>
            Add(configKey, new ConfigOption(label, ConfigControl.Text));

        /// <summary>Binds a bool setting to a toggle.</summary>
        public void RegisterToggle(string label, string configKey) =>
            Add(configKey, new ConfigOption(label, ConfigControl.Toggle));

        /// <summary>Binds an int, float or double setting to a number field with optional inclusive bounds.</summary>
        public void RegisterNumber(string label, string configKey, double? min = null, double? max = null) =>
            Add(configKey, new ConfigOption(label, ConfigControl.Number, min, max));

        /// <summary>Binds a string setting to a dropdown that persists the choice value.</summary>
        public void RegisterDropdown(string label, string configKey, params (string Value, string Label)[] choices) =>
            Add(configKey, new ConfigOption(label, ConfigControl.Dropdown, choices: choices));

        /// <summary>Adds a section heading in registration order.</summary>
        public void RegisterHeader(string text) => _options.Add(new OptionsContent(OptionsContentKind.Header, text));

        /// <summary>Adds a smaller section heading in registration order.</summary>
        public void RegisterSubheader(string text) => _options.Add(new OptionsContent(OptionsContentKind.Subheader, text));

        /// <summary>Adds wrapping body text in registration order.</summary>
        public void RegisterParagraph(string text) => _options.Add(new OptionsContent(OptionsContentKind.Paragraph, text));

        /// <summary>Adds a horizontal divider in registration order.</summary>
        public void RegisterDivider() => _options.Add(new OptionsContent(OptionsContentKind.Divider));

        /// <summary>
        /// Sets a condition for editing this category's control. The condition runs on the Unity main thread
        /// while the panel is open. Pass null to keep the control enabled.
        /// </summary>
        public void SetEnabledWhen(string configKey, Func<bool> enabledWhen)
        {
            var option = _options.OfType<ConfigOption>().FirstOrDefault(candidate => Config.Key(candidate.Setting.Id) == configKey);
            if (option == null)
                throw new ArgumentException("No control in this category is bound to " + configKey + ".", nameof(configKey));
            option.EnabledWhen = enabledWhen;
        }

        private void Add(string configKey, ConfigOption option)
        {
            Config.Bind(option, configKey);
            _options.Add(option);
        }
    }

    /// <summary>Describes a slider supplied by a mod. Values are written when an edit is committed.</summary>
    public sealed class ModOptionsSliderRow
    {
        public string Id { get; }
        public string Label { get; }
        internal Func<int> GetValue { get; }
        internal Action<int> SetValue { get; }

        public ModOptionsSliderRow(string id, string label, Func<int> getValue, Action<int> setValue)
        {
            Id = Keys.Identifier(id);
            if (string.IsNullOrWhiteSpace(label))
                throw new ArgumentException("A slider row requires a label.", nameof(label));
            Label = label;
            GetValue = getValue ?? throw new ArgumentNullException(nameof(getValue));
            SetValue = setValue ?? throw new ArgumentNullException(nameof(setValue));
        }
    }

    internal interface IOptionsEntry { }

    internal sealed class OptionsSliderList(string heading, int min, int max,
        Func<IReadOnlyList<ModOptionsSliderRow>> getRows, string suffix) : IOptionsEntry
    {
        internal readonly string Heading = heading;
        internal readonly int Min = min;
        internal readonly int Max = max;
        internal readonly Func<IReadOnlyList<ModOptionsSliderRow>> GetRows = getRows;
        internal readonly string Suffix = suffix;
    }

    internal enum OptionsContentKind
    {
        Header,
        Subheader,
        Paragraph,
        Divider
    }

    internal sealed class OptionsContent : IOptionsEntry
    {
        internal readonly OptionsContentKind Kind;
        internal readonly string Text;

        internal OptionsContent(OptionsContentKind kind, string text = null)
        {
            if (kind != OptionsContentKind.Divider && string.IsNullOrWhiteSpace(text))
                throw new ArgumentException("Options text is required.", nameof(text));
            Kind = kind;
            Text = text;
        }
    }

    internal enum ConfigControl
    {
        Slider,
        Text,
        Toggle,
        Number,
        Dropdown
    }

    internal sealed class ConfigOption : IOptionsEntry
    {
        internal readonly string Label;
        internal readonly ConfigControl Control;
        internal readonly double? Min, Max;
        internal readonly (string Value, string Label)[] Choices;
        internal ConfigSetting Setting;
        internal Func<bool> EnabledWhen;

        internal ConfigOption(string label, ConfigControl control, double? min = null, double? max = null,
            (string Value, string Label)[] choices = null)
        {
            if (string.IsNullOrWhiteSpace(label))
                throw new ArgumentException("An options control requires a label.", nameof(label));
            if (!Finite(min) || !Finite(max) || min > max ||
                control == ConfigControl.Slider && (min == max || max - min > float.MaxValue))
                throw new ArgumentException("Invalid numeric bounds for " + label + ".");
            if (control == ConfigControl.Dropdown &&
                (choices == null || choices.Length == 0 ||
                 choices.Any(choice => choice.Value == null || string.IsNullOrWhiteSpace(choice.Label)) ||
                 choices.Select(choice => choice.Value).Distinct(StringComparer.Ordinal).Count() != choices.Length))
                throw new ArgumentException("Dropdowns require choices with unique values and nonempty labels.", nameof(choices));

            Label = label;
            Control = control;
            Min = min;
            Max = max;
            Choices = choices?.ToArray();
        }

        private static bool Finite(double? value) =>
            !value.HasValue || !double.IsNaN(value.Value) && !double.IsInfinity(value.Value);

        internal void ValidateBinding(ConfigSetting setting)
        {
            var type = setting.Type;
            var compatible = Control switch
            {
                ConfigControl.Slider => type == typeof(int) || type == typeof(float),
                ConfigControl.Number => type == typeof(int) || type == typeof(float) || type == typeof(double),
                ConfigControl.Toggle => type == typeof(bool),
                _ => type == typeof(string)
            };
            if (!compatible)
                throw new ArgumentException($"{Control} cannot bind a {type.Name} setting.");
            if (Control == ConfigControl.Slider && type == typeof(int) &&
                (Min < -16777216 || Max > 16777216 || Math.Truncate(Min.Value) != Min || Math.Truncate(Max.Value) != Max))
                throw new ArgumentException("Integer slider bounds must be whole numbers in the slider's exact integer range.");
            if (!Accepts(setting.DefaultValue))
                throw new ArgumentException("The config default must satisfy the options control: " + Label);
        }

        internal bool Accepts(object value)
        {
            if (Control == ConfigControl.Dropdown)
                return Choices.Any(choice => choice.Value == (string)value);
            if (Control is ConfigControl.Slider or ConfigControl.Number)
            {
                if (value is float single)
                    return !(single < (float?)Min || single > (float?)Max);
                var number = Convert.ToDouble(value);
                return !(number < Min || number > Max);
            }
            return true;
        }
    }
}
