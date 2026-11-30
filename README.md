# CARBONAIR (MVP v1.0)

**CarbonAir** adalah aplikasi desktop berbasis WPF (.NET 10) yang menampilkan data kualitas udara secara *real-time* melalui integrasi **Open-Meteo Web REST API**, menyajikan peta stasiun kualitas udara di 12 kota Indonesia, mencatat konsumsi energi harian (Listrik & BBM) menjadi jejak emisi karbon yang tersimpan di database (**SQLite lokal / PostgreSQL & Supabase**), serta dilengkapi notifikasi peringatan bahaya polusi di desktop.

---

## Pembagian Tugas & Peran Tim (Kelompok AB to Z)

| Nama | NIM | Peran | Tanggung Jawab Utama |
|---|---|---|---|
| **Arnold Gavrael Bonardo Situmorang** | `24/539797/TK/59872` | Ketua Kelompok | Koordinasi proyek, perancangan domain model, integrasi Open-Meteo REST API (`AirQualityApiService`), fitur Peta AQI 12 kota Indonesia, serta finalisasi dan pengemasan rilis MVP (`.exe` & `setup.bat`). |
| **Zakhrova Salsabila** | `24/534625/TK/59268` | Anggota 1 | Perancangan skema basis data (`schema_postgresql.sql` & `schema_sqlite.sql`), implementasi layer akses data & konfigurasi (`DatabaseHelper`, `AppConfig`), pengujian Black Box Testing (`BLACK_BOX_TESTING_MODUL10.md`), serta penyusunan panduan penggunaan (`PANDUAN_PENGGUNAAN.md`). |
| **Johannes De Deo Dimas Aryobimo** | `24/540351/TK/59948` | Anggota 2 | Implementasi antarmuka WPF XAML (`MainWindow`, `DashboardWindow`, `DbConfigWindow`, `PollutionAlertWindow`), penerapan pilar OOP (`Account`, `EmissionCalculator`, `EmissionRecord`), integrasi koneksi PostgreSQL/Supabase, serta pengujian otomatis (`CarbonAir.Tests`). |

---

## Tech Stack & Arsitektur

### Tech Stack
| Komponen | Teknologi / Library | Keterangan |
|---|---|---|
| **Bahasa & Platform** | C# / .NET 10 (`net10.0-windows`) | Aplikasi desktop native Windows |
| **UI Framework** | WPF (Windows Presentation Foundation) | XAML multi-halaman (Login, Dashboard, Peta AQI, Log Energi, Pengaturan, Konfigurasi DB, Alert Toast) |
| **Web REST API** | Open-Meteo API (`HttpClient` + `System.Text.Json`) | Air Quality API, Weather Forecast API, dan Geocoding API |
| **Database Lokal** | SQLite (`Microsoft.Data.Sqlite` v10.0.0) | Mode default *zero-configuration* dalam 1 file `carbonair.db` |
| **Database Server / Cloud** | PostgreSQL / Supabase (`Npgsql` v9.0.2) | Mode server/cloud via `appsettings.json` atau UI `Konfigurasi DB` |
| **Testing** | xUnit (`CarbonAir.Tests`) & Black Box Testing | Unit test, integration test, dan uji fungsional Lab 10.2 |
| **Packaging** | `dotnet publish` (`win-x64` self-contained) & `setup.bat` | Paket rilis mandiri `CarbonAir.exe` siap pakai |

### Arsitektur Aplikasi
Aplikasi menerapkan pemisahan tanggung jawab (*separation of concerns*) menjadi layer **UI (WPF)**, **Services**, **Models (OOP)**, dan **Data**:

```mermaid
flowchart LR
    UI["WPF UI Layer<br/>MainWindow, DashboardWindow,<br/>DbConfigWindow, PollutionAlertWindow"]
    SVC["Services Layer<br/>AuthService, EmissionService,<br/>AirQualityApiService"]
    MDL["Models Layer (OOP)<br/>Account, EmissionCalculator,<br/>EmissionRecord, AirQualityData, CityLocation"]
    DATA["Data Access Layer<br/>DatabaseHelper, AppConfigManager<br/>(appsettings.json)"]
    API[("Open-Meteo REST API<br/>Air Quality, Weather, Geocoding")]
    DB[("Dual-Mode Database<br/>SQLite / PostgreSQL (Supabase)")]

    UI --> SVC
    SVC --> MDL
    SVC --> DATA
    SVC --> API
    DATA --> DB
```

---

## ERD (Entity Relationship Diagram)

Basis data CarbonAir terdiri atas dua tabel utama (`users` dan `emission_logs`) dengan relasi *one-to-many* menggunakan foreign key `user_id` yang merujuk ke `users.id`:

```mermaid
erDiagram
    users ||--o{ emission_logs : "mencatat"
    users {
        serial id PK
        varchar username UK
        varchar password
        varchar role
        varchar email
        varchar city
    }
    emission_logs {
        serial id PK
        integer user_id FK
        varchar energy_type
        varchar log_date
        numeric amount
        numeric co2_emission
    }
```

- **`users`:** Menyimpan kredensial login, peran (`Pengguna Utama` / `Pengguna Biasa`), email, dan kota bawaan pengguna.
- **`emission_logs`:** Menyimpan catatan pemakaian energi (`Listrik` atau `BBM`), tanggal (`YYYY-MM-DD`), jumlah input (`kWh` / `L`), serta hasil kalkulasi emisi (`co2_emission` dalam `kg CO₂`).

---

## Use Case

Aplikasi melayani dua aktor utama, yaitu **Pengguna Biasa (`RegularAccount`)** dan **Administrator / Pengguna Utama (`AdminAccount`)**:

| Kode | Use Case | Aktor | Deskripsi Alur |
|---|---|---|---|
| **UC-01** | Konfigurasi Basis Data | Semua Pengguna | Memilih provider **SQLite** (lokal) atau **PostgreSQL/Supabase** lewat `DbConfigWindow`, menguji koneksi (*Tes Koneksi*), dan menyimpan ke `appsettings.json`. |
| **UC-02** | Login & Registrasi Akun | Semua Pengguna | Memvalidasi username/password terhadap tabel `users` (demo bawaan: `user1`/`user1` dan `user2`/`user2`) atau mendaftarkan akun baru dengan peran `Pengguna Biasa`. |
| **UC-03** | Pantau Kualitas Udara & Cuaca | Semua Pengguna | Memuat skor US AQI, kadar 5 polutan (`PM2.5`, `PM10`, `CO`, `NO₂`, `O₃`), suhu, angin, kelembapan, dan grafik tren 24 jam dari Open-Meteo API untuk kota pilihan atau pencarian kota kustom (*Geocoding*), lengkap dengan fallback *Offline Mode*. |
| **UC-04** | Pantau Peta AQI 12 Kota | Semua Pengguna | Menampilkan status kualitas udara serentak (*batch*) untuk 12 kota Indonesia berkode warna standar US EPA beserta rincian stasiun dan tombol *Pantau di Dashboard*. |
| **UC-05** | Kelola Log Energi & Ekspor CSV | Pengguna Biasa & Admin | Menambah catatan Listrik (`0.85 kg CO₂/kWh`) atau BBM (`2.30 kg CO₂/L`), mengedit, menghapus, menyaring (`Semua`/`Listrik`/`BBM`), dan mengekspor ke `.csv`. Khusus `AdminAccount` dapat memilih dan mengelola data seluruh pengguna. |
| **UC-06** | Pengaturan & Notifikasi Desktop | Semua Pengguna | Mengubah email, kota default, password, satuan emisi (`kg`/`ton CO₂`), interval *auto-refresh*, tes latensi API, dan mengaktifkan *toast alert* (`PollutionAlertWindow`) ketika AQI mencapai ambang batas. |

---

## Konsep OOP yang Diterapkan

Seluruh logika domain di dalam `CarbonAirWpf/Models/` dan `CarbonAirWpf/Services/` menerapkan empat pilar OOP:

1. **Abstraction:**
   - `abstract class Account` (`Models/Account.cs`) dan `abstract class EmissionCalculator` (`Models/EmissionCalculator.cs`) mendefinisikan kontrak properti dan method abstrak (`GetWelcomeMessage()`, `CanManageAllUsers`, `CalculateCo2(double amount)`) yang wajib diimplementasikan oleh kelas turunannya.
2. **Encapsulation:**
   - `Account` membungkus field `private` (`_username`, `_role`, `_email`, `_city`) melalui `public` getter/setter dengan normalisasi string dan nilai bawaan otomatis.
   - `EmissionRecord` (`Models/EmissionRecord.cs`) membungkus `_energyType`, `_amount`, dan `_co2` dengan validasi agar nilai negatif otomatis dinolkan (`value < 0 ? 0 : value`), serta menyediakan formatter satuan `kg`/`ton CO₂`.
3. **Inheritance:**
   - `AdminAccount` (`Models/AdminAccount.cs`) dan `RegularAccount` (`Models/RegularAccount.cs`) mewarisi `Account`.
   - `ElectricityEmissionCalculator` (`Models/ElectricityEmissionCalculator.cs`) dan `FuelEmissionCalculator` (`Models/FuelEmissionCalculator.cs`) mewarisi `EmissionCalculator`.
4. **Polymorphism:**
   - `GetWelcomeMessage()` dan `CanManageAllUsers` di-*override* berbeda antara `AdminAccount` (`CanManageAllUsers = true`) dan `RegularAccount` (`CanManageAllUsers = false`), lalu dipanggil seragam oleh `AuthService`.
   - `CalculateCo2(double amount)` di-*override* oleh `ElectricityEmissionCalculator` (`amount * 0.85`) dan `FuelEmissionCalculator` (`amount * 2.30`), lalu dieksekusi secara polimorfis melalui `EmissionService`.

---

## Testing

Pengujian aplikasi dilakukan melalui dua pendekatan yang saling melengkapi:

### 1. Automated Testing (`CarbonAir.Tests` — xUnit)
Dijalankan melalui perintah `dotnet test CarbonAir.sln -c Release`, terdiri atas **16 metode test (`[Fact]` / `[Theory]`) yang mencakup 21 skenario eksekusi** pada 3 berkas pengujian:
- **`ModelsAndCalculatorTests.cs`:** Menguji kalkulator emisi polimorfis Listrik & BBM, hierarki `AdminAccount`/`RegularAccount`, enkapsulasi `EmissionRecord`, klasifikasi 6 tingkat US EPA pada `AirQualityData`, serta validasi 12 koordinat kota preset `CityLocation`.
- **`DatabaseAndServicesTests.cs`:** Menguji inisialisasi skema SQLite terisolasi, *seeding* idempoten, login, registrasi, ubah profil/password, CRUD log emisi berbasis `user_id`, penegakan *foreign key* & `ON DELETE CASCADE`, migrasi otomatis tabel lama, ekspor `.csv`, rekomendasi cerdas, serta persistensi `appsettings.json`.
- **`AirQualityApiServiceTests.cs`:** Menguji pengambilan data *real-time* Open-Meteo Yogyakarta, batch 12 kota Indonesia, pencarian kota `Bandung` via Geocoding API, uji latensi koneksi, serta simulasi *fallback offline*.

### 2. Functional Testing (Black Box Testing — Lab 10.2)
Pengujian antarmuka dan alur pengguna mencakup **17 skenario uji fungsional** (Autentikasi & Konfigurasi DB, Dashboard & REST API, Peta AQI 12 kota, CRUD Log Energi & Kontrol Peran, serta Pengaturan, Notifikasi Desktop, dan Logout) dengan hasil **17 / 17 Sesuai** yang terdokumentasi lengkap pada [docs/BLACK_BOX_TESTING_MODUL10.md](docs/BLACK_BOX_TESTING_MODUL10.md).

---

## Cara Menjalankan & Build dari Source

### Opsi 1: Langsung Pakai Paket Rilis (`.exe`)
Buka folder `Release/CarbonAir-v1.0-win-x64/` (atau ekstrak `Release/CarbonAir-v1.0-win-x64-Supabase.zip` / `Release/CarbonAir-v1.0-win-x64.zip`) lalu klik dua kali **`CarbonAir.exe`** atau jalankan **`setup.bat`**.

### Opsi 2: Build, Test, dan Publish dari Source (.NET 10 SDK)
```powershell
dotnet build CarbonAir.sln -c Release
dotnet test CarbonAir.sln -c Release
dotnet publish CarbonAirWpf/CarbonAirWpf.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o Release/CarbonAir-v1.0-win-x64
```

---

## Dokumentasi & Referensi
- [Panduan Penggunaan & Konfigurasi Database](docs/PANDUAN_PENGGUNAAN.md)
- [Black Box Testing (Format Lab 10.2)](docs/BLACK_BOX_TESTING_MODUL10.md)
- [Worksheet Printable (Siap Cetak PDF)](docs/WORKSHEET_MODUL10_PRINTABLE.html)
- [Skema SQL PostgreSQL](database/schema_postgresql.sql) | [Skema SQL SQLite](database/schema_sqlite.sql)
