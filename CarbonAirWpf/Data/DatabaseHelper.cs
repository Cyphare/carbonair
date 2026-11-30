using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Globalization;
using System.IO;
using CarbonAirWpf.Models;
using Microsoft.Data.Sqlite;
using Npgsql;

namespace CarbonAirWpf.Data
{
    public record UserDbRecord(int Id, string Username, string Role, string Email, string City);

    /// <summary>
    /// Dual-mode database helper supporting zero-config SQLite (default) and PostgreSQL server.
    /// </summary>
    public class DatabaseHelper
    {
        private readonly DatabaseConfig? _overrideConfig;

        public DatabaseHelper(DatabaseConfig? config = null)
        {
            _overrideConfig = config;
        }

        private DatabaseConfig ActiveConfig => _overrideConfig ?? AppConfigManager.Current.Database;

        public bool IsPostgreSql =>
            string.Equals(ActiveConfig.Provider, "PostgreSQL", StringComparison.OrdinalIgnoreCase);

        public string ResolvedSqlitePath
        {
            get
            {
                string raw = string.IsNullOrWhiteSpace(ActiveConfig.SqlitePath)
                    ? "carbonair.db"
                    : ActiveConfig.SqlitePath.Trim();

                return Path.IsPathRooted(raw)
                    ? raw
                    : Path.Combine(AppContext.BaseDirectory, raw);
            }
        }

        private string BuildPostgreSqlConnectionString(string? databaseOverride = null)
        {
            var pg = ActiveConfig.PostgreSql;
            var builder = new NpgsqlConnectionStringBuilder
            {
                Host = string.IsNullOrWhiteSpace(pg.Host) ? "127.0.0.1" : pg.Host.Trim(),
                Port = pg.Port > 0 ? pg.Port : 5432,
                Database = databaseOverride ?? (string.IsNullOrWhiteSpace(pg.Database) ? "carbonair_db" : pg.Database.Trim()),
                Username = string.IsNullOrWhiteSpace(pg.Username) ? "postgres" : pg.Username.Trim(),
                Password = pg.Password ?? string.Empty,
                Timeout = 5,
                CommandTimeout = 10
            };
            return builder.ConnectionString;
        }

        private DbConnection CreateConnection()
        {
            if (IsPostgreSql)
            {
                return new NpgsqlConnection(BuildPostgreSqlConnectionString());
            }

            string dbPath = ResolvedSqlitePath;
            string? dir = Path.GetDirectoryName(dbPath);
            if (!string.IsNullOrWhiteSpace(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }

            string connStr = new SqliteConnectionStringBuilder
            {
                DataSource = dbPath,
                ForeignKeys = true
            }.ConnectionString;

            return new SqliteConnection(connStr);
        }

        public static (bool Success, string Message) InitializeDefaultDatabase()
        {
            return new DatabaseHelper().InitializeDatabase();
        }

        public (bool Success, string Message) TestConnection()
        {
            try
            {
                if (IsPostgreSql)
                {
                    try
                    {
                        using var conn = new NpgsqlConnection(BuildPostgreSqlConnectionString());
                        conn.Open();
                        return (true, $"Koneksi PostgreSQL berhasil ({ActiveConfig.PostgreSql.Host}:{ActiveConfig.PostgreSql.Port}/{ActiveConfig.PostgreSql.Database}).");
                    }
                    catch (PostgresException pgEx) when (pgEx.SqlState == "3D000")
                    {
                        using var maintConn = new NpgsqlConnection(BuildPostgreSqlConnectionString("postgres"));
                        maintConn.Open();
                        return (true, $"Server PostgreSQL aktif! Database '{ActiveConfig.PostgreSql.Database}' belum ada dan akan dibuat otomatis saat disimpan.");
                    }
                }
                else
                {
                    using var conn = CreateConnection();
                    conn.Open();
                    return (true, $"Koneksi SQLite siap digunakan ({ResolvedSqlitePath}).");
                }
            }
            catch (Exception ex)
            {
                return (false, $"Gagal terhubung ke database ({ActiveConfig.Provider}): {ex.Message}");
            }
        }

        public (bool Success, string Message) InitializeDatabase()
        {
            try
            {
                if (IsPostgreSql)
                {
                    EnsurePostgreSqlDatabaseExists();
                }

                using var conn = CreateConnection();
                conn.Open();

                if (IsPostgreSql)
                {
                    string ddlPg = @"
                        CREATE TABLE IF NOT EXISTS users (
                            id SERIAL PRIMARY KEY,
                            username VARCHAR(50) UNIQUE NOT NULL,
                            password VARCHAR(100) NOT NULL,
                            role VARCHAR(50) NOT NULL,
                            email VARCHAR(120) NOT NULL DEFAULT '',
                            city VARCHAR(100) NOT NULL DEFAULT 'Yogyakarta'
                        );

                        ALTER TABLE users ADD COLUMN IF NOT EXISTS email VARCHAR(120) NOT NULL DEFAULT '';
                        ALTER TABLE users ADD COLUMN IF NOT EXISTS city VARCHAR(100) NOT NULL DEFAULT 'Yogyakarta';

                        CREATE TABLE IF NOT EXISTS emission_logs (
                            id SERIAL PRIMARY KEY,
                            user_id INTEGER NOT NULL REFERENCES users(id) ON DELETE CASCADE,
                            energy_type VARCHAR(20) NOT NULL,
                            log_date VARCHAR(30) NOT NULL,
                            amount NUMERIC(10,2) NOT NULL,
                            co2_emission NUMERIC(10,2) NOT NULL
                        );
                    ";
                    using var cmd = conn.CreateCommand();
                    cmd.CommandText = ddlPg;
                    cmd.ExecuteNonQuery();

                    MigratePostgreSqlEmissionLogsIfNeeded(conn);

                    using var idxCmd = conn.CreateCommand();
                    idxCmd.CommandText = @"
                        CREATE INDEX IF NOT EXISTS idx_emission_logs_user_date
                            ON emission_logs (user_id, log_date DESC, id DESC);
                    ";
                    idxCmd.ExecuteNonQuery();
                }
                else
                {
                    string ddlSqlite = @"
                        CREATE TABLE IF NOT EXISTS users (
                            id INTEGER PRIMARY KEY AUTOINCREMENT,
                            username TEXT UNIQUE NOT NULL,
                            password TEXT NOT NULL,
                            role TEXT NOT NULL,
                            email TEXT NOT NULL DEFAULT '',
                            city TEXT NOT NULL DEFAULT 'Yogyakarta'
                        );

                        CREATE TABLE IF NOT EXISTS emission_logs (
                            id INTEGER PRIMARY KEY AUTOINCREMENT,
                            user_id INTEGER NOT NULL,
                            energy_type TEXT NOT NULL,
                            log_date TEXT NOT NULL,
                            amount REAL NOT NULL,
                            co2_emission REAL NOT NULL,
                            FOREIGN KEY (user_id) REFERENCES users(id) ON DELETE CASCADE
                        );
                    ";
                    using var cmd = conn.CreateCommand();
                    cmd.CommandText = ddlSqlite;
                    cmd.ExecuteNonQuery();

                    EnsureSqliteColumn(conn, "users", "email", "TEXT NOT NULL DEFAULT ''");
                    EnsureSqliteColumn(conn, "users", "city", "TEXT NOT NULL DEFAULT 'Yogyakarta'");

                    MigrateSqliteEmissionLogsIfNeeded(conn);

                    using var idxCmd = conn.CreateCommand();
                    idxCmd.CommandText = @"
                        CREATE INDEX IF NOT EXISTS idx_emission_logs_user_date
                            ON emission_logs (user_id, log_date DESC, id DESC);
                    ";
                    idxCmd.ExecuteNonQuery();
                }

                SeedInitialDataIfEmpty(conn);
                return (true, $"Inisialisasi database {ActiveConfig.Provider} berhasil.");
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[Database Init Error]: {ex.Message}");
                return (false, $"Gagal inisialisasi database ({ActiveConfig.Provider}): {ex.Message}");
            }
        }

        private void EnsurePostgreSqlDatabaseExists()
        {
            string targetDb = string.IsNullOrWhiteSpace(ActiveConfig.PostgreSql.Database)
                ? "carbonair_db"
                : ActiveConfig.PostgreSql.Database.Trim();

            using var maintConn = new NpgsqlConnection(BuildPostgreSqlConnectionString("postgres"));
            maintConn.Open();

            using var checkCmd = new NpgsqlCommand("SELECT 1 FROM pg_database WHERE datname = @db", maintConn);
            checkCmd.Parameters.AddWithValue("db", targetDb);
            object? exists = checkCmd.ExecuteScalar();

            if (exists == null)
            {
                string safeIdent = targetDb.Replace("\"", "\"\"");
                using var createCmd = new NpgsqlCommand($"CREATE DATABASE \"{safeIdent}\"", maintConn);
                createCmd.ExecuteNonQuery();
            }
        }

        private static void EnsureSqliteColumn(DbConnection conn, string table, string column, string definition)
        {
            bool found = false;
            using (var pragmaCmd = conn.CreateCommand())
            {
                pragmaCmd.CommandText = $"PRAGMA table_info({table});";
                using var reader = pragmaCmd.ExecuteReader();
                while (reader.Read())
                {
                    if (string.Equals(reader.GetString(1), column, StringComparison.OrdinalIgnoreCase))
                    {
                        found = true;
                        break;
                    }
                }
            }

            if (!found)
            {
                using var alterCmd = conn.CreateCommand();
                alterCmd.CommandText = $"ALTER TABLE {table} ADD COLUMN {column} {definition};";
                alterCmd.ExecuteNonQuery();
            }
        }

        private static void MigratePostgreSqlEmissionLogsIfNeeded(DbConnection conn)
        {
            bool hasUserId = false;
            bool hasUsername = false;

            using (var checkCmd = conn.CreateCommand())
            {
                checkCmd.CommandText = @"
                    SELECT column_name
                    FROM information_schema.columns
                    WHERE table_schema = current_schema()
                      AND table_name = 'emission_logs';";
                using var reader = checkCmd.ExecuteReader();
                while (reader.Read())
                {
                    string col = reader.GetString(0);
                    if (string.Equals(col, "user_id", StringComparison.OrdinalIgnoreCase)) hasUserId = true;
                    if (string.Equals(col, "username", StringComparison.OrdinalIgnoreCase)) hasUsername = true;
                }
            }

            if (hasUserId && !hasUsername)
            {
                return;
            }

            using var tx = conn.BeginTransaction();
            try
            {
                if (!hasUserId)
                {
                    using var addColCmd = conn.CreateCommand();
                    addColCmd.Transaction = tx;
                    addColCmd.CommandText = "ALTER TABLE emission_logs ADD COLUMN IF NOT EXISTS user_id INTEGER;";
                    addColCmd.ExecuteNonQuery();
                }

                if (hasUsername)
                {
                    using var backfillCmd = conn.CreateCommand();
                    backfillCmd.Transaction = tx;
                    backfillCmd.CommandText = @"
                        UPDATE emission_logs e
                        SET user_id = u.id
                        FROM users u
                        WHERE e.user_id IS NULL
                          AND LOWER(TRIM(e.username)) = LOWER(TRIM(u.username));";
                    backfillCmd.ExecuteNonQuery();
                }

                using (var delOrphanCmd = conn.CreateCommand())
                {
                    delOrphanCmd.Transaction = tx;
                    delOrphanCmd.CommandText = "DELETE FROM emission_logs WHERE user_id IS NULL;";
                    delOrphanCmd.ExecuteNonQuery();
                }

                using (var notNullCmd = conn.CreateCommand())
                {
                    notNullCmd.Transaction = tx;
                    notNullCmd.CommandText = "ALTER TABLE emission_logs ALTER COLUMN user_id SET NOT NULL;";
                    notNullCmd.ExecuteNonQuery();
                }

                using (var fkCmd = conn.CreateCommand())
                {
                    fkCmd.Transaction = tx;
                    fkCmd.CommandText = @"
                        DO $$
                        BEGIN
                            IF NOT EXISTS (
                                SELECT 1 FROM pg_constraint
                                WHERE conrelid = 'emission_logs'::regclass
                                  AND contype = 'f'
                            ) THEN
                                ALTER TABLE emission_logs
                                    ADD CONSTRAINT fk_emission_logs_user
                                    FOREIGN KEY (user_id) REFERENCES users(id)
                                    ON DELETE CASCADE;
                            END IF;
                        END $$;";
                    fkCmd.ExecuteNonQuery();
                }

                if (hasUsername)
                {
                    using var dropColCmd = conn.CreateCommand();
                    dropColCmd.Transaction = tx;
                    dropColCmd.CommandText = "ALTER TABLE emission_logs DROP COLUMN IF EXISTS username;";
                    dropColCmd.ExecuteNonQuery();
                }

                tx.Commit();
            }
            catch
            {
                tx.Rollback();
                throw;
            }
        }

        private static void MigrateSqliteEmissionLogsIfNeeded(DbConnection conn)
        {
            bool hasUserId = false;
            bool hasUsername = false;

            using (var pragmaCmd = conn.CreateCommand())
            {
                pragmaCmd.CommandText = "PRAGMA table_info(emission_logs);";
                using var reader = pragmaCmd.ExecuteReader();
                while (reader.Read())
                {
                    string col = reader.GetString(1);
                    if (string.Equals(col, "user_id", StringComparison.OrdinalIgnoreCase)) hasUserId = true;
                    if (string.Equals(col, "username", StringComparison.OrdinalIgnoreCase)) hasUsername = true;
                }
            }

            if (hasUserId && !hasUsername)
            {
                return;
            }

            using (var fkOffCmd = conn.CreateCommand())
            {
                fkOffCmd.CommandText = "PRAGMA foreign_keys = OFF;";
                fkOffCmd.ExecuteNonQuery();
            }

            try
            {
                using var tx = conn.BeginTransaction();
                try
                {
                    using (var createNewCmd = conn.CreateCommand())
                    {
                        createNewCmd.Transaction = tx;
                        createNewCmd.CommandText = @"
                            CREATE TABLE emission_logs_new (
                                id INTEGER PRIMARY KEY AUTOINCREMENT,
                                user_id INTEGER NOT NULL,
                                energy_type TEXT NOT NULL,
                                log_date TEXT NOT NULL,
                                amount REAL NOT NULL,
                                co2_emission REAL NOT NULL,
                                FOREIGN KEY (user_id) REFERENCES users(id) ON DELETE CASCADE
                            );";
                        createNewCmd.ExecuteNonQuery();
                    }

                    if (hasUsername)
                    {
                        using var copyCmd = conn.CreateCommand();
                        copyCmd.Transaction = tx;
                        copyCmd.CommandText = !hasUserId
                            ? @"
                                INSERT INTO emission_logs_new (id, user_id, energy_type, log_date, amount, co2_emission)
                                SELECT e.id, u.id, e.energy_type, e.log_date, e.amount, e.co2_emission
                                FROM emission_logs e
                                INNER JOIN users u ON LOWER(TRIM(e.username)) = LOWER(TRIM(u.username));"
                            : @"
                                INSERT INTO emission_logs_new (id, user_id, energy_type, log_date, amount, co2_emission)
                                SELECT e.id, COALESCE(e.user_id, u.id), e.energy_type, e.log_date, e.amount, e.co2_emission
                                FROM emission_logs e
                                LEFT JOIN users u ON LOWER(TRIM(e.username)) = LOWER(TRIM(u.username))
                                WHERE COALESCE(e.user_id, u.id) IS NOT NULL;";
                        copyCmd.ExecuteNonQuery();
                    }

                    using (var dropOldCmd = conn.CreateCommand())
                    {
                        dropOldCmd.Transaction = tx;
                        dropOldCmd.CommandText = "DROP TABLE emission_logs;";
                        dropOldCmd.ExecuteNonQuery();
                    }

                    using (var renameCmd = conn.CreateCommand())
                    {
                        renameCmd.Transaction = tx;
                        renameCmd.CommandText = "ALTER TABLE emission_logs_new RENAME TO emission_logs;";
                        renameCmd.ExecuteNonQuery();
                    }

                    tx.Commit();
                }
                catch
                {
                    tx.Rollback();
                    throw;
                }
            }
            finally
            {
                using var fkOnCmd = conn.CreateCommand();
                fkOnCmd.CommandText = "PRAGMA foreign_keys = ON;";
                fkOnCmd.ExecuteNonQuery();
            }
        }

        private void SeedInitialDataIfEmpty(DbConnection conn)
        {
            using var countCmd = conn.CreateCommand();
            countCmd.CommandText = "SELECT COUNT(*) FROM users";
            long userCount = Convert.ToInt64(countCmd.ExecuteScalar(), CultureInfo.InvariantCulture);

            if (userCount > 0)
            {
                return;
            }

            int user1Id = InsertSeedUser(conn, "user1", "user1", "Pengguna Utama", "user1@carbonair.local", "Yogyakarta");
            int user2Id = InsertSeedUser(conn, "user2", "user2", "Pengguna Biasa", "user2@carbonair.local", "Jakarta");

            string today = DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            string yesterday = DateTime.Today.AddDays(-1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            string twoDaysAgo = DateTime.Today.AddDays(-2).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

            InsertSeedLog(conn, user1Id, "Listrik", twoDaysAgo, 24.0, 20.4);
            InsertSeedLog(conn, user1Id, "BBM", yesterday, 9.0, 20.7);
            InsertSeedLog(conn, user2Id, "Listrik", today, 15.0, 12.75);
        }

        private int InsertSeedUser(DbConnection conn, string username, string password, string role, string email, string city)
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = IsPostgreSql
                ? "INSERT INTO users (username, password, role, email, city) VALUES (@u, @p, @r, @e, @c) RETURNING id;"
                : "INSERT INTO users (username, password, role, email, city) VALUES (@u, @p, @r, @e, @c); SELECT last_insert_rowid();";
            AddParam(cmd, "u", username);
            AddParam(cmd, "p", password);
            AddParam(cmd, "r", role);
            AddParam(cmd, "e", email);
            AddParam(cmd, "c", city);
            return Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
        }

        private static void InsertSeedLog(DbConnection conn, int userId, string energyType, string logDate, double amount, double co2)
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "INSERT INTO emission_logs (user_id, energy_type, log_date, amount, co2_emission) VALUES (@uid, @t, @d, @a, @c)";
            AddParam(cmd, "uid", userId);
            AddParam(cmd, "t", energyType);
            AddParam(cmd, "d", logDate);
            AddParam(cmd, "a", (decimal)amount);
            AddParam(cmd, "c", (decimal)co2);
            cmd.ExecuteNonQuery();
        }

        public UserDbRecord? GetUserFromDb(string username, string password)
        {
            using var conn = CreateConnection();
            conn.Open();

            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT id, username, role, email, city FROM users WHERE username = @u AND password = @p LIMIT 1";
            AddParam(cmd, "u", username.Trim());
            AddParam(cmd, "p", password.Trim());

            using var reader = cmd.ExecuteReader();
            if (reader.Read())
            {
                return new UserDbRecord(
                    reader.GetInt32(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.IsDBNull(3) ? string.Empty : reader.GetString(3),
                    reader.IsDBNull(4) || string.IsNullOrWhiteSpace(reader.GetString(4)) ? "Yogyakarta" : reader.GetString(4)
                );
            }

            return null;
        }

        public UserDbRecord? GetUserProfile(string username)
        {
            using var conn = CreateConnection();
            conn.Open();

            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT id, username, role, email, city FROM users WHERE username = @u LIMIT 1";
            AddParam(cmd, "u", username.Trim());

            using var reader = cmd.ExecuteReader();
            if (reader.Read())
            {
                return new UserDbRecord(
                    reader.GetInt32(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.IsDBNull(3) ? string.Empty : reader.GetString(3),
                    reader.IsDBNull(4) || string.IsNullOrWhiteSpace(reader.GetString(4)) ? "Yogyakarta" : reader.GetString(4)
                );
            }

            return null;
        }

        public bool UserExists(string username)
        {
            using var conn = CreateConnection();
            conn.Open();

            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM users WHERE LOWER(username) = LOWER(@u)";
            AddParam(cmd, "u", username.Trim());
            long count = Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
            return count > 0;
        }

        public bool RegisterUser(string username, string password, string role, string email, string city)
        {
            if (UserExists(username))
            {
                return false;
            }

            using var conn = CreateConnection();
            conn.Open();

            using var cmd = conn.CreateCommand();
            cmd.CommandText = "INSERT INTO users (username, password, role, email, city) VALUES (@u, @p, @r, @e, @c)";
            AddParam(cmd, "u", username.Trim());
            AddParam(cmd, "p", password.Trim());
            AddParam(cmd, "r", string.IsNullOrWhiteSpace(role) ? "Pengguna Biasa" : role.Trim());
            AddParam(cmd, "e", email.Trim());
            AddParam(cmd, "c", string.IsNullOrWhiteSpace(city) ? "Yogyakarta" : city.Trim());

            return cmd.ExecuteNonQuery() > 0;
        }

        public bool UpdateUserProfile(string username, string email, string city)
        {
            using var conn = CreateConnection();
            conn.Open();

            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE users SET email = @e, city = @c WHERE username = @u";
            AddParam(cmd, "e", email.Trim());
            AddParam(cmd, "c", string.IsNullOrWhiteSpace(city) ? "Yogyakarta" : city.Trim());
            AddParam(cmd, "u", username.Trim());

            return cmd.ExecuteNonQuery() > 0;
        }

        public bool UpdateUserPassword(string username, string oldPassword, string newPassword)
        {
            using var conn = CreateConnection();
            conn.Open();

            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE users SET password = @np WHERE username = @u AND password = @op";
            AddParam(cmd, "np", newPassword.Trim());
            AddParam(cmd, "u", username.Trim());
            AddParam(cmd, "op", oldPassword.Trim());

            return cmd.ExecuteNonQuery() > 0;
        }

        public List<UserDbRecord> GetAllUsers()
        {
            var users = new List<UserDbRecord>();
            using var conn = CreateConnection();
            conn.Open();

            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT id, username, role, email, city FROM users ORDER BY id ASC";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                users.Add(new UserDbRecord(
                    reader.GetInt32(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.IsDBNull(3) ? string.Empty : reader.GetString(3),
                    reader.IsDBNull(4) || string.IsNullOrWhiteSpace(reader.GetString(4)) ? "Yogyakarta" : reader.GetString(4)
                ));
            }
            return users;
        }

        public List<string> GetAllUsernames()
        {
            var usernames = new List<string>();
            using var conn = CreateConnection();
            conn.Open();

            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT username FROM users ORDER BY id ASC";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                usernames.Add(reader.GetString(0));
            }
            return usernames;
        }

        public List<EmissionRecord> GetEmissionLogsFromDb(int userId, string? energyType = null)
        {
            var logs = new List<EmissionRecord>();
            try
            {
                using var conn = CreateConnection();
                conn.Open();

                using var cmd = conn.CreateCommand();
                bool filterEnergy = !string.IsNullOrWhiteSpace(energyType) &&
                                    !string.Equals(energyType, "Semua", StringComparison.OrdinalIgnoreCase);

                cmd.CommandText = filterEnergy
                    ? @"SELECT e.id, e.user_id, u.username, e.energy_type, e.log_date, e.amount, e.co2_emission
                        FROM emission_logs e
                        INNER JOIN users u ON u.id = e.user_id
                        WHERE e.user_id = @uid AND LOWER(e.energy_type) = LOWER(@t)
                        ORDER BY e.log_date DESC, e.id DESC"
                    : @"SELECT e.id, e.user_id, u.username, e.energy_type, e.log_date, e.amount, e.co2_emission
                        FROM emission_logs e
                        INNER JOIN users u ON u.id = e.user_id
                        WHERE e.user_id = @uid
                        ORDER BY e.log_date DESC, e.id DESC";

                AddParam(cmd, "uid", userId);
                if (filterEnergy)
                {
                    AddParam(cmd, "t", energyType!.Trim());
                }

                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    logs.Add(new EmissionRecord
                    {
                        Id = reader.GetInt32(0),
                        UserId = reader.GetInt32(1),
                        Username = reader.GetString(2),
                        EnergyType = reader.GetString(3),
                        Date = reader.GetString(4),
                        Amount = Convert.ToDouble(reader.GetValue(5), CultureInfo.InvariantCulture),
                        Co2 = Convert.ToDouble(reader.GetValue(6), CultureInfo.InvariantCulture)
                    });
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[GetEmissionLogs Error]: {ex.Message}");
            }
            return logs;
        }

        public int InsertEmissionLogToDb(EmissionRecord record)
        {
            try
            {
                using var conn = CreateConnection();
                conn.Open();

                using var cmd = conn.CreateCommand();
                if (IsPostgreSql)
                {
                    cmd.CommandText = @"INSERT INTO emission_logs (user_id, energy_type, log_date, amount, co2_emission)
                                        VALUES (@uid, @t, @d, @a, @c) RETURNING id;";
                }
                else
                {
                    cmd.CommandText = @"INSERT INTO emission_logs (user_id, energy_type, log_date, amount, co2_emission)
                                        VALUES (@uid, @t, @d, @a, @c);
                                        SELECT last_insert_rowid();";
                }

                AddParam(cmd, "uid", record.UserId);
                AddParam(cmd, "t", record.EnergyType);
                AddParam(cmd, "d", record.Date);
                AddParam(cmd, "a", (decimal)record.Amount);
                AddParam(cmd, "c", (decimal)record.Co2);

                object? idObj = cmd.ExecuteScalar();
                int newId = Convert.ToInt32(idObj, CultureInfo.InvariantCulture);
                record.Id = newId;
                return newId;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[InsertEmissionLog Error]: {ex.Message}");
                return 0;
            }
        }

        public bool UpdateEmissionLogInDb(EmissionRecord record)
        {
            try
            {
                using var conn = CreateConnection();
                conn.Open();

                using var cmd = conn.CreateCommand();
                cmd.CommandText = @"UPDATE emission_logs
                                    SET energy_type = @t, log_date = @d, amount = @a, co2_emission = @c
                                    WHERE id = @id AND user_id = @uid;";
                AddParam(cmd, "t", record.EnergyType);
                AddParam(cmd, "d", record.Date);
                AddParam(cmd, "a", (decimal)record.Amount);
                AddParam(cmd, "c", (decimal)record.Co2);
                AddParam(cmd, "id", record.Id);
                AddParam(cmd, "uid", record.UserId);

                return cmd.ExecuteNonQuery() > 0;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[UpdateEmissionLog Error]: {ex.Message}");
                return false;
            }
        }

        public bool DeleteEmissionLogFromDb(int id, int userId)
        {
            try
            {
                using var conn = CreateConnection();
                conn.Open();

                using var cmd = conn.CreateCommand();
                cmd.CommandText = "DELETE FROM emission_logs WHERE id = @id AND user_id = @uid;";
                AddParam(cmd, "id", id);
                AddParam(cmd, "uid", userId);

                return cmd.ExecuteNonQuery() > 0;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[DeleteEmissionLog Error]: {ex.Message}");
                return false;
            }
        }

        private static void AddParam(DbCommand cmd, string name, object value)
        {
            var param = cmd.CreateParameter();
            param.ParameterName = name;
            param.Value = value ?? DBNull.Value;
            cmd.Parameters.Add(param);
        }
    }
}
