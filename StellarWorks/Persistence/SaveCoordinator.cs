using System.Text;
using Microsoft.Data.Sqlite;
using Newtonsoft.Json;
using StellarWorks.API;
using Newtonsoft.Json.Linq;
using StellarWorks.Core;
using StellarWorks.Networking;

namespace StellarWorks.Persistence
{
    internal sealed record OpenedWorld(Guid Id, WorldSnapshot Snapshot);
    internal sealed record PreparedSave(string Json, string Database, Guid World, string Generation, string Digest,
        FileStream WorldLock) : IDisposable
    {
        public void Dispose() => WorldLock.Dispose();
    }

    internal static class SaveCoordinator
    {
        private const string Stamp = "stellarworksSave";
        private const string WorldDatabase = "world.db";
        private static readonly string[] LegacySidecars =
            { "stellarstrider.registry.json", "stellarstriderlib.parts.json", "stellarstrider.planets.json" };

        internal static OpenedWorld Load(string directory, string nativeJson, Action<string> log,
            Func<ContentId, bool>? hasPart = null)
        {
            var legacy = LegacySidecars.FirstOrDefault(name => File.Exists(Path.Combine(directory, name)));
            if (legacy != null)
            {
                throw new InvalidDataException($"Legacy StellarStriderLib world detected ({legacy}). Its files are intact and require the previous framework.");
            }

            var document = JsonData.ParseObject(nativeJson);
            var stamp = document.GetValue(Stamp, StringComparison.Ordinal);
            var database = DatabasePath(directory);
            if (stamp == null)
            {
                return LoadUnstampedWorld(database);
            }

            var (world, generation) = ParseStamp(stamp);
            var digest = Digest(nativeJson);
            Exception? primaryFailure = null;
            (WorldSnapshot Snapshot, bool Completed)? match = null;
            try
            {
                if (File.Exists(database))
                {
                    using var current = new SqliteDatabase(database, "world", world, readOnly: true);
                    current.Verify();
                    match = current.TryRead(generation, digest);
                }
            }
            catch (Exception error) when (IsStorageFailure(error))
            {
                primaryFailure = error;
            }
            if (match is { } result)
            {
                ValidateContent(result.Snapshot, hasPart);
                if (!result.Completed)
                {
                    using var worldLock = AcquireWorldLock(database);
                    using var store = new SqliteDatabase(database, "world", world);
                    store.Complete(generation, digest);
                    log($"Recovered interrupted StellarWorks generation {generation} from the matching native save.");
                    TryPublishBackup(store, database, world, generation, digest, nativeJson, log);
                }
                else if (!File.Exists(SaveBackups.DatabasePath(database, generation)))
                {
                    try
                    {
                        using var worldLock = AcquireWorldLock(database);
                        using var store = new SqliteDatabase(database, "world", world, readOnly: true);
                        SaveBackups.Publish(store, database, world, generation, digest, nativeJson);
                    }
                    catch (Exception error) when (IsStorageFailure(error))
                    {
                        log($"Could not back up StellarWorks generation {generation}: {error.Message}");
                    }
                }
                return new OpenedWorld(world, result.Snapshot);
            }

            return RecoverFromBackup(log, hasPart, database, world, generation, digest, primaryFailure);
        }

        private static OpenedWorld LoadUnstampedWorld(string database)
        {
            if (File.Exists(database))
            {
                using var existing = new SqliteDatabase(database, "world", null, readOnly: true);
                existing.Verify();
                if (existing.HasCompletedGeneration())
                {
                    throw new InvalidDataException("The native save has no StellarWorks generation marker for the existing database.");
                }
                return new OpenedWorld(existing.WorldId, WorldSnapshot.Empty());
            }

            return NewWorld();
        }

        private static OpenedWorld RecoverFromBackup(Action<string> log, Func<ContentId, bool>? hasPart, string database, Guid world, string generation,
            string digest, Exception? primaryFailure)
        {
            using var worldLock = AcquireWorldLock(database);
            var paired = SaveBackups.DatabasePath(database, generation);
            foreach (var backup in new[] { paired, SaveBackups.LegacyPath(database) }.Where(File.Exists))
            {
                (WorldSnapshot Snapshot, bool Completed)? match;
                try
                {
                    if (backup == paired && Digest(File.ReadAllText(SaveBackups.NativePath(database, generation))) != digest)
                    {
                        throw new InvalidDataException($"The native backup does not match generation '{generation}'.");
                    }
                    using var candidate = new SqliteDatabase(backup, "world", world, readOnly: true);
                    candidate.Verify();
                    match = candidate.TryRead(generation, digest);
                }
                catch (Exception error) when (IsStorageFailure(error))
                {
                    primaryFailure ??= error;
                    continue;
                }
                if (match is not { } recovered || (backup == paired && !recovered.Completed))
                {
                    continue;
                }

                ValidateContent(recovered.Snapshot, hasPart);
                if (File.Exists(database))
                {
                    if (primaryFailure == null)
                    {
                        using var current = new SqliteDatabase(database, "world", world);
                        current.Verify();
                        if (!current.HasGeneration(generation))
                        {
                            current.Stage(generation, digest, recovered.Snapshot);
                            current.Complete(generation, digest);
                            log($"Restored StellarWorks generation {generation} from its matching backup.");
                            return new OpenedWorld(world, recovered.Snapshot);
                        }
                    }
                    throw new InvalidDataException(
                        $"A matching backup is available at '{backup}'. Preserve the primary database and restore the backup before loading.",
                        primaryFailure);
                }
                using (var source = new SqliteDatabase(backup, "world", world, readOnly: true))
                {
                    source.Backup(database);
                }
                if (!recovered.Completed)
                {
                    using var restored = new SqliteDatabase(database, "world", world);
                    restored.Complete(generation, digest);
                }
                log($"Recovered StellarWorks database from matching backup generation {generation}.");
                return new OpenedWorld(world, recovered.Snapshot);
            }

            throw new InvalidDataException($"No StellarWorks generation '{generation}' matches this native save.", primaryFailure);
        }

        private static void ValidateContent(WorldSnapshot snapshot, Func<ContentId, bool>? hasPart)
        {
            foreach (var component in snapshot.Components)
            {
                if (component.Type.Owner == "stellarworks" && component.Type.Name is "processor" or "inventory")
                {
                    throw new InvalidDataException($"World requires removed component '{component.Type}'. Reopen it with StellarWorks 0.9.0.");
                }
            }

            if (hasPart == null)
            {
                return;
            }
            foreach (var row in snapshot.Entities)
            {
                if (row.Entity.Kind == EntityKind.Part && (row.Entity.Content is not { } content || !hasPart(content)))
                {
                    throw new InvalidDataException($"World requires StellarWorks part '{row.Entity.Content}'. Install its owning mod or reopen it with the original StellarWorks installation.");
                }
            }
        }

        internal static OpenedWorld NewWorld() => new(Guid.NewGuid(), WorldSnapshot.Empty());

        internal static PreparedSave Prepare(string directory, string nativeJson, Guid world, WorldSnapshot snapshot)
        {
            if (world == Guid.Empty || nativeJson.Length < 3 || nativeJson[0] != '{' || nativeJson[nativeJson.Length - 1] != '}')
            {
                throw new InvalidDataException("The native saver did not provide an object and a valid world identity.");
            }
            var generation = Guid.NewGuid().ToString("N");
            var json = nativeJson.Substring(0, nativeJson.Length - 1) + $",\"{Stamp}\":\"{world:N}:{generation}\"}}";
            var digest = Digest(json);
            var path = DatabasePath(directory);
            var worldLock = AcquireWorldLock(path);
            try
            {
                using var database = new SqliteDatabase(path, "world", world);
                database.Stage(generation, digest, snapshot);
                return new PreparedSave(json, path, world, generation, digest, worldLock);
            }
            catch
            {
                worldLock.Dispose();
                throw;
            }
        }

        internal static void Complete(PreparedSave save, string actualNativeFile, Action<string> log)
        {
            var nativeJson = File.ReadAllText(actualNativeFile);
            if (Digest(nativeJson) != save.Digest)
            {
                throw new InvalidDataException($"The native file changed during StellarWorks generation {save.Generation}.");
            }
            using var database = new SqliteDatabase(save.Database, "world", save.World);
            database.Complete(save.Generation, save.Digest);
            if (!TryPublishBackup(database, save.Database, save.World, save.Generation, save.Digest, nativeJson, log))
            {
                return;
            }

            var directory = Path.GetDirectoryName(Path.GetDirectoryName(save.Database)!)!;
            try
            {
                var live = new HashSet<string>(StringComparer.Ordinal);
                foreach (var file in Directory.EnumerateFiles(directory)
                             .Where(file => string.Equals(Path.GetExtension(file), ".json", StringComparison.OrdinalIgnoreCase)))
                {
                    var stamp = JsonData.ParseObject(File.ReadAllText(file)).GetValue(Stamp, StringComparison.Ordinal);
                    if (stamp == null)
                    {
                        continue;
                    }
                    var (world, generation) = ParseStamp(stamp);
                    if (world == save.World)
                    {
                        live.Add(generation);
                    }
                }
                SaveBackups.Prune(database, save.Database, save.Generation, live);
                foreach (var draft in Directory.EnumerateFiles(directory, ".stellarworks-*.tmp"))
                {
                    var name = Path.GetFileNameWithoutExtension(draft);
                    if (name.StartsWith(".stellarworks-", StringComparison.Ordinal) &&
                        Guid.TryParseExact(name.Substring(".stellarworks-".Length), "N", out _))
                    {
                        File.Delete(draft);
                    }
                }
            }
            catch (Exception error) when (IsStorageFailure(error) || error is JsonException)
            {
                log($"Could not prune StellarWorks save history: {error.Message}");
            }
        }

        private static bool TryPublishBackup(SqliteDatabase source, string database, Guid world, string generation,
            string digest, string nativeJson, Action<string> log)
        {
            try
            {
                SaveBackups.Publish(source, database, world, generation, digest, nativeJson);
                return true;
            }
            catch (Exception error) when (IsStorageFailure(error))
            {
                log($"World generation {generation} committed. Save-pair backup failed: {error.Message}");
                return false;
            }
        }

        private static (Guid World, string Generation) ParseStamp(JToken stamp)
        {
            var parts = stamp.Type == JTokenType.String ? ((string)stamp!).Split(':') : Array.Empty<string>();
            if (parts.Length != 2 || !Guid.TryParseExact(parts[0], "N", out var world) || world == Guid.Empty ||
                !Guid.TryParseExact(parts[1], "N", out var generation) || generation == Guid.Empty)
            {
                throw new InvalidDataException("Invalid StellarWorks generation marker in native save.");
            }
            return (world, generation.ToString("N"));
        }

        private static string DatabasePath(string directory) => Path.GetFullPath(Path.Combine(directory, "StellarWorks", WorldDatabase));

        private static FileStream AcquireWorldLock(string database)
        {
            var directory = Path.GetDirectoryName(database)!;
            Directory.CreateDirectory(directory);
            return new FileStream(Path.Combine(directory, "save.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }

        private static bool IsStorageFailure(Exception error) =>
            error is SqliteException or IOException or InvalidDataException or UnauthorizedAccessException;

        internal static string Digest(string text) => RegistryTransfer.Digest(Encoding.UTF8.GetBytes(text));
    }
}
