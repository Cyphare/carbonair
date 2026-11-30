using System;
using System.IO;
using System.Linq;
using CarbonAirWpf.Data;
using CarbonAirWpf.Models;
using CarbonAirWpf.Services;
using Microsoft.Data.Sqlite;
using Xunit;

namespace CarbonAir.Tests
{
    public class DatabaseAndServicesTests : IDisposable
    {
        private readonly string _tempDir;

        public DatabaseAndServicesTests()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "CarbonAirTests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);
        }

        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
            try
            {
                if (Directory.Exists(_tempDir))
                {
                    Directory.Delete(_tempDir, recursive: true);
                }
            }
            catch
            {
                // Ignore temp cleanup locks
            }
        }

        private DatabaseHelper CreateIsolatedDb(out string dbPath)
        {
            dbPath = Path.Combine(_tempDir, $"test_{Guid.NewGuid():N}.db");
            var cfg = new DatabaseConfig
            {
                Provider = "SQLite",
                SqlitePath = dbPath
            };
            return new DatabaseHelper(cfg);
        }

        [Fact]
        public void InitializeDatabase_CreatesTablesAndSeedsOnce()
        {
            var db = CreateIsolatedDb(out string dbPath);

            var (ok, msg) = db.InitializeDatabase();
            Assert.True(ok, msg);
            Assert.True(File.Exists(dbPath));

            var users = db.GetAllUsernames();
            Assert.Contains("user1", users);
            Assert.Contains("user2", users);

            var user1 = db.GetUserProfile("user1");
            Assert.NotNull(user1);
            Assert.True(user1!.Id > 0);

            var user1Logs = db.GetEmissionLogsFromDb(user1.Id);
            Assert.Equal(2, user1Logs.Count);
            Assert.All(user1Logs, l =>
            {
                Assert.Equal(user1.Id, l.UserId);
                Assert.Equal("user1", l.Username);
            });

            // Delete logs, re-run InitializeDatabase, and confirm seeding does not overwrite
            foreach (var log in user1Logs)
            {
                Assert.True(db.DeleteEmissionLogFromDb(log.Id, user1.Id));
            }
            var (ok2, _) = db.InitializeDatabase();
            Assert.True(ok2);
            Assert.Empty(db.GetEmissionLogsFromDb(user1.Id));
        }

        [Fact]
        public void AuthService_LoginRegisterProfileAndPasswordWorkEndToEnd()
        {
            var db = CreateIsolatedDb(out _);
            Assert.True(db.InitializeDatabase().Success);
            var auth = new AuthService(db);

            // Seeded logins
            Account? admin = auth.Login("user1", "user1");
            Account? regular = auth.Login("user2", "user2");
            Assert.NotNull(admin);
            Assert.True(admin!.Id > 0);
            Assert.True(admin.CanManageAllUsers);
            Assert.NotNull(regular);
            Assert.True(regular!.Id > 0);
            Assert.False(regular.CanManageAllUsers);
            Assert.Null(auth.Login("user1", "wrong_pass"));

            // Register validation & duplicate guard
            Assert.False(auth.Register("ab", "1234", "a@b.c", "Jakarta").Success);
            Assert.False(auth.Register("user1", "1234", "a@b.c", "Jakarta").Success);

            var regOk = auth.Register("budi99", "rahasia", "budi@mail.id", "Bandung");
            Assert.True(regOk.Success, regOk.Message);

            Account? budi = auth.Login("budi99", "rahasia");
            Assert.NotNull(budi);
            Assert.True(budi!.Id > 0);
            Assert.Equal("Bandung", budi.City);
            Assert.Equal("budi@mail.id", budi.Email);

            // Profile update
            Assert.True(auth.UpdateProfile("budi99", "newbudi@mail.id", "Surabaya").Success);
            Account? updated = auth.GetUserAccount("budi99");
            Assert.Equal("Surabaya", updated!.City);
            Assert.Equal("newbudi@mail.id", updated.Email);

            // Password change
            Assert.False(auth.ChangePassword("budi99", "salah", "barupass").Success);
            Assert.True(auth.ChangePassword("budi99", "rahasia", "barupass").Success);
            Assert.Null(auth.Login("budi99", "rahasia"));
            Assert.NotNull(auth.Login("budi99", "barupass"));
        }

        [Fact]
        public void EmissionService_CrudFilterCsvAndRecommendationsWork()
        {
            var db = CreateIsolatedDb(out _);
            Assert.True(db.InitializeDatabase().Success);
            var service = new EmissionService(db);
            var user2 = db.GetUserProfile("user2");
            Assert.NotNull(user2);
            int user2Id = user2!.Id;

            // Validation failures
            Assert.False(service.RecordEmission(0, "Listrik", 10, "2026-11-22"));
            Assert.False(service.RecordEmission(user2Id, "Listrik", 0, "2026-11-22"));
            Assert.False(service.RecordEmission(user2Id, "Listrik", -10, "2026-11-22"));
            Assert.False(service.RecordEmission(user2Id, "Listrik", 10, "22-11-2026"));

            // Insert valid records
            Assert.True(service.RecordEmission(user2Id, "BBM", 10, "2026-11-22"));
            var allLogs = service.GetUserLogs(user2Id);
            Assert.Equal(2, allLogs.Count); // 1 seeded Listrik + 1 new BBM
            Assert.All(allLogs, l =>
            {
                Assert.Equal(user2Id, l.UserId);
                Assert.Equal("user2", l.Username);
            });

            var bbmLogs = service.GetUserLogs(user2Id, "BBM");
            Assert.Single(bbmLogs);
            Assert.Equal(23.0, bbmLogs[0].Co2, 2);

            // Update record
            int targetId = bbmLogs[0].Id;
            Assert.True(service.UpdateEmission(targetId, user2Id, "Listrik", 20, "2026-11-23"));
            var updated = service.GetUserLogs(user2Id).First(l => l.Id == targetId);
            Assert.Equal(user2Id, updated.UserId);
            Assert.Equal("user2", updated.Username);
            Assert.Equal("Listrik", updated.EnergyType);
            Assert.Equal(17.0, updated.Co2, 2);

            // CSV Export
            string csvPath = Path.Combine(_tempDir, "export.csv");
            Assert.True(service.ExportLogsToCsv(service.GetUserLogs(user2Id), csvPath));
            string csvContent = File.ReadAllText(csvPath);
            Assert.Contains("ID,Username,JenisEnergi,Tanggal,Jumlah,Satuan,EmisiCO2_kg", csvContent);
            Assert.Contains("user2,Listrik,2026-11-23,20,kWh,17.00", csvContent);

            // Delete record
            Assert.True(service.DeleteEmission(targetId, user2Id));
            Assert.Single(service.GetUserLogs(user2Id));

            // Recommendation text
            var highAqi = new AirQualityData { CityName = "Jakarta", AqiIndex = 170, MainPollutant = "PM2.5" };
            highAqi.ApplyClassification();
            string rec = service.GenerateRecommendation(highAqi, 75.0);
            Assert.Contains("PERINGATAN POLUSI", rec);
            Assert.Contains("Jakarta", rec);
        }

        [Fact]
        public void EmissionLogs_ForeignKeyPreventsOrphanInsertAndCascadesOnUserDelete()
        {
            var db = CreateIsolatedDb(out string dbPath);
            Assert.True(db.InitializeDatabase().Success);

            // Inserting a log for a non-existent user_id must fail due to FOREIGN KEY constraint
            int orphanId = db.InsertEmissionLogToDb(new EmissionRecord
            {
                UserId = 99999,
                EnergyType = "Listrik",
                Date = "2026-11-30",
                Amount = 10,
                Co2 = 8.5
            });
            Assert.Equal(0, orphanId);

            // Register a temporary user, record a log, then delete the user and verify cascade delete
            var auth = new AuthService(db);
            var service = new EmissionService(db);
            Assert.True(auth.Register("temp_fk_user", "secret", "fk@carbonair.local", "Jakarta").Success);
            var tempUser = auth.Login("temp_fk_user", "secret");
            Assert.NotNull(tempUser);
            Assert.True(service.RecordEmission(tempUser!.Id, "BBM", 5, "2026-11-30"));
            Assert.Single(service.GetUserLogs(tempUser.Id));

            using (var conn = new SqliteConnection($"Data Source={dbPath};Foreign Keys=True"))
            {
                conn.Open();
                using (var delCmd = conn.CreateCommand())
                {
                    delCmd.CommandText = "DELETE FROM users WHERE id = @id;";
                    delCmd.Parameters.AddWithValue("@id", tempUser.Id);
                    Assert.Equal(1, delCmd.ExecuteNonQuery());
                }

                using (var countCmd = conn.CreateCommand())
                {
                    countCmd.CommandText = "SELECT COUNT(*) FROM emission_logs WHERE user_id = @id;";
                    countCmd.Parameters.AddWithValue("@id", tempUser.Id);
                    long remaining = Convert.ToInt64(countCmd.ExecuteScalar());
                    Assert.Equal(0, remaining);
                }
            }
        }

        [Fact]
        public void InitializeDatabase_MigratesLegacyUsernameEmissionLogsToUserId()
        {
            string dbPath = Path.Combine(_tempDir, $"legacy_{Guid.NewGuid():N}.db");

            using (var conn = new SqliteConnection($"Data Source={dbPath}"))
            {
                conn.Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = @"
                    CREATE TABLE users (
                        id INTEGER PRIMARY KEY AUTOINCREMENT,
                        username TEXT UNIQUE NOT NULL,
                        password TEXT NOT NULL,
                        role TEXT NOT NULL,
                        email TEXT NOT NULL DEFAULT '',
                        city TEXT NOT NULL DEFAULT 'Yogyakarta'
                    );

                    CREATE TABLE emission_logs (
                        id INTEGER PRIMARY KEY AUTOINCREMENT,
                        username TEXT NOT NULL,
                        energy_type TEXT NOT NULL,
                        log_date TEXT NOT NULL,
                        amount REAL NOT NULL,
                        co2_emission REAL NOT NULL
                    );

                    INSERT INTO users (id, username, password, role, email, city) VALUES
                        (10, 'user1', 'user1', 'Pengguna Utama', 'user1@carbonair.local', 'Yogyakarta'),
                        (20, 'user2', 'user2', 'Pengguna Biasa', 'user2@carbonair.local', 'Jakarta');

                    INSERT INTO emission_logs (id, username, energy_type, log_date, amount, co2_emission) VALUES
                        (101, 'user1', 'Listrik', '2026-11-20', 12.0, 10.2),
                        (102, 'user2', 'BBM', '2026-11-21', 4.0, 9.2),
                        (103, 'ghost', 'Listrik', '2026-11-22', 8.0, 6.8);";
                cmd.ExecuteNonQuery();
            }

            var db = new DatabaseHelper(new DatabaseConfig { Provider = "SQLite", SqlitePath = dbPath });
            var (ok, msg) = db.InitializeDatabase();
            Assert.True(ok, msg);

            using (var conn = new SqliteConnection($"Data Source={dbPath}"))
            {
                conn.Open();
                using var pragma = conn.CreateCommand();
                pragma.CommandText = "PRAGMA table_info(emission_logs);";
                var columns = new System.Collections.Generic.List<string>();
                using (var reader = pragma.ExecuteReader())
                {
                    while (reader.Read())
                    {
                        columns.Add(reader.GetString(1));
                    }
                }
                Assert.Contains("user_id", columns);
                Assert.DoesNotContain("username", columns);

                using var countCmd = conn.CreateCommand();
                countCmd.CommandText = "SELECT COUNT(*) FROM emission_logs;";
                Assert.Equal(2L, Convert.ToInt64(countCmd.ExecuteScalar()));
            }

            var u1Logs = db.GetEmissionLogsFromDb(10);
            Assert.Single(u1Logs);
            Assert.Equal(101, u1Logs[0].Id);
            Assert.Equal(10, u1Logs[0].UserId);
            Assert.Equal("user1", u1Logs[0].Username);

            var u2Logs = db.GetEmissionLogsFromDb(20);
            Assert.Single(u2Logs);
            Assert.Equal(102, u2Logs[0].Id);
            Assert.Equal(20, u2Logs[0].UserId);
            Assert.Equal("user2", u2Logs[0].Username);
        }

        [Fact]
        public void AppConfigManager_SavesAndLoadsRoundTrip()
        {
            string cfgPath = Path.Combine(_tempDir, "appsettings.json");
            var config = new AppConfig
            {
                Database = new DatabaseConfig
                {
                    Provider = "PostgreSQL",
                    SqlitePath = "custom.db",
                    PostgreSql = new PostgreSqlConfig
                    {
                        Host = "10.0.0.5",
                        Port = 5433,
                        Database = "ca_prod",
                        Username = "ca_user",
                        Password = "secret"
                    }
                },
                Api = new ApiConfig
                {
                    DefaultCity = "Bandung",
                    AutoRefreshMinutes = 30,
                    AqiAlertThreshold = 120,
                    EnablePollutionAlert = false
                },
                Display = new DisplayConfig { EmissionUnit = "ton" }
            };

            AppConfigManager.Save(config, cfgPath);
            var loaded = AppConfigManager.Load(cfgPath);

            Assert.Equal("PostgreSQL", loaded.Database.Provider);
            Assert.Equal("10.0.0.5", loaded.Database.PostgreSql.Host);
            Assert.Equal(5433, loaded.Database.PostgreSql.Port);
            Assert.Equal("ca_prod", loaded.Database.PostgreSql.Database);
            Assert.Equal("Bandung", loaded.Api.DefaultCity);
            Assert.Equal(30, loaded.Api.AutoRefreshMinutes);
            Assert.Equal(120, loaded.Api.AqiAlertThreshold);
            Assert.False(loaded.Api.EnablePollutionAlert);
            Assert.Equal("ton", loaded.Display.EmissionUnit);
        }
    }
}
