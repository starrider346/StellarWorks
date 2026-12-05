using System.Text;

namespace StellarWorks.Persistence
{
    internal static class SaveBackups
    {
        private const string NativeFile = "native.json";
        private const string DatabaseFile = "world.db";

        internal static string DatabasePath(string database, string generation) =>
            Path.Combine(Root(database), generation, DatabaseFile);

        internal static string NativePath(string database, string generation) =>
            Path.Combine(Root(database), generation, NativeFile);

        internal static string LegacyPath(string database) =>
            Path.Combine(Path.GetDirectoryName(database)!, "Backups", "latest.db");

        private static string Root(string database) =>
            Path.Combine(Path.GetDirectoryName(database)!, "Backups", "Pairs");

        internal static void Publish(SqliteDatabase source, string database, Guid world, string generation, string digest, string json)
        {
            var root = Root(database);
            var destination = Path.Combine(root, generation);
            if (Directory.Exists(destination))
            {
                Verify(destination, world, generation, digest);
                return;
            }

            var temporary = Path.Combine(root, $"{Guid.NewGuid():N}.tmp");
            Directory.CreateDirectory(temporary);
            try
            {
                using (var stream = new FileStream(Path.Combine(temporary, NativeFile), FileMode.CreateNew))
                {
                    using (var writer = new StreamWriter(stream, new UTF8Encoding(false), bufferSize: 4096, leaveOpen: true))
                    {
                        writer.Write(json);
                    }
                    stream.Flush(flushToDisk: true);
                }
                source.Backup(Path.Combine(temporary, DatabaseFile));
                Verify(temporary, world, generation, digest);
                Directory.Move(temporary, destination);
            }
            finally
            {
                if (Directory.Exists(temporary))
                {
                    Directory.Delete(temporary, recursive: true);
                }
            }
        }

        private static void Verify(string pair, Guid world, string generation, string digest)
        {
            if (SaveCoordinator.Digest(File.ReadAllText(Path.Combine(pair, NativeFile))) != digest)
            {
                throw new InvalidDataException($"The native backup in '{pair}' does not match generation '{generation}'.");
            }
            using var backup = new SqliteDatabase(Path.Combine(pair, DatabaseFile), "world", world, readOnly: true);
            backup.Verify();
            if (!backup.HasCompletedGeneration(generation, digest))
            {
                throw new InvalidDataException($"The database backup in '{pair}' does not match generation '{generation}'.");
            }
        }

        internal static void Prune(SqliteDatabase source, string database, string generation, ISet<string> liveGenerations)
        {
            var root = Root(database);
            var retained = new HashSet<string>(liveGenerations, StringComparer.Ordinal) { generation };
            var pairs = new DirectoryInfo(root).EnumerateDirectories()
                .Where(pair => Guid.TryParseExact(pair.Name, "N", out _))
                .OrderByDescending(pair => pair.LastWriteTimeUtc)
                .ThenBy(pair => pair.Name, StringComparer.Ordinal)
                .ToArray();
            foreach (var pair in pairs.Where(pair => pair.Name != generation &&
                File.Exists(Path.Combine(pair.FullName, NativeFile)) && File.Exists(Path.Combine(pair.FullName, DatabaseFile))).Take(1))
            {
                retained.Add(pair.Name);
            }
            foreach (var pair in pairs.Where(pair => !retained.Contains(pair.Name)))
            {
                pair.MoveTo(Path.Combine(root, $"{Guid.NewGuid():N}.tmp"));
            }
            source.PruneGenerations(retained);

            foreach (var draft in new DirectoryInfo(root).EnumerateDirectories("*.tmp")
                         .Where(draft => Guid.TryParseExact(Path.GetFileNameWithoutExtension(draft.Name), "N", out _)))
            {
                draft.Delete(recursive: true);
            }
        }
    }
}
