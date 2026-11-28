using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using MelonLoader;
using StellarStriderLib.Core;
using UnityEngine;

namespace StellarStriderLib
{
    /// <summary>Registers local mod keybinds and their sections in Options.</summary>
    public static class StriderKeybinds
    {
        private static readonly List<(Assembly Assembly, ModKeybinds Keybinds)> Mods = new();

        /// <summary>Opens a mod's keybinds during MelonLoader initialization.</summary>
        public static ModKeybinds Create(string modId, Assembly assembly, string label)
        {
            Plugin.CheckThread();
            if (assembly == null) throw new ArgumentNullException(nameof(assembly));
            ConfigFile.CheckModId(modId);
            if (string.IsNullOrWhiteSpace(label))
                throw new ArgumentException("A keybind section requires a label.", nameof(label));

            foreach (var mod in Mods)
            {
                if (!string.Equals(mod.Keybinds.ModId, modId, StringComparison.OrdinalIgnoreCase)) continue;
                if (mod.Assembly == assembly && mod.Keybinds.ModId == modId && mod.Keybinds.Label == label)
                    return mod.Keybinds;
                throw new ArgumentException("Keybind section already registered: " + modId, nameof(modId));
            }

            var path = Path.Combine(Application.persistentDataPath, "config", modId, "keybinds.json");
            var keybinds = new ModKeybinds(modId, label, path);
            Mods.Add((assembly, keybinds));
            return keybinds;
        }

        internal static IEnumerable<ModKeybinds> Sections => Mods.Select(mod => mod.Keybinds);

        internal static void EnableActions()
        {
            foreach (var mod in Sections)
            {
                foreach (var binding in mod.Bindings) binding.EnableAction();
            }
        }

        internal static void Shutdown()
        {
            foreach (var mod in Sections)
            {
                foreach (var binding in mod.Bindings) binding.DisposeAction();
            }
            Mods.Clear();
        }
    }
}
