using Microsoft.Data.Sqlite;
using StellarWorks.API;
using StellarWorks.Content;
using static StellarWorks.Persistence.DatabaseSchema;

namespace StellarWorks.Persistence
{
    internal sealed record WorldSnapshot(StorageSnapshot Storage, IReadOnlyList<EntityRow> Entities,
        IReadOnlyList<ComponentRow> Components, IReadOnlyList<RegistryMapping> Mappings)
    {
        internal static WorldSnapshot Empty() =>
            new(StorageSnapshot.Empty(), Array.Empty<EntityRow>(), Array.Empty<ComponentRow>(), Array.Empty<RegistryMapping>());
    }

    internal sealed class SqliteDatabase : IDisposable
    {
        private const string GlobalGeneration = "00000000000000000000000000000000";
        private static readonly string FrameworkVersion = typeof(SqliteDatabase).Assembly.GetName().Version!.ToString(3);
        private static readonly Lazy<bool> SQLite = new(() =>
        {
            SQLitePCL.Batteries_V2.Init();
            var version = SQLitePCL.raw.sqlite3_libversion().utf8_to_string();
            if (version != "3.53.4")
            {
                throw new InvalidOperationException($"StellarWorks requires its bundled SQLite 3.53.4, but loaded {version}.");
            }
            return true;
        });

        private readonly SqliteConnection _connection;
        internal Guid WorldId { get; }

        internal SqliteDatabase(string path, string kind, Guid? expectedId, bool readOnly = false)
        {
            if (!readOnly)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            }
            _connection = Open(path, readOnly);
            try
            {
                Initialize(_connection, readOnly);
                using var transaction = _connection.BeginTransaction(deferred: readOnly);
                if (!readOnly)
                {
                    Execute(_connection, transaction, """
                        INSERT OR IGNORE INTO SaveMetadata VALUES (1,$world,$kind,$framework)
                        """, ("$world", (expectedId ?? Guid.NewGuid()).ToString("N")), ("$kind", kind),
                    ("$framework", FrameworkVersion));
                }
                using (var command = Command(_connection, transaction, "SELECT WorldId, Kind FROM SaveMetadata WHERE Singleton=1"))
                {
                    using (var reader = command.ExecuteReader())
                    {
                        if (!reader.Read() || reader.GetString(1) != kind ||
                            !Guid.TryParseExact(reader.GetString(0), "N", out var id) ||
                            (expectedId.HasValue && expectedId.Value != id))
                        {
                            throw new InvalidDataException($"Database identity mismatch in '{path}'.");
                        }
                        WorldId = id;
                    }
                }
                transaction.Commit();
            }
            catch
            {
                _connection.Dispose();
                throw;
            }
        }

        internal bool HasCompletedGeneration() =>
            Convert.ToInt64(ExecuteScalar(_connection, null, "SELECT EXISTS(SELECT 1 FROM SaveGenerations WHERE Completed=1)")) != 0;

        internal bool HasCompletedGeneration(string generation, string digest) =>
            Convert.ToInt64(ExecuteScalar(_connection, null, """
                SELECT EXISTS(SELECT 1 FROM SaveGenerations WHERE Id=$id AND NativeDigest=$digest AND Completed=1)
                """, ("$id", generation), ("$digest", digest))) != 0;

        internal bool HasGeneration(string generation) =>
            Convert.ToInt64(ExecuteScalar(_connection, null, "SELECT EXISTS(SELECT 1 FROM SaveGenerations WHERE Id=$id)",
                ("$id", generation))) != 0;

        internal void PruneGenerations(ISet<string> retained)
        {
            using var transaction = _connection.BeginTransaction();
            var expired = new List<string>();
            using (var command = Command(_connection, transaction, "SELECT Id FROM SaveGenerations"))
            using (var rows = command.ExecuteReader())
            {
                while (rows.Read())
                {
                    var id = rows.GetString(0);
                    if (!retained.Contains(id))
                    {
                        expired.Add(id);
                    }
                }
            }
            using var delete = Prepare(transaction, "DELETE FROM SaveGenerations WHERE Id=$id", "$id");
            foreach (var id in expired)
            {
                ExecutePrepared(delete, id);
            }
            transaction.Commit();
        }

        internal (WorldSnapshot Snapshot, bool Completed)? TryRead(string generation, string digest)
        {
            using var transaction = _connection.BeginTransaction(deferred: true);
            var status = ExecuteScalar(_connection, transaction,
                "SELECT Completed FROM SaveGenerations WHERE Id=$id AND NativeDigest=$digest",
                ("$id", generation), ("$digest", digest));
            if (status == null)
            {
                return null;
            }

            var mappingQuery = Convert.ToInt32(ExecuteScalar(_connection, transaction, "PRAGMA user_version")) < 3
                ? "SELECT 1,ContentId,Number FROM RegistryMappings WHERE Generation=$id"
                : "SELECT RegistryKind,ContentId,NativeNumber FROM RegistryMappings WHERE Generation=$id";
            var result = new WorldSnapshot(
                ReadStorage(transaction, generation),
                ReadRows(transaction, generation, "SELECT Id,Kind,ParentId,ContentId,NativeKey FROM Entities WHERE Generation=$id",
                    row => new EntityRow(new PersistentEntity(Guid.ParseExact(row.GetString(0), "N"), (EntityKind)row.GetInt32(1),
                            row.IsDBNull(2) ? null : Guid.ParseExact(row.GetString(2), "N"),
                            row.IsDBNull(3) ? null : ContentId.Parse(row.GetString(3))),
                        row.IsDBNull(4) ? null : row.GetString(4))),
                ReadRows(transaction, generation, "SELECT EntityId,Type,Version,Payload FROM Components WHERE Generation=$id",
                    row => new ComponentRow(Guid.ParseExact(row.GetString(0), "N"), ContentId.Parse(row.GetString(1)), row.GetInt32(2), row.GetString(3))),
                new RegistryMappings(ReadRows(transaction, generation, mappingQuery, row =>
                    new RegistryMapping((RegistryKind)row.GetInt32(0), ContentId.Parse(row.GetString(1)),
                        checked((uint)row.GetInt64(2))))).Rows);
            transaction.Commit();
            return (result, Convert.ToInt64(status) == 1);
        }

        internal void Stage(string id, string digest, WorldSnapshot snapshot)
        {
            using var transaction = _connection.BeginTransaction();
            Execute(_connection, transaction, "INSERT INTO SaveGenerations VALUES ($id,$digest,$utc,0)",
                ("$id", id), ("$digest", digest), ("$utc", UtcNow()));
            Execute(_connection, transaction, "UPDATE SaveMetadata SET FrameworkVersion=$version WHERE Singleton=1",
                ("$version", FrameworkVersion));
            using (var insert = Prepare(transaction, """
                INSERT INTO Entities(Generation,Id,Kind,ParentId,ContentId,NativeKey)
                VALUES ($generation,$id,$kind,$parent,$content,$native)
                """, "$generation", "$id", "$kind", "$parent", "$content", "$native"))
            {
                foreach (var row in snapshot.Entities)
                {
                    ExecutePrepared(insert, id, row.Entity.Id.ToString("N"), (int)row.Entity.Kind,
                        row.Entity.ParentId?.ToString("N"), row.Entity.Content?.ToString(), row.NativeKey);
                }
            }
            using (var insert = Prepare(transaction, "INSERT INTO Components VALUES ($generation,$entity,$type,$version,$payload)",
                       "$generation", "$entity", "$type", "$version", "$payload"))
            {
                foreach (var row in snapshot.Components)
                {
                    ExecutePrepared(insert, id, row.EntityId.ToString("N"), row.Type.ToString(), row.Version, row.Payload);
                }
            }
            using (var insert = Prepare(transaction, """
                INSERT INTO RegistryMappings(Generation,RegistryKind,ContentId,NativeNumber)
                VALUES ($generation,$kind,$content,$number)
                """, "$generation", "$kind", "$content", "$number"))
            {
                foreach (var mapping in snapshot.Mappings)
                {
                    ExecutePrepared(insert, id, (int)mapping.Kind, mapping.Id.ToString(), (long)mapping.Number);
                }
            }
            WriteStorage(transaction, id, snapshot.Storage);
            transaction.Commit();
        }

        internal void Complete(string id, string digest)
        {
            if (Execute(_connection, null, "UPDATE SaveGenerations SET Completed=1 WHERE Id=$id AND NativeDigest=$digest",
                    ("$id", id), ("$digest", digest)) != 1)
            {
                throw new InvalidDataException($"Cannot complete unknown save generation '{id}'.");
            }
        }

        internal (StorageSnapshot Snapshot, string? Revision) ReadGlobal()
        {
            using var transaction = _connection.BeginTransaction(deferred: true);
            var revision = GlobalRevision(transaction);
            var snapshot = revision == null ? StorageSnapshot.Empty() : ReadStorage(transaction, GlobalGeneration);
            transaction.Commit();
            return (snapshot, revision);
        }

        internal string WriteGlobal(StorageSnapshot snapshot, string? expectedRevision)
        {
            using var transaction = _connection.BeginTransaction();
            if (GlobalRevision(transaction) != expectedRevision)
            {
                throw new InvalidOperationException("The global database changed in another game process. Reopen StellarDrive to load its latest data.");
            }

            var revision = Guid.NewGuid().ToString("N");
            Execute(_connection, transaction, """
                INSERT INTO SaveGenerations VALUES ($id,$revision,$utc,1)
                ON CONFLICT(Id) DO UPDATE SET NativeDigest=excluded.NativeDigest
                """, ("$id", GlobalGeneration), ("$revision", revision), ("$utc", UtcNow()));
            Execute(_connection, transaction, "DELETE FROM Mods WHERE Generation=$id", ("$id", GlobalGeneration));
            WriteStorage(transaction, GlobalGeneration, snapshot);
            transaction.Commit();
            return revision;
        }

        private string? GlobalRevision(SqliteTransaction transaction) =>
            ExecuteScalar(_connection, transaction, "SELECT NativeDigest FROM SaveGenerations WHERE Id=$id",
                ("$id", GlobalGeneration)) as string;

        internal void Verify()
        {
            if (!string.Equals("ok", ExecuteScalar(_connection, null, "PRAGMA quick_check") as string, StringComparison.Ordinal) ||
                ExecuteScalar(_connection, null, "PRAGMA foreign_key_check") != null)
            {
                throw new InvalidDataException("StellarWorks SQLite integrity verification failed.");
            }
        }

        internal void Backup(string destination, string? preservePrevious = null)
        {
            var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(destination))!);
            try
            {
                using (var backup = Open(temporary, readOnly: false))
                {
                    _connection.BackupDatabase(backup);
                    if (!string.Equals("ok", ExecuteScalar(backup, null, "PRAGMA quick_check") as string, StringComparison.Ordinal))
                    {
                        throw new InvalidDataException("SQLite produced an invalid backup.");
                    }
                }
                if (File.Exists(destination))
                {
                    File.Replace(temporary, destination, preservePrevious);
                }
                else
                {
                    File.Move(temporary, destination);
                }
            }
            finally
            {
                if (File.Exists(temporary))
                {
                    File.Delete(temporary);
                }
            }
        }

        private StorageSnapshot ReadStorage(SqliteTransaction transaction, string generation)
        {
            var versions = ReadRows(transaction, generation, "SELECT Owner,SchemaVersion FROM Mods WHERE Generation=$id",
                row => (row.GetString(0), row.GetInt32(1))).ToDictionary(pair => pair.Item1, pair => pair.Item2, StringComparer.Ordinal);
            var values = ReadRows(transaction, generation, """
                SELECT Owner,Scope,ScopeId,Key,Payload,EncodingVersion FROM ModData WHERE Generation=$id
                """, row =>
            {
                if (row.GetInt32(5) != 1)
                {
                    throw new InvalidDataException("Unsupported mod data serialization version.");
                }
                var scope = new ScopeKey((StorageScope)row.GetInt32(1), row.IsDBNull(2) ? Guid.Empty : Guid.ParseExact(row.GetString(2), "N"));
                return (new StorageKey(row.GetString(0), scope, row.GetString(3)), row.GetString(4));
            }).ToDictionary(pair => pair.Item1, pair => pair.Item2);
            return new StorageSnapshot(versions, values);
        }

        private void WriteStorage(SqliteTransaction transaction, string id, StorageSnapshot storage)
        {
            using (var insert = Prepare(transaction, "INSERT INTO Mods VALUES ($generation,$owner,$version)",
                       "$generation", "$owner", "$version"))
            {
                foreach (var version in storage.Versions)
                {
                    ExecutePrepared(insert, id, version.Key, version.Value);
                }
            }
            using (var insert = Prepare(transaction,
                       "INSERT INTO ModData VALUES ($generation,$owner,$scope,$entity,$key,$payload,1)",
                       "$generation", "$owner", "$scope", "$entity", "$key", "$payload"))
            {
                foreach (var (key, payload) in storage.Values)
                {
                    ExecutePrepared(insert, id, key.Mod, (int)key.Scope.Kind,
                    key.Scope.Entity == Guid.Empty ? null : key.Scope.Entity.ToString("N"), key.Key, payload);
                }
            }
        }

        private List<T> ReadRows<T>(SqliteTransaction transaction, string id, string sql, Func<SqliteDataReader, T> read)
        {
            using var command = Command(_connection, transaction, sql, ("$id", id));
            using var reader = command.ExecuteReader();
            var result = new List<T>();
            while (reader.Read())
            {
                result.Add(read(reader));
            }
            return result;
        }

        private SqliteCommand Prepare(SqliteTransaction transaction, string sql, params string[] names)
        {
            var command = Command(_connection, transaction, sql, names.Select(name => (name, (object?)null)).ToArray());
            command.Prepare();
            return command;
        }

        private static void ExecutePrepared(SqliteCommand command, params object?[] values)
        {
            for (var i = 0; i < values.Length; i++)
            {
                command.Parameters[i].Value = values[i] ?? DBNull.Value;
            }
            command.ExecuteNonQuery();
        }

        private static SqliteConnection Open(string path, bool readOnly)
        {
            _ = SQLite.Value;
            var builder = new SqliteConnectionStringBuilder
            {
                DataSource = Path.GetFullPath(path), Pooling = false, ForeignKeys = true, DefaultTimeout = 4,
                Mode = readOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWriteCreate
            };
            var connection = new SqliteConnection(builder.ToString());
            try
            {
                connection.Open();
                if (!readOnly)
                {
                    if (!string.Equals(ExecuteScalar(connection, null, "PRAGMA journal_mode=DELETE") as string,
                            "delete", StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidDataException("Unable to use the StellarWorks SQLite rollback journal.");
                    }
                    Execute(connection, null, "PRAGMA synchronous=FULL");
                }
                return connection;
            }
            catch
            {
                connection.Dispose();
                throw;
            }
        }

        public void Dispose() => _connection.Dispose();
    }
}
