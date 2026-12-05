using System.Reflection;
using System.Text;
using StellarWorks.API;

namespace StellarWorks.Assets
{
    public sealed class AssetReference : IEquatable<AssetReference>
    {
        public AssetReference(string owner, string path)
        {
            Owner = ContentId.Segment(owner, nameof(owner));
            Path = AssetPaths.Canonical(path);
        }

        public string Owner { get; }
        public string Path { get; }

        internal static AssetReference Parse(string owner, string path)
        {
            var split = path?.IndexOf(':') ?? -1;
            return split < 0
                ? new AssetReference(owner, path!)
                : new AssetReference(path!.Substring(0, split), path.Substring(split + 1));
        }

        public bool Equals(AssetReference? other) => other != null && Owner == other.Owner && Path == other.Path;
        public override bool Equals(object? obj) => Equals(obj as AssetReference);
        public override int GetHashCode() => HashCode.Combine(Owner, Path);
        public override string ToString() => $"{Owner}:{Path}";
    }

    internal sealed class AssetPaths
    {
        private readonly string _root;
        private readonly Dictionary<string, Assembly?> _owners = new(StringComparer.Ordinal);

        internal AssetPaths(string root) => _root = Path.GetFullPath(root);

        internal void Register(string owner, Assembly? assetAssembly)
        {
            lock (_owners)
            {
                _owners.Add(owner, assetAssembly);
            }
        }

        internal static string Canonical(string path)
        {
            if (string.IsNullOrEmpty(path) || path.Length > 512 ||
                path.Any(c => char.IsControl(c) || c is '\\' or ':' or '%' or '?' or '#' or '<' or '>' or '"' or '|' or '*'))
            {
                throw new ArgumentException($"Invalid relative asset path '{path}'.", nameof(path));
            }

            foreach (var segment in path.Split('/'))
            {
                if (segment.Length == 0 || segment == "." || segment == ".." || segment != segment.Trim() ||
                    segment.EndsWith(".", StringComparison.Ordinal))
                {
                    throw new ArgumentException($"Invalid relative asset path '{path}'.", nameof(path));
                }
            }

            return path;
        }

        internal void Validate(AssetReference asset)
        {
            using var stream = Open(asset);
        }

        private Stream Open(AssetReference asset)
        {
            Assembly? assembly;
            lock (_owners)
            {
                if (!_owners.TryGetValue(asset.Owner, out assembly))
                {
                    throw new InvalidOperationException($"Asset owner '{asset.Owner}' is not registered.");
                }
            }

            if (assembly != null)
            {
                var resource = $"StellarWorks.Assets/{asset.Path}";
                return assembly.GetManifestResourceStream(resource) ??
                    throw new FileNotFoundException($"Asset '{asset}' requires embedded resource '{resource}' in '{assembly.GetName().Name}'.");
            }

            var path = _root;
            CheckLink(path);
            foreach (var segment in new[] { asset.Owner }.Concat(asset.Path.Split('/')))
            {
                path = Path.Combine(path, segment);
                CheckLink(path);
            }

            if (!File.Exists(path))
            {
                throw new FileNotFoundException($"Asset '{asset}' is missing from its mod directory.", path);
            }
            return File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        }

        private static void CheckLink(string path)
        {
            if (!File.Exists(path) && !Directory.Exists(path))
            {
                return;
            }
            try
            {
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                {
                    throw new InvalidDataException($"Asset paths cannot traverse symbolic links or junctions: '{path}'.");
                }
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }

        internal byte[] Read(AssetReference asset, int byteLimit)
        {
            using var stream = Open(asset);
            if (stream.Length > byteLimit)
            {
                throw new InvalidDataException($"Asset '{asset}' exceeds {byteLimit} bytes.");
            }
            var bytes = new byte[(int)stream.Length];
            var offset = 0;
            while (offset < bytes.Length)
            {
                var count = stream.Read(bytes, offset, bytes.Length - offset);
                if (count == 0)
                {
                    throw new EndOfStreamException($"Asset '{asset}' changed during reading.");
                }
                offset += count;
            }

            if (stream.ReadByte() >= 0)
            {
                throw new InvalidDataException($"Asset '{asset}' changed during reading.");
            }
            return bytes;
        }

        internal string ReadJson(AssetReference asset) => new UTF8Encoding(false, true).GetString(Read(asset, 1024 * 1024))
            .TrimStart('\uFEFF');
    }
}
