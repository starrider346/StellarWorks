using Microsoft.Data.Sqlite;

namespace StellarWorks.Persistence
{
    internal static class DatabaseSchema
    {
        internal const int ApplicationId = 0x5354574B;
        internal const int CurrentVersion = 3;

        private static readonly string[] Migrations =
        {
            """
            CREATE TABLE Migrations (
                Version INTEGER PRIMARY KEY, AppliedUtc TEXT NOT NULL
            );
            CREATE TABLE SaveMetadata (
                Singleton INTEGER PRIMARY KEY CHECK(Singleton = 1),
                WorldId TEXT NOT NULL, Kind TEXT NOT NULL CHECK(Kind IN ('world', 'global')),
                FrameworkVersion TEXT NOT NULL
            );
            CREATE TABLE SaveGenerations (
                Id TEXT PRIMARY KEY, NativeDigest TEXT NOT NULL,
                CreatedUtc TEXT NOT NULL, Completed INTEGER NOT NULL CHECK(Completed IN (0, 1))
            );
            CREATE TABLE Mods (
                Generation TEXT NOT NULL REFERENCES SaveGenerations(Id) ON DELETE CASCADE,
                Owner TEXT NOT NULL, SchemaVersion INTEGER NOT NULL CHECK(SchemaVersion >= 1),
                PRIMARY KEY(Generation, Owner)
            );
            CREATE TABLE Entities (
                Generation TEXT NOT NULL REFERENCES SaveGenerations(Id) ON DELETE CASCADE,
                Id TEXT NOT NULL, Kind INTEGER NOT NULL CHECK(Kind BETWEEN 1 AND 4),
                ParentId TEXT, ContentId TEXT, NativeKey TEXT, Health REAL,
                PRIMARY KEY(Generation, Id),
                UNIQUE(Generation, Kind, NativeKey),
                FOREIGN KEY(Generation, ParentId) REFERENCES Entities(Generation, Id) DEFERRABLE INITIALLY DEFERRED
            );
            CREATE TABLE Components (
                Generation TEXT NOT NULL,
                EntityId TEXT NOT NULL, Type TEXT NOT NULL, Version INTEGER NOT NULL CHECK(Version >= 1),
                Payload TEXT NOT NULL,
                PRIMARY KEY(Generation, EntityId, Type),
                FOREIGN KEY(Generation, EntityId) REFERENCES Entities(Generation, Id) ON DELETE CASCADE
            );
            CREATE TABLE ModData (
                Generation TEXT NOT NULL, Owner TEXT NOT NULL,
                Scope INTEGER NOT NULL CHECK(Scope BETWEEN 0 AND 5),
                ScopeId TEXT, Key TEXT NOT NULL, Payload TEXT NOT NULL,
                EncodingVersion INTEGER NOT NULL CHECK(EncodingVersion >= 1),
                CHECK((Scope IN (0, 1) AND ScopeId IS NULL) OR (Scope > 1 AND ScopeId IS NOT NULL)),
                FOREIGN KEY(Generation, Owner) REFERENCES Mods(Generation, Owner) ON DELETE CASCADE,
                FOREIGN KEY(Generation, ScopeId) REFERENCES Entities(Generation, Id) ON DELETE CASCADE
            );
            CREATE UNIQUE INDEX ModDataKey ON ModData(Generation, Owner, Scope, ifnull(ScopeId, ''), Key);
            CREATE TABLE RegistryMappings (
                Generation TEXT NOT NULL REFERENCES SaveGenerations(Id) ON DELETE CASCADE,
                ContentId TEXT NOT NULL, Number INTEGER NOT NULL CHECK(Number BETWEEN 1 AND 65535),
                PRIMARY KEY(Generation, ContentId), UNIQUE(Generation, Number)
            );
            """,
            """
            CREATE INDEX ModDataEntity ON ModData(Generation, ScopeId);
            CREATE INDEX EntitiesParent ON Entities(Generation, ParentId);
            CREATE INDEX SaveGenerationsCreated ON SaveGenerations(CreatedUtc);
            """,
            """
            ALTER TABLE RegistryMappings RENAME TO PartMappingsV2;
            CREATE TABLE RegistryMappings (
                Generation TEXT NOT NULL REFERENCES SaveGenerations(Id) ON DELETE CASCADE,
                RegistryKind INTEGER NOT NULL CHECK(RegistryKind IN (1,2,3)),
                ContentId TEXT NOT NULL,
                NativeNumber INTEGER NOT NULL CHECK(typeof(NativeNumber) = 'integer' AND
                    NativeNumber BETWEEN 1 AND CASE RegistryKind WHEN 2 THEN 4294967295 ELSE 65535 END),
                PRIMARY KEY(Generation,RegistryKind,ContentId), UNIQUE(Generation,RegistryKind,NativeNumber)
            );
            INSERT INTO RegistryMappings SELECT Generation,1,ContentId,Number FROM PartMappingsV2;
            DROP TABLE PartMappingsV2;
            """
        };

        internal static void Initialize(SqliteConnection connection, bool readOnly)
        {
            if (Convert.ToInt32(ExecuteScalar(connection, null, "PRAGMA foreign_keys")) != 1)
            {
                throw new InvalidDataException("SQLite foreign key enforcement is unavailable.");
            }

            using var transaction = connection.BeginTransaction(deferred: readOnly);
            var app = Convert.ToInt32(ExecuteScalar(connection, transaction, "PRAGMA application_id"));
            var version = Convert.ToInt32(ExecuteScalar(connection, transaction, "PRAGMA user_version"));
            if (app != ApplicationId &&
                (app != 0 || version != 0 || readOnly ||
                 Convert.ToInt32(ExecuteScalar(connection, transaction,
                     "SELECT count(*) FROM sqlite_master WHERE name NOT LIKE 'sqlite_%'")) != 0))
            {
                throw new InvalidDataException("This file is not a StellarWorks database.");
            }

            if (version > CurrentVersion || (readOnly && version == 0))
            {
                throw new InvalidDataException($"Unsupported StellarWorks database schema {version}.");
            }

            if (!readOnly)
            {
                Execute(connection, transaction, $"PRAGMA application_id = {ApplicationId}");
                for (var index = version; index < CurrentVersion; index++)
                {
                    Execute(connection, transaction, Migrations[index]);
                    Execute(connection, transaction, "INSERT INTO Migrations VALUES ($version, $utc)",
                        ("$version", index + 1), ("$utc", UtcNow()));
                    Execute(connection, transaction, $"PRAGMA user_version = {index + 1}");
                }
            }

            transaction.Commit();
        }

        internal static string UtcNow() => DateTime.UtcNow.ToString("O", System.Globalization.CultureInfo.InvariantCulture);

        internal static object? ExecuteScalar(SqliteConnection connection, SqliteTransaction? transaction, string sql,
            params (string Name, object? Value)[] bindings)
        {
            using var command = Command(connection, transaction, sql, bindings);
            return command.ExecuteScalar();
        }

        internal static int Execute(SqliteConnection connection, SqliteTransaction? transaction, string sql,
            params (string Name, object? Value)[] bindings)
        {
            using var command = Command(connection, transaction, sql, bindings);
            return command.ExecuteNonQuery();
        }

        internal static SqliteCommand Command(SqliteConnection connection, SqliteTransaction? transaction, string sql,
            params (string Name, object? Value)[] bindings)
        {
            var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = sql;
            foreach (var (name, value) in bindings)
            {
                command.Parameters.AddWithValue(name, value ?? DBNull.Value);
            }
            return command;
        }
    }
}
