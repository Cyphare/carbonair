-- CarbonAir MVP v1.0 - Skema Database PostgreSQL
-- Jalankan di database target (default: carbonair_db) apabila ingin setup manual.
-- Catatan: Aplikasi CarbonAir juga dapat membuat database dan tabel secara otomatis.

CREATE TABLE IF NOT EXISTS users (
    id SERIAL PRIMARY KEY,
    username VARCHAR(50) UNIQUE NOT NULL,
    password VARCHAR(100) NOT NULL,
    role VARCHAR(50) NOT NULL,
    email VARCHAR(120) NOT NULL DEFAULT '',
    city VARCHAR(100) NOT NULL DEFAULT 'Yogyakarta'
);

CREATE TABLE IF NOT EXISTS emission_logs (
    id SERIAL PRIMARY KEY,
    user_id INTEGER NOT NULL REFERENCES users(id) ON DELETE CASCADE,
    energy_type VARCHAR(20) NOT NULL,
    log_date VARCHAR(30) NOT NULL,
    amount NUMERIC(10,2) NOT NULL,
    co2_emission NUMERIC(10,2) NOT NULL
);

CREATE INDEX IF NOT EXISTS idx_emission_logs_user_date
    ON emission_logs (user_id, log_date DESC, id DESC);

INSERT INTO users (username, password, role, email, city) VALUES
    ('user1', 'user1', 'Pengguna Utama', 'user1@carbonair.local', 'Yogyakarta'),
    ('user2', 'user2', 'Pengguna Biasa', 'user2@carbonair.local', 'Jakarta')
ON CONFLICT (username) DO NOTHING;

INSERT INTO emission_logs (user_id, energy_type, log_date, amount, co2_emission)
SELECT u.id, 'Listrik', TO_CHAR(CURRENT_DATE - INTERVAL '2 days', 'YYYY-MM-DD'), 24.00, 20.40
FROM users u
WHERE u.username = 'user1'
  AND NOT EXISTS (SELECT 1 FROM emission_logs e WHERE e.user_id = u.id);

INSERT INTO emission_logs (user_id, energy_type, log_date, amount, co2_emission)
SELECT u.id, 'BBM', TO_CHAR(CURRENT_DATE - INTERVAL '1 day', 'YYYY-MM-DD'), 9.00, 20.70
FROM users u
WHERE u.username = 'user1'
  AND (SELECT COUNT(*) FROM emission_logs e WHERE e.user_id = u.id) < 2;

INSERT INTO emission_logs (user_id, energy_type, log_date, amount, co2_emission)
SELECT u.id, 'Listrik', TO_CHAR(CURRENT_DATE, 'YYYY-MM-DD'), 15.00, 12.75
FROM users u
WHERE u.username = 'user2'
  AND NOT EXISTS (SELECT 1 FROM emission_logs e WHERE e.user_id = u.id);
