using System.ComponentModel;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace StellarWorks.Game.Internal
{
    internal static class RuntimeBundle
    {
        private static readonly Assembly Bundle = typeof(RuntimeBundle).Assembly;
        private static readonly Dictionary<string, Assembly> Loaded = new(StringComparer.Ordinal);
        private static IntPtr _sqlite;

        internal static void InstallResolver() => AppDomain.CurrentDomain.AssemblyResolve += Resolve;
        internal static void RemoveResolver() => AppDomain.CurrentDomain.AssemblyResolve -= Resolve;

        private static Assembly? Resolve(object? sender, ResolveEventArgs args)
        {
            var requested = new AssemblyName(args.Name);
            if (requested.Name is not { } name)
            {
                return null;
            }
            lock (Loaded)
            {
                if (!Loaded.TryGetValue(name, out var assembly))
                {
                    using var stream = Bundle.GetManifestResourceStream($"StellarWorks.Runtime.{name}.dll");
                    if (stream == null)
                    {
                        return null;
                    }
                    assembly = Assembly.Load(Read(stream));
                    Loaded.Add(name, assembly);
                }

                var actual = assembly.GetName();
                return actual.Name == name && (requested.Version == null || actual.Version >= requested.Version) &&
                    (requested.GetPublicKeyToken() ?? Array.Empty<byte>()).SequenceEqual(actual.GetPublicKeyToken() ?? Array.Empty<byte>())
                    ? assembly : null;
            }
        }

        internal static void PrepareSqlite(string dataDirectory)
        {
            if (_sqlite != IntPtr.Zero)
            {
                return;
            }
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows) || RuntimeInformation.ProcessArchitecture != Architecture.X64)
            {
                throw new PlatformNotSupportedException("The bundled StellarWorks SQLite runtime requires Windows x64.");
            }

            using var stream = Bundle.GetManifestResourceStream("StellarWorks.Native.e_sqlite3.dll") ??
                throw new InvalidDataException("The StellarWorks DLL is missing its bundled SQLite library.");
            var bytes = Read(stream);
            using var sha = SHA256.Create();
            var hash = sha.ComputeHash(bytes);
            var digest = BitConverter.ToString(hash).Replace("-", "");
            var directory = Path.GetFullPath(Path.Combine(dataDirectory, "Runtime", digest));
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, "e_sqlite3.dll");
            if (!File.Exists(path))
            {
                var temporary = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".tmp");
                try
                {
                    File.WriteAllBytes(temporary, bytes);
                    try
                    {
                        File.Move(temporary, path);
                    }
                    catch (IOException) when (File.Exists(path)) { }
                }
                finally
                {
                    File.Delete(temporary);
                }
            }

            using (var installed = File.OpenRead(path))
            {
                if (!sha.ComputeHash(installed).SequenceEqual(hash))
                {
                    throw new InvalidDataException($"The cached SQLite library differs from the bundled copy at '{path}'.");
                }
            }

            const uint SearchLibraryDirectoryAndSystem = 0x00000100 | 0x00000800;
            _sqlite = LoadLibraryExW(path, IntPtr.Zero, SearchLibraryDirectoryAndSystem);
            if (_sqlite == IntPtr.Zero)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), $"Could not load SQLite from '{path}'.");
            }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        private static extern IntPtr LoadLibraryExW(string path, IntPtr reserved, uint flags);

        private static byte[] Read(Stream stream)
        {
            using var bytes = new MemoryStream();
            stream.CopyTo(bytes);
            return bytes.ToArray();
        }
    }
}
