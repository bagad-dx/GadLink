# GadLink

![GadLink logo](design/logo-preview.png)

**Satu mouse & keyboard untuk dua PC Windows.** Geser kursor ke tepi layar,
dan mouse + keyboard menyeberang mengendalikan PC sebelahnya — seperti
monitor kedua, padahal komputernya beda. Clipboard teks, gambar, dan
file/folder ikut menyeberang: Ctrl+C di satu PC, Ctrl+V di PC lainnya,
termasuk file berukuran GB.

GadLink dibangun dari nol (clean-room) dengan C# .NET 8 + WinForms, tanpa
cloud, tanpa server, tanpa akun. Kedua PC cukup berada di jaringan yang
sama (WiFi/LAN) atau terhubung lewat Tailscale.

## Fitur

- **Mouse & keyboard menyeberang tepi layar** (kiri/kanan/atas/bawah),
  dengan dwell 150 ms dan deadzone sudut anti salah menyeberang.
  Gerakan memakai Raw Input: kursor hanya ada di satu layar pada satu
  waktu, persis seperti memakai dua monitor.
- **Klik, tombol samping X1/X2, dan wheel** vertikal/horizontal ikut
  menyeberang. Kembali lewat tepi sebaliknya, **Ctrl+Alt+Esc**, atau
  **Scroll Lock**.
- **Saling mengendalikan dua arah**: dari PC bisa menyeberang ke laptop,
  dari laptop juga bisa menyeberang balik mengendalikan PC.
- **HP ikut terhubung dua arah**: PC mengendalikan HP lewat mirror
  (scrcpy/adb, USB atau wireless debugging, tanpa aplikasi pendamping),
  HP mengendalikan PC lewat touchpad + keyboard web lokal ber-token.
- **Menu Panduan di dalam aplikasi**: tutorial menghubungkan perangkat,
  cara tahu IP, pairing HP, dan troubleshooting, lengkap dengan IP
  perangkat ini yang terdeteksi otomatis.
- **Auto-connect**: perangkat yang sudah dipairing tersambung ulang
  sendiri saat aplikasi dibuka — tanpa klik manual, tanpa kode lagi.
- **Pairing kode 6 digit** untuk sambungan pertama. Kode tidak dikirim
  polos (dibuktikan lewat HMAC), rahasia bersama dikirim terenkripsi
  AES-GCM dan disimpan terproteksi DPAPI per-user Windows.
- **Clipboard menyeberang dua arah**: teks, gambar, dan file/folder
  (Ctrl+C → Ctrl+V di Explorer). File ditransfer streaming terenkripsi
  sampai **64 GB**, dengan progres dan cek ruang bebas tujuan.
- **Discovery perangkat di LAN** (broadcast UDP) atau isi IP manual
  (misalnya IP Tailscale).
- UI Bahasa Indonesia, minimize ke system tray, opsi jalan otomatis
  saat Windows menyala, daftar perangkat terpercaya.

## Keamanan

- Semua paket sesi terenkripsi **AES-GCM** dan terotentikasi
  **HMAC-SHA256**; paket yang gagal verifikasi dibuang.
- Transport input lewat UDP 47821, transfer file lewat TCP 47822,
  keduanya terenkripsi dengan kunci sesi hasil pairing.
- Tanpa cloud/server/akun: data hanya mengalir langsung antar kedua PC.
- Jangan buka pairing di jaringan publik; matikan izin kendali kalau
  sedang tidak dipakai.

## Syarat

- Windows 10/11 x64 di kedua mesin.
- [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/en-us/download/dotnet/8.0)
  (pilih ".NET Desktop Runtime 8.x" untuk Windows x64).
- Kedua mesin satu jaringan WiFi/LAN, atau terhubung Tailscale.

## Cara pakai

1. Jalankan `GadLink.exe` di kedua PC. SmartScreen mungkin memperingatkan
   karena aplikasi belum ditandatangani: **More info → Run anyway**.
   Windows Firewall: **Allow access**.
2. Di PC yang mau **dikendalikan**: nyalakan izin kendali, catat
   **kode pairing 6 digit** yang tampil.
3. Di PC **pengendali**: isi IP PC tujuan + kode pairing, pilih posisi
   PC tujuan (kiri/kanan/atas/bawah), klik **Sambungkan**.
4. Geser kursor ke tepi layar ke arah PC tujuan dan tahan sebentar:
   kursor menyeberang. Kembali lewat tepi sebaliknya atau Ctrl+Alt+Esc.
5. Copy teks/gambar/file di satu PC, paste di PC lainnya.

Tombol X hanya menyembunyikan GadLink ke system tray; keluar penuh lewat
klik kanan ikon tray → **Keluar**.

## Batasan saat ini

- Satu pasangan PC; multi-monitor diperlakukan sebagai satu bidang
  layar virtual (layout 2D presisi belum ada).
- Aplikasi administrator dan layar UAC tidak bisa dikendalikan aplikasi
  biasa (batasan Windows) — jalankan GadLink sebagai administrator bila
  perlu.
- Belum ada drag-and-drop file dan audio bridge (rencana berikutnya).
- Mirror HP butuh scrcpy terpasang di PC (`winget install Genymobile.scrcpy`).
- Belum ditandatangani (unsigned).

## Build dari source

Butuh .NET 8 SDK:

```powershell
dotnet publish src/GadLink.App -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o dist/win-x64
dotnet run --project tests/GadLink.Tests
```

Versi self-contained (tanpa perlu runtime, ukuran ±155 MB): tambah
`--self-contained true -p:IncludeNativeLibrariesForSelfExtract=true`.

## Lisensi

[MIT](LICENSE)
