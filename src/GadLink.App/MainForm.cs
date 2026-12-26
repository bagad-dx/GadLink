using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using GadLink.Core;
using Microsoft.Win32;

namespace GadLink.App;

public sealed class MainForm : Form
{
    private const int WmClipboardUpdate = 0x031D;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool AddClipboardFormatListener(IntPtr hwnd);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RemoveClipboardFormatListener(IntPtr hwnd);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        RawMouseInput.Register(Handle);
        try
        {
            var dark = 1;
            // DWMWA_USE_IMMERSIVE_DARK_MODE
            DwmSetWindowAttribute(Handle, 20, ref dark, sizeof(int));
        }
        catch
        {
            // Older Windows: title bar stays light, app still works.
        }
    }

    private readonly SettingsStore _store = new();
    private readonly PeerLink _link;
    private readonly FileTransfer _files;
    private readonly PhoneLink _phone = new();
    private readonly InputHooks _hooks = new();
    private EdgeSwitch? _edge;

    // UI
    private readonly TextBox _deviceName = new();
    private readonly ToggleSwitch _allowControl = new();
    private readonly Label _pairingCode = new();
    private readonly TextBox _peerIp = new();
    private readonly TextBox _peerCode = new();
    private readonly Button _connectButton = new();
    private readonly Button _disconnectButton = new();
    private readonly ListBox _discovered = new();
    private readonly ListBox _trusted = new();
    private readonly ToggleSwitch _autoConnect = new();
    private readonly ToggleSwitch _startWithWindows = new();
    private readonly Label _status = new();
    private readonly Label _sidebarStatus = new();
    private readonly Label _thisDeviceName = new();
    private readonly Label _thisDeviceRole = new();
    private readonly Label _peerDeviceName = new();
    private readonly Label _peerDeviceInfo = new();
    private readonly Label _arrowLabel = new();
    private readonly Dictionary<EdgePosition, Button> _positionButtons = new();
    private readonly TextBox _log = new();
    private readonly TextBox _phonePairAddress = new();
    private readonly TextBox _phonePairCode = new();
    private readonly Label _touchpadUrl = new();
    private readonly ToggleSwitch _mutualControl = new();
    private readonly Label _mutualStatus = new();
    private readonly Button _takeoverButton = new();
    private readonly Button _releaseButton = new();
    private readonly Button _touchButton = new();
    private readonly NotifyIcon _tray = new();
    private readonly System.Windows.Forms.Timer _autoConnectTimer = new() { Interval = 5000 };
    private readonly System.Windows.Forms.Timer _edgeTimer = new() { Interval = 50 };
    private LinkRole _lastRole = LinkRole.None;
    private bool _connecting;
    private bool _balloonShown;

    // Remote-mode state (Main side)
    private bool _cursorHidden;
    private Point _recenterTarget;
    private Point _lastLocalPos;
    private bool _ctrlDown;
    private bool _altDown;
    private bool _peerControllingMe;
    private bool _pendingTakeover;
    private bool _exiting;

    // Clipboard loop suppression
    private string _lastClipboardHash = "";
    private string _lastFileClipboardHash = "";
    private string _lastImageClipboardHash = "";
    private bool _applyingRemoteClipboard;

    private AppSettings Settings => _store.Settings;

    public MainForm()
    {
        _link = new PeerLink(_store)
        {
            LocalScreenSize = () =>
            {
                var vs = SystemInformation.VirtualScreen;
                return (vs.Width, vs.Height);
            },
        };

        _files = new FileTransfer(_link);

        BuildUi();
        WireEvents();
        LoadSettingsIntoUi();
        RefreshTrustedList();
        UpdateStatus();

        _link.Start();
        _files.Start();
        _autoConnectTimer.Start();
        _edgeTimer.Start();
        Log("GadLink siap. Di PC yang mau dikendalikan: centang izin kendali, lalu pairing dari PC utama pakai kode 6 digitnya.");
    }

    // ------------------------------------------------------------------- UI

    private void BuildUi()
    {
        Text = "GadLink — satu mouse & keyboard untuk PC dan laptop";
        Size = new Size(1040, 700);
        MinimumSize = new Size(920, 620);
        StartPosition = FormStartPosition.CenterScreen;
        Font = new Font("Segoe UI", 9.5f);
        BackColor = Theme.Bg;
        ForeColor = Theme.Text;
        try
        {
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        }
        catch
        {
            // Icon is cosmetic; never block startup on it.
        }

        // ---------------- sidebar ----------------
        var sidebar = new Panel { Dock = DockStyle.Left, Width = 222, BackColor = Theme.Sidebar };
        Controls.Add(sidebar);

        var logo = new PictureBox
        {
            Size = new Size(46, 46),
            Location = new Point(20, 20),
            SizeMode = PictureBoxSizeMode.Zoom,
            Image = LoadLogo(),
            BackColor = Theme.Sidebar,
        };
        sidebar.Controls.Add(logo);
        sidebar.Controls.Add(new Label
        {
            Text = "GadLink",
            Font = new Font("Segoe UI", 17f, FontStyle.Bold),
            ForeColor = Theme.Text,
            Location = new Point(74, 22),
            AutoSize = true,
            BackColor = Theme.Sidebar,
        });
        sidebar.Controls.Add(new Label
        {
            Text = "Satu meja, semua layar",
            Font = new Font("Segoe UI", 8.5f),
            ForeColor = Theme.Muted,
            Location = new Point(76, 50),
            AutoSize = true,
            BackColor = Theme.Sidebar,
        });

        var content = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Bg, Padding = new Padding(26, 22, 26, 22) };
        Controls.Add(content);
        content.BringToFront();

        var pages = new Dictionary<string, Panel>();
        Panel MakePage(string key)
        {
            var page = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Bg, Visible = false };
            content.Controls.Add(page);
            pages[key] = page;
            return page;
        }

        var computersPage = MakePage("komputer");
        var mutualPage = MakePage("saling");
        var phonePage = MakePage("hp");
        var devicesPage = MakePage("perangkat");
        var settingsPage = MakePage("pengaturan");
        var guidePage = MakePage("panduan");

        var navButtons = new Dictionary<string, NavButton>();
        void AddNav(string key, string text, int y)
        {
            var button = new NavButton(text)
            {
                Location = new Point(14, y),
                Width = 194,
            };
            button.Click += (_, _) =>
            {
                foreach (var (k, page) in pages) page.Visible = k == key;
                foreach (var (k, nav) in navButtons) nav.Selected = k == key;
            };
            navButtons[key] = button;
            sidebar.Controls.Add(button);
        }

        AddNav("komputer", "Komputer", 104);
        AddNav("saling", "Saling Kendali", 154);
        AddNav("hp", "HP", 204);
        AddNav("perangkat", "Perangkat", 254);
        AddNav("pengaturan", "Pengaturan", 304);
        AddNav("panduan", "Panduan", 354);
        computersPage.Visible = true;
        navButtons["komputer"].Selected = true;

        _sidebarStatus.Location = new Point(20, 560);
        _sidebarStatus.Size = new Size(186, 44);
        _sidebarStatus.ForeColor = Theme.Muted;
        _sidebarStatus.Font = new Font("Segoe UI", 8.5f);
        _sidebarStatus.BackColor = Theme.Sidebar;
        sidebar.Controls.Add(_sidebarStatus);
        sidebar.Controls.Add(new Label
        {
            Text = "GadLink MVP 1 · lokal & terenkripsi",
            Location = new Point(20, 616),
            Size = new Size(190, 30),
            ForeColor = Theme.Muted,
            Font = new Font("Segoe UI", 8f),
            BackColor = Theme.Sidebar,
        });

        // ---------------- page: Komputer ----------------
        computersPage.Controls.Add(PageTitle("Komputer",
            "Geser kursor ke tepi layar, mouse + keyboard menyeberang ke PC sebelah."));

        var statusCard = Card(0, 78, 720, 64);
        _status.Location = new Point(20, 12);
        _status.Size = new Size(680, 42);
        _status.Font = new Font("Segoe UI", 11.5f, FontStyle.Bold);
        _status.BackColor = Theme.Card;
        statusCard.Controls.Add(_status);
        computersPage.Controls.Add(statusCard);

        // Device visual: this PC <-> peer PC
        var visualCard = Card(0, 158, 720, 168);
        visualCard.Controls.Add(DeviceBox(24, "PC INI", _thisDeviceName, _thisDeviceRole));
        _arrowLabel.Text = "⇄";
        _arrowLabel.Font = new Font("Segoe UI", 30f, FontStyle.Bold);
        _arrowLabel.ForeColor = Theme.Accent;
        _arrowLabel.Location = new Point(330, 42);
        _arrowLabel.Size = new Size(60, 52);
        _arrowLabel.TextAlign = ContentAlignment.MiddleCenter;
        _arrowLabel.BackColor = Theme.Card;
        visualCard.Controls.Add(_arrowLabel);
        visualCard.Controls.Add(DeviceBox(414, "PC PASANGAN", _peerDeviceName, _peerDeviceInfo));

        var positionLabel = SmallLabel("Posisi PC pasangan:", 24, 128);
        visualCard.Controls.Add(positionLabel);
        var positions = new[]
        {
            (EdgePosition.Left, "Kiri"), (EdgePosition.Right, "Kanan"),
            (EdgePosition.Top, "Atas"), (EdgePosition.Bottom, "Bawah"),
        };
        for (var i = 0; i < positions.Length; i++)
        {
            var (position, label) = positions[i];
            var button = SegmentButton(label, 190 + i * 96, 120, 88);
            button.Click += (_, _) => SetPeerPosition(position);
            _positionButtons[position] = button;
            visualCard.Controls.Add(button);
        }
        computersPage.Controls.Add(visualCard);

        // Connect card (left) + allow-control card (right)
        var connectCard = Card(0, 342, 352, 238);
        connectCard.Controls.Add(CardTitle("Sambungkan ke PC lain", 20, 14));
        connectCard.Controls.Add(SmallLabel("IP PC tujuan", 20, 52));
        StyleInput(_peerIp, 20, 74, 312);
        connectCard.Controls.Add(_peerIp);
        connectCard.Controls.Add(SmallLabel("Kode pairing (kosongkan kalau sudah dipercaya)", 20, 112));
        StyleInput(_peerCode, 20, 134, 312);
        connectCard.Controls.Add(_peerCode);
        StylePrimary(_connectButton, "Sambungkan", 20, 180, 150);
        connectCard.Controls.Add(_connectButton);
        StyleGhost(_disconnectButton, "Putus sambungan", 182, 180, 150);
        connectCard.Controls.Add(_disconnectButton);
        computersPage.Controls.Add(connectCard);

        var allowCard = Card(368, 342, 352, 238);
        allowCard.Controls.Add(CardTitle("PC ini dikendalikan", 20, 14));
        _allowControl.Text = "Izinkan PC lain mengendalikan PC ini";
        _allowControl.Location = new Point(20, 54);
        _allowControl.Size = new Size(320, 28);
        _allowControl.BackColor = Theme.Card;
        allowCard.Controls.Add(_allowControl);
        allowCard.Controls.Add(SmallLabel("Kode pairing untuk PC pengendali", 20, 96));
        _pairingCode.Font = new Font("Consolas", 30f, FontStyle.Bold);
        _pairingCode.ForeColor = Theme.Accent;
        _pairingCode.Location = new Point(18, 118);
        _pairingCode.Size = new Size(200, 48);
        _pairingCode.BackColor = Theme.Card;
        allowCard.Controls.Add(_pairingCode);
        var newCode = new Button();
        StyleGhost(newCode, "Kode baru", 226, 128, 106);
        newCode.Click += (_, _) => _link.RegeneratePairingCode();
        allowCard.Controls.Add(newCode);
        allowCard.Controls.Add(Hint(
            "Kode hanya untuk pairing pertama. Sesudah dipercaya, sambungan berikutnya otomatis tanpa kode.",
            20, 178, 312));
        computersPage.Controls.Add(allowCard);


        // ---------------- page: Saling Kendali ----------------
        mutualPage.Controls.Add(PageTitle("Saling Kendali",
            "Fitur khusus kendali dua arah: PC dan laptop bisa bergantian mengendalikan."));
        var mutualCard = Card(0, 78, 720, 300);
        mutualCard.Controls.Add(CardTitle("Saling mengendalikan dua arah", 20, 14));
        _mutualControl.Text = "Aktifkan saling kendali";
        _mutualControl.Location = new Point(20, 52);
        _mutualControl.Size = new Size(420, 28);
        _mutualControl.BackColor = Theme.Card;
        mutualCard.Controls.Add(_mutualControl);
        mutualCard.Controls.Add(Hint(
            "Syaratnya toggle ini harus NYALA DI KEDUA DEVICE. Nyala di dua-duanya: kursor boleh menyeberang dua arah lewat tepi layar. " +
            "Mati: tidak ada yang menyeberang, kendali yang sedang jalan dilepaskan.",
            20, 86, 680));
        _mutualStatus.Font = new Font("Segoe UI", 13f, FontStyle.Bold);
        _mutualStatus.ForeColor = Theme.Accent;
        _mutualStatus.Location = new Point(20, 138);
        _mutualStatus.Size = new Size(680, 34);
        _mutualStatus.BackColor = Theme.Card;
        mutualCard.Controls.Add(_mutualStatus);
        StylePrimary(_takeoverButton, "Ambil alih PC sebelah", 20, 192, 220);
        _takeoverButton.Click += (_, _) => TakeOver();
        mutualCard.Controls.Add(_takeoverButton);
        StyleGhost(_releaseButton, "Lepaskan kendali", 256, 192, 200);
        _releaseButton.Click += (_, _) => ReleaseControl();
        mutualCard.Controls.Add(_releaseButton);
        mutualCard.Controls.Add(Hint(
            "Ambil alih: kursor langsung pindah mengendalikan PC sebelah tanpa geser ke tepi. " +
            "Kalau PC sebelah sedang mengendalikan PC ini, dia diminta lepaskan dulu, lalu giliranmu. " +
            "Lepaskan: kursor pulang, atau minta PC sebelah berhenti mengendalikan PC ini.",
            20, 240, 680));
        mutualPage.Controls.Add(mutualCard);

        // ---------------- page: HP ----------------
        phonePage.Controls.Add(PageTitle("HP",
            "PC mengendalikan HP lewat mirror, HP mengendalikan PC lewat touchpad. Tanpa aplikasi pendamping."));
        var mirrorCard = Card(0, 78, 720, 250);
        mirrorCard.Controls.Add(CardTitle("PC mengendalikan HP (mirror)", 20, 14));
        mirrorCard.Controls.Add(Hint(
            "Sambungkan HP lewat USB, atau nyalakan Wireless debugging di HP " +
            "(Pengaturan > Opsi pengembang), lalu pairing pakai IP:port + kode 6 digit dari HP.",
            20, 44, 680));
        var mirrorButton = new Button();
        StylePrimary(mirrorButton, "Mulai mirror HP", 20, 92, 180);
        mirrorButton.Click += async (_, _) => await _phone.StartMirrorAsync();
        mirrorCard.Controls.Add(mirrorButton);
        var stopMirrorButton = new Button();
        StyleGhost(stopMirrorButton, "Berhenti", 212, 92, 120);
        stopMirrorButton.Click += (_, _) => _phone.StopMirror();
        mirrorCard.Controls.Add(stopMirrorButton);
        mirrorCard.Controls.Add(SmallLabel("IP:port pairing dari HP", 20, 148));
        StyleInput(_phonePairAddress, 20, 172, 200);
        _phonePairAddress.PlaceholderText = "192.168.1.5:37123";
        mirrorCard.Controls.Add(_phonePairAddress);
        mirrorCard.Controls.Add(SmallLabel("Kode pairing", 236, 148));
        StyleInput(_phonePairCode, 236, 172, 120);
        _phonePairCode.PlaceholderText = "123456";
        mirrorCard.Controls.Add(_phonePairCode);
        var pairButton = new Button();
        StylePrimary(pairButton, "Pairing HP", 372, 172, 140);
        pairButton.Click += async (_, _) =>
        {
            var result = await _phone.PairPhoneAsync(
                _phonePairAddress.Text.Trim(), _phonePairCode.Text.Trim());
            Log("Pairing HP: " + result);
        };
        mirrorCard.Controls.Add(pairButton);
        phonePage.Controls.Add(mirrorCard);

        var touchCard = Card(0, 344, 720, 264);
        touchCard.Controls.Add(CardTitle("HP mengendalikan PC (touchpad)", 20, 14));
        touchCard.Controls.Add(Hint(
            "Nyalakan, lalu buka alamatnya di browser HP (WiFi yang sama). " +
            "Geser jari untuk gerakkan kursor, ketuk untuk klik, ketik untuk mengetik di PC.",
            20, 44, 680));
        StylePrimary(_touchButton, "Nyalakan touchpad", 20, 92, 200);
        _touchButton.Click += (_, _) =>
        {
            if (_phone.TouchpadRunning)
            {
                _phone.StopTouchpad();
                _touchButton.Text = "Nyalakan touchpad";
                _touchpadUrl.Text = "";
            }
            else
            {
                _phone.StartTouchpad();
                _touchButton.Text = "Matikan touchpad";
                _touchpadUrl.Text = _phone.TouchpadUrl();
            }
        };
        touchCard.Controls.Add(_touchButton);
        _touchpadUrl.Font = new Font("Consolas", 12f, FontStyle.Bold);
        _touchpadUrl.ForeColor = Theme.Accent;
        _touchpadUrl.Location = new Point(20, 148);
        _touchpadUrl.Size = new Size(680, 28);
        _touchpadUrl.BackColor = Theme.Card;
        touchCard.Controls.Add(_touchpadUrl);
        var shareFileButton = new Button();
        StylePrimary(shareFileButton, "Pilih file untuk dikirim ke HP", 20, 186, 280);
        var sharedFileLabel = new Label
        {
            Text = "Belum ada file dipilih. Di APK HP tekan Unduh file dari PC.",
            Location = new Point(316, 196),
            Size = new Size(420, 28),
            ForeColor = Theme.Muted,
            BackColor = Theme.Card,
        };
        shareFileButton.Click += (_, _) =>
        {
            using var dialog = new OpenFileDialog { Title = "Pilih file untuk HP" };
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            _phone.SharedFilePath = dialog.FileName;
            sharedFileLabel.Text = "Siap diunduh HP: " + Path.GetFileName(dialog.FileName);
            Log("File siap dikirim ke HP: " + Path.GetFileName(dialog.FileName));
        };
        touchCard.Controls.Add(shareFileButton);
        touchCard.Controls.Add(sharedFileLabel);
        phonePage.Controls.Add(touchCard);

        // ---------------- page: Perangkat ----------------
        devicesPage.Controls.Add(PageTitle("Perangkat",
            "Cari GadLink di jaringan lokal, dan kelola perangkat yang sudah dipercaya."));
        var discoverCard = Card(0, 78, 720, 220);
        discoverCard.Controls.Add(CardTitle("Ditemukan di jaringan", 20, 14));
        StyleList(_discovered, 20, 52, 500, 110);
        discoverCard.Controls.Add(_discovered);
        var discoverButton = new Button();
        StylePrimary(discoverButton, "Cari di jaringan", 536, 52, 164);
        discoverButton.Click += (_, _) =>
        {
            _discovered.Items.Clear();
            _link.SendDiscover();
            Log("Mencari GadLink di jaringan lokal… (lewat Tailscale, isi IP manual di halaman Komputer)");
        };
        discoverCard.Controls.Add(discoverButton);
        discoverCard.Controls.Add(Hint(
            "Klik dua kali hasil pencarian untuk mengisi IP di halaman Komputer. " +
            "Pencarian hanya menjangkau LAN yang sama; Tailscale pakai IP manual.",
            20, 172, 680));
        devicesPage.Controls.Add(discoverCard);
        _discovered.DoubleClick += (_, _) =>
        {
            if (_discovered.SelectedItem is string item)
                _peerIp.Text = item.Split('—').Last().Trim();
        };

        var trustedCard = Card(0, 314, 720, 220);
        trustedCard.Controls.Add(CardTitle("Perangkat terpercaya", 20, 14));
        StyleList(_trusted, 20, 52, 500, 110);
        trustedCard.Controls.Add(_trusted);
        var removeTrusted = new Button();
        StyleGhost(removeTrusted, "Hapus kepercayaan", 536, 52, 164);
        removeTrusted.Click += (_, _) => RemoveSelectedTrusted();
        trustedCard.Controls.Add(removeTrusted);
        trustedCard.Controls.Add(Hint(
            "Perangkat terpercaya tersambung ulang otomatis tanpa kode. " +
            "Menghapus kepercayaan berarti pairing ulang pakai kode 6 digit.",
            20, 172, 680));
        devicesPage.Controls.Add(trustedCard);

        // ---------------- page: Pengaturan ----------------
        settingsPage.Controls.Add(PageTitle("Pengaturan",
            "Nama perangkat, sambungan otomatis, dan catatan aktivitas."));
        var settingsCard = Card(0, 78, 720, 190);
        settingsCard.Controls.Add(SmallLabel("Nama perangkat ini", 20, 16));
        StyleInput(_deviceName, 20, 38, 340);
        settingsCard.Controls.Add(_deviceName);
        _autoConnect.Text = "Sambung otomatis ke perangkat terpercaya";
        _autoConnect.Location = new Point(20, 92);
        _autoConnect.Size = new Size(420, 28);
        _autoConnect.BackColor = Theme.Card;
        settingsCard.Controls.Add(_autoConnect);
        _startWithWindows.Text = "Jalankan GadLink saat Windows menyala";
        _startWithWindows.Location = new Point(20, 130);
        _startWithWindows.Size = new Size(420, 28);
        _startWithWindows.BackColor = Theme.Card;
        settingsCard.Controls.Add(_startWithWindows);
        settingsCard.Controls.Add(Hint(
            "Hotkey kursor kembali: Ctrl+Alt+Esc atau Scroll Lock. " +
            "Tombol X menyembunyikan GadLink ke system tray; keluar lewat klik kanan ikon tray.",
            400, 92, 300));
        settingsPage.Controls.Add(settingsCard);

        var logCard = Card(0, 284, 720, 296);
        logCard.Controls.Add(CardTitle("Catatan aktivitas", 20, 14));
        _log.Multiline = true;
        _log.ReadOnly = true;
        _log.ScrollBars = ScrollBars.Vertical;
        _log.Location = new Point(20, 52);
        _log.Size = new Size(680, 224);
        _log.Font = new Font("Consolas", 8.5f);
        _log.BackColor = Theme.InputBg;
        _log.ForeColor = Theme.Muted;
        _log.BorderStyle = BorderStyle.FixedSingle;
        logCard.Controls.Add(_log);
        settingsPage.Controls.Add(logCard);


        // ---------------- page: Panduan ----------------
        guidePage.Controls.Add(PageTitle("Panduan",
            "Cara menghubungkan PC, laptop, dan HP. Baca dari atas, ikuti urutannya."));
        var guideCard = Card(0, 78, 720, 502);
        var guideText = new TextBox
        {
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Vertical,
            Location = new Point(20, 16),
            Size = new Size(680, 470),
            Font = new Font("Segoe UI", 10f),
            BackColor = Theme.InputBg,
            ForeColor = Theme.Text,
            BorderStyle = BorderStyle.FixedSingle,
            Text = GuideText(),
        };
        guideCard.Controls.Add(guideText);
        guidePage.Controls.Add(guideCard);

        // ---------------- tray ----------------
        try
        {
            _tray.Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath)
                         ?? SystemIcons.Application;
        }
        catch
        {
            _tray.Icon = SystemIcons.Application;
        }
        _tray.Text = "GadLink";
        _tray.Visible = true;
        var trayMenu = new ContextMenuStrip();
        trayMenu.Items.Add("Buka GadLink", null, (_, _) => ShowFromTray());
        trayMenu.Items.Add("Keluar", null, (_, _) => ExitApp());
        _tray.ContextMenuStrip = trayMenu;
        _tray.DoubleClick += (_, _) => ShowFromTray();
    }

    private static Image? LoadLogo()
    {
        try
        {
            var assembly = typeof(MainForm).Assembly;
            var name = assembly.GetManifestResourceNames()
                .FirstOrDefault(n => n.EndsWith("gadlink-logo.png", StringComparison.OrdinalIgnoreCase));
            if (name is null) return null;
            using var stream = assembly.GetManifestResourceStream(name);
            return stream is null ? null : Image.FromStream(stream);
        }
        catch
        {
            return null;
        }
    }

    private Panel PageTitle(string title, string subtitle)
    {
        var panel = new Panel { Location = new Point(0, 0), Size = new Size(720, 66), BackColor = Theme.Bg };
        panel.Controls.Add(new Label
        {
            Text = title,
            Font = new Font("Segoe UI", 23f, FontStyle.Bold),
            ForeColor = Theme.Text,
            Location = new Point(0, 0),
            AutoSize = true,
            BackColor = Theme.Bg,
        });
        panel.Controls.Add(new Label
        {
            Text = subtitle,
            Font = new Font("Segoe UI", 9.5f),
            ForeColor = Theme.Muted,
            Location = new Point(2, 40),
            Size = new Size(716, 24),
            BackColor = Theme.Bg,
        });
        return panel;
    }

    private static RoundedPanel Card(int x, int y, int width, int height) => new()
    {
        Location = new Point(x, y),
        Size = new Size(width, height),
    };

    private static Label CardTitle(string text, int x, int y) => new()
    {
        Text = text,
        Font = new Font("Segoe UI", 12f, FontStyle.Bold),
        ForeColor = Theme.Text,
        Location = new Point(x, y),
        AutoSize = true,
        BackColor = Theme.Card,
    };

    private static Label SmallLabel(string text, int x, int y) => new()
    {
        Text = text,
        Font = new Font("Segoe UI", 9f),
        ForeColor = Theme.Muted,
        Location = new Point(x, y),
        AutoSize = true,
        BackColor = Theme.Card,
    };

    private static Label Hint(string text, int x, int y, int width) => new()
    {
        Text = text,
        Font = new Font("Segoe UI", 8.5f),
        ForeColor = Theme.Muted,
        Location = new Point(x, y),
        Size = new Size(width, 52),
        BackColor = Theme.Card,
    };

    private Panel DeviceBox(int x, string caption, Label nameLabel, Label infoLabel)
    {
        var box = new RoundedPanel
        {
            Location = new Point(x, 18),
            Size = new Size(282, 94),
            FillColor = Theme.InputBg,
            BorderColor = Theme.CardBorder,
            Radius = 12,
        };
        box.Controls.Add(new Label
        {
            Text = "▣",
            Font = new Font("Segoe UI", 34f),
            ForeColor = Theme.Accent,
            Location = new Point(16, 18),
            Size = new Size(56, 56),
            TextAlign = ContentAlignment.MiddleCenter,
            BackColor = Theme.InputBg,
        });
        box.Controls.Add(new Label
        {
            Text = caption,
            Font = new Font("Segoe UI", 8f, FontStyle.Bold),
            ForeColor = Theme.Muted,
            Location = new Point(80, 16),
            AutoSize = true,
            BackColor = Theme.InputBg,
        });
        nameLabel.Font = new Font("Segoe UI", 13f, FontStyle.Bold);
        nameLabel.ForeColor = Theme.Text;
        nameLabel.Location = new Point(80, 36);
        nameLabel.Size = new Size(192, 26);
        nameLabel.BackColor = Theme.InputBg;
        box.Controls.Add(nameLabel);
        infoLabel.Font = new Font("Segoe UI", 9f);
        infoLabel.ForeColor = Theme.Muted;
        infoLabel.Location = new Point(80, 64);
        infoLabel.Size = new Size(192, 22);
        infoLabel.BackColor = Theme.InputBg;
        box.Controls.Add(infoLabel);
        return box;
    }

    private static void StyleInput(TextBox input, int x, int y, int width)
    {
        input.Location = new Point(x, y);
        input.Size = new Size(width, 30);
        input.Font = new Font("Segoe UI", 10.5f);
        input.BackColor = Theme.InputBg;
        input.ForeColor = Theme.Text;
        input.BorderStyle = BorderStyle.FixedSingle;
    }

    private static void StyleList(ListBox list, int x, int y, int width, int height)
    {
        list.Location = new Point(x, y);
        list.Size = new Size(width, height);
        list.Font = new Font("Segoe UI", 10f);
        list.BackColor = Theme.InputBg;
        list.ForeColor = Theme.Text;
        list.BorderStyle = BorderStyle.FixedSingle;
    }

    private static void StylePrimary(Button button, string text, int x, int y, int width)
    {
        button.Text = text;
        button.Location = new Point(x, y);
        button.Size = new Size(width, 38);
        button.Font = new Font("Segoe UI", 10f, FontStyle.Bold);
        button.BackColor = Theme.AccentDark;
        button.ForeColor = Color.White;
        button.FlatStyle = FlatStyle.Flat;
        button.FlatAppearance.BorderSize = 0;
        button.FlatAppearance.MouseOverBackColor = Theme.Accent;
        button.Cursor = Cursors.Hand;
    }

    private static void StyleGhost(Button button, string text, int x, int y, int width)
    {
        button.Text = text;
        button.Location = new Point(x, y);
        button.Size = new Size(width, 38);
        button.Font = new Font("Segoe UI", 10f);
        button.BackColor = Theme.InputBg;
        button.ForeColor = Theme.Text;
        button.FlatStyle = FlatStyle.Flat;
        button.FlatAppearance.BorderColor = Theme.CardBorder;
        button.FlatAppearance.MouseOverBackColor = Color.FromArgb(23, 42, 66);
        button.Cursor = Cursors.Hand;
    }

    private Button SegmentButton(string text, int x, int y, int width)
    {
        var button = new Button();
        StyleGhost(button, text, x, y, width);
        button.Height = 34;
        return button;
    }

    private void SetPeerPosition(EdgePosition position)
    {
        Settings.PeerPosition = position;
        _store.Save();
        if (_edge is not null) _edge.Position = position;
        RefreshPositionButtons();
        UpdateStatus();
    }

    private void RefreshPositionButtons()
    {
        foreach (var (position, button) in _positionButtons)
        {
            var selected = Settings.PeerPosition == position;
            button.BackColor = selected ? Theme.AccentDark : Theme.InputBg;
            button.ForeColor = selected ? Color.White : Theme.Text;
            button.Font = new Font("Segoe UI", 10f, selected ? FontStyle.Bold : FontStyle.Regular);
        }
    }


    // --------------------------------------------------------------- wiring

    private void WireEvents()
    {
        _link.Log += message => Ui(() => Log(message));
        _link.StateChanged += () => Ui(OnLinkStateChanged);
        _link.RemoteInput += packet => ApplyRemoteInput(packet);
        _link.ClipboardReceived += text => Ui(() => ApplyRemoteClipboard(text));
        _link.PeerRemoteChanged += entered => Ui(() =>
        {
            _peerControllingMe = entered;
            if (!entered && _pendingTakeover)
            {
                _pendingTakeover = false;
                TakeOver();
            }
            Log(entered
                ? $"Kursor {_link.PeerName} menyeberang ke PC ini."
                : $"Kursor {_link.PeerName} kembali ke PC-nya.");
            UpdateStatus();
        });
        _link.PeerMutualChanged += on => Ui(() =>
        {
            Log(on
                ? $"Saling kendali di {_link.PeerName} dinyalakan."
                : $"Saling kendali di {_link.PeerName} dimatikan.");
            if (!on && _edge?.IsRemote == true) ExitRemoteMode(restoreCursor: true);
            UpdateStatus();
        });
        _link.TakeoverRequested += () => Ui(() =>
        {
            if (_edge?.IsRemote == true)
            {
                ExitRemoteMode(restoreCursor: true);
                Log($"{_link.PeerName} mengambil alih, kendali dilepaskan.");
            }
        });
        _files.Log += message => Ui(() => Log(message));
        _phone.Log += message => Ui(() => Log(message));
        _phone.OnTouchMove = TouchMove;
        _phone.OnTouchClick = TouchClick;
        _phone.OnTouchScroll = TouchScroll;
        _phone.OnTouchType = TouchType;
        _phone.OnTouchKey = TouchKey;
        _files.FilesReceived += paths => Ui(() => ApplyRemoteFiles(paths));
        _files.ImageReceived += png => Ui(() => ApplyRemoteImage(png));
        _link.Discovered += (name, ip) => Ui(() =>
        {
            var item = $"{name} — {ip}";
            if (!_discovered.Items.Contains(item)) _discovered.Items.Add(item);
        });
        _link.PairingCodeConsumed += () => Ui(() => _link.RegeneratePairingCode());

        _hooks.OnMouse = OnLocalMouse;
        _hooks.OnKeyboard = OnLocalKeyboard;

        _connectButton.Click += async (_, _) => await ConnectFromUiAsync();
        _disconnectButton.Click += (_, _) => _link.Disconnect();

        _deviceName.TextChanged += (_, _) =>
        {
            Settings.DeviceName = _deviceName.Text.Trim();
            _store.Save();
        };
        _allowControl.CheckedChanged += (_, _) =>
        {
            Settings.AllowControl = _allowControl.Checked;
            _store.Save();
            if (!_allowControl.Checked && _link.IsConnected)
                _link.Disconnect("izin kendali dimatikan");
            Log(_allowControl.Checked
                ? "PC ini siap dikendalikan. Berikan kode pairing ke PC pengendali."
                : "Izin kendali dimatikan.");
        };
        _autoConnect.CheckedChanged += (_, _) =>
        {
            Settings.AutoConnect = _autoConnect.Checked;
            _store.Save();
        };
        _mutualControl.CheckedChanged += (_, _) =>
        {
            Settings.MutualControl = _mutualControl.Checked;
            _store.Save();
            if (!Settings.MutualControl)
            {
                _pendingTakeover = false;
                if (_edge?.IsRemote == true) ExitRemoteMode(restoreCursor: true);
                if (_peerControllingMe)
                    _link.SendSession(PacketType.TakeoverRequest, Array.Empty<byte>());
            }
            Log(Settings.MutualControl
                ? "Saling kendali diaktifkan."
                : "Saling kendali dimatikan.");
            UpdateStatus();
        };
        _startWithWindows.CheckedChanged += (_, _) => SetStartWithWindows(_startWithWindows.Checked);

        _autoConnectTimer.Tick += async (_, _) =>
        {
            if (!Settings.AutoConnect || _link.IsConnected || _connecting) return;
            var peer = Settings.TrustedPeers.FirstOrDefault();
            if (peer is null || string.IsNullOrWhiteSpace(peer.LastIp)) return;
            _connecting = true;
            try { await _link.ConnectTrustedAsync(peer.LastIp, quiet: true); }
            finally { _connecting = false; }
        };

        // Dwell must complete even when the cursor is held still against the edge,
        // where no mouse-move hook events arrive.
        _edgeTimer.Tick += (_, _) =>
        {
            if (_edge is null || _edge.IsRemote || !_link.IsConnected
                || _peerControllingMe || !Settings.MutualControl || !_link.PeerMutualControl)
                return;
            if (!Native.GetCursorPos(out var pos)) return;
            var vs = SystemInformation.VirtualScreen;
            var action = _edge.OnLocalMove(pos.X - vs.Left, pos.Y - vs.Top,
                Environment.TickCount64);
            if (action == SwitchAction.EnterRemote) EnterRemoteMode(vs);
        };

        Load += (_, _) => AddClipboardFormatListener(Handle);
        FormClosing += (_, e) =>
        {
            if (_exiting) return;
            e.Cancel = true;
            Hide();
            if (!_balloonShown)
            {
                _balloonShown = true;
                _tray.ShowBalloonTip(2500, "GadLink",
                    "GadLink tetap jalan di system tray. Klik kanan ikonnya untuk keluar.",
                    ToolTipIcon.Info);
            }
        };
    }

    private void LoadSettingsIntoUi()
    {
        _deviceName.Text = Settings.DeviceName;
        _allowControl.Checked = Settings.AllowControl;
        _peerIp.Text = Settings.LastPeerIp;
        RefreshPositionButtons();
        _autoConnect.Checked = Settings.AutoConnect;
        _mutualControl.Checked = Settings.MutualControl;
        if (string.IsNullOrWhiteSpace(Settings.TouchpadToken))
        {
            Settings.TouchpadToken = _phone.TouchpadToken;
            _store.Save();
        }
        else
        {
            _phone.TouchpadToken = Settings.TouchpadToken;
        }
        // Touchpad HP selalu nyala sejak GadLink dibuka, biar APK HP
        // langsung bisa dipakai tanpa klik apa-apa di PC.
        try
        {
            _phone.StartTouchpad();
            _touchButton.Text = "Matikan touchpad";
            _touchpadUrl.Text = _phone.TouchpadUrl();
        }
        catch (Exception ex)
        {
            Log("Touchpad HP gagal nyala: " + ex.Message);
        }
        _startWithWindows.Checked = IsStartWithWindows();
        _pairingCode.Text = _link.CurrentPairingCode;
    }

    private async Task ConnectFromUiAsync()
    {
        var ip = _peerIp.Text.Trim();
        var code = _peerCode.Text.Trim();
        if (string.IsNullOrWhiteSpace(ip))
        {
            Log("Isi IP PC tujuan dulu, atau pakai tombol 'Cari di jaringan'.");
            return;
        }
        _connectButton.Enabled = false;
        _connecting = true;
        try
        {
            var ok = code.Length > 0
                ? await _link.PairAsync(ip, code)
                : await _link.ConnectTrustedAsync(ip);
            if (ok) _peerCode.Text = "";
        }
        finally
        {
            _connecting = false;
            _connectButton.Enabled = true;
        }
    }

    private void OnLinkStateChanged()
    {
        _pairingCode.Text = _link.CurrentPairingCode;
        RefreshTrustedList();
        UpdateStatus();

        // StateChanged also fires for screen-info updates mid-session; only act
        // on actual role transitions so a live remote session is never reset.
        var role = _link.IsConnected ? _link.Role : LinkRole.None;
        if (role == LinkRole.None) _peerControllingMe = false;
        if (role == _lastRole)
        {
            if (_edge is not null)
            {
                _edge.RemoteWidth = _link.RemoteScreenWidth;
                _edge.RemoteHeight = _link.RemoteScreenHeight;
            }
            return;
        }
        _lastRole = role;

        if (role != LinkRole.None)
        {
            // Symmetric session: whichever side initiated, both can cross
            // to the other and both apply incoming input.
            var vs = SystemInformation.VirtualScreen;
            _edge = new EdgeSwitch(vs.Width, vs.Height, _link.RemoteScreenWidth, _link.RemoteScreenHeight)
            {
                Position = Settings.PeerPosition,
            };
            try
            {
                _hooks.Install();
            }
            catch (Exception ex)
            {
                Log(ex.Message);
            }
        }
        else
        {
            ExitRemoteMode(restoreCursor: true);
            _hooks.Uninstall();
            _edge = null;
            if (role == LinkRole.None) InputSender.ReleaseAll();
        }
        UpdateStatus();
    }

    private void UpdateStatus()
    {
        if (_edge is not null)
        {
            _edge.RemoteWidth = _link.RemoteScreenWidth;
            _edge.RemoteHeight = _link.RemoteScreenHeight;
        }
        _thisDeviceName.Text = string.IsNullOrWhiteSpace(Settings.DeviceName)
            ? Environment.MachineName
            : Settings.DeviceName;
        if (_link.IsConnected)
        {
            _status.Text = _edge?.IsRemote == true
                ? $"● Mengendalikan {_link.PeerName} — Ctrl+Alt+Esc untuk kembali"
                : _peerControllingMe
                    ? $"● {_link.PeerName} sedang mengendalikan PC ini"
                    : $"● Terhubung ke {_link.PeerName} — saling mengendalikan, geser kursor ke tepi {PositionText()} untuk menyeberang";
            _status.ForeColor = Theme.Accent;
            _thisDeviceRole.Text = "Saling mengendalikan";
            _peerDeviceName.Text = _link.PeerName;
            _peerDeviceInfo.Text = $"Di {PositionText()} PC ini";
            _arrowLabel.ForeColor = Theme.Accent;
            _sidebarStatus.Text = $"● Terhubung ke\n{_link.PeerName}";
        }
        else
        {
            _status.Text = "○ Belum terhubung";
            _status.ForeColor = Theme.Muted;
            _thisDeviceRole.Text = Settings.AllowControl ? "Siap dikendalikan" : "Pengendali";
            var trusted = Settings.TrustedPeers.FirstOrDefault();
            _peerDeviceName.Text = trusted?.Name ?? "Belum ada pasangan";
            _peerDeviceInfo.Text = trusted is null
                ? "Pairing dulu pakai kode 6 digit"
                : $"{trusted.LastIp} · menunggu sambungan";
            _arrowLabel.ForeColor = Theme.Muted;
            _sidebarStatus.Text = "○ Belum terhubung";
        }
        _mutualStatus.Text = !_link.IsConnected
            ? "Belum terhubung ke PC sebelah"
            : !Settings.MutualControl
                ? "Saling kendali: MATI di PC ini"
                : !_link.PeerMutualControl
                    ? $"Saling kendali: MATI di {_link.PeerName} (harus nyala di dua device)"
                : _edge?.IsRemote == true
                    ? $"Kamu sedang mengendalikan {_link.PeerName}"
                    : _peerControllingMe
                        ? $"{_link.PeerName} sedang mengendalikan PC ini"
                        : $"Terhubung ke {_link.PeerName} — tidak ada yang mengendalikan";
        _takeoverButton.Enabled = _link.IsConnected && Settings.MutualControl && _link.PeerMutualControl
            && _edge?.IsRemote != true;
        _releaseButton.Enabled = _link.IsConnected
            && (_edge?.IsRemote == true || _peerControllingMe);
        _disconnectButton.Enabled = _link.IsConnected;
        _tray.Text = _link.IsConnected ? $"GadLink — terhubung ke {_link.PeerName}" : "GadLink";
    }

    private string PositionText() => Settings.PeerPosition switch
    {
        EdgePosition.Left => "kiri",
        EdgePosition.Top => "atas",
        EdgePosition.Bottom => "bawah",
        _ => "kanan",
    };

    private void RefreshTrustedList()
    {
        _trusted.Items.Clear();
        foreach (var peer in Settings.TrustedPeers)
            _trusted.Items.Add($"{peer.Name} — {peer.LastIp}");
    }

    private void RemoveSelectedTrusted()
    {
        var index = _trusted.SelectedIndex;
        if (index < 0 || index >= Settings.TrustedPeers.Count) return;
        var peer = Settings.TrustedPeers[index];
        Settings.TrustedPeers.RemoveAt(index);
        _store.Save();
        RefreshTrustedList();
        Log($"Kepercayaan ke {peer.Name} dihapus. Pairing ulang pakai kode untuk menyambung lagi.");
    }

    // ------------------------------------------------------- local capture

    private bool OnLocalMouse(MouseHookEvent evt)
    {
        // Injected input is the peer controlling this PC (or our own pin);
        // never forward it back, that would loop between the two machines.
        if (evt.Injected) return false;
        if (_edge is null || !_link.IsConnected) return false;
        // While the peer controls this PC, local physical mouse is
        // swallowed: one cursor only, no mirroring fight between the
        // peer's cursor and the local touchpad/mouse (user bug report
        // 2026-12-27). Take back with Ctrl+Alt+Esc or Ambil Alih.
        if (_peerControllingMe && !_edge.IsRemote) return true;
        if ((!Settings.MutualControl || !_link.PeerMutualControl) && !_edge.IsRemote) return false;
        var vs = SystemInformation.VirtualScreen;
        var relX = evt.X - vs.Left;
        var relY = evt.Y - vs.Top;

        if (!_edge.IsRemote)
        {
            if (evt.Message != Native.WmMouseMove) return false;
            var action = _edge.OnLocalMove(relX, relY, Environment.TickCount64);
            if (action != SwitchAction.EnterRemote) return false;
            EnterRemoteMode(vs);
            return true; // swallow the crossing move
        }

        // Remote mode: everything is forwarded and swallowed, exactly like
        // AnyLeap — the cursor exists on ONE screen at a time. Movement
        // deltas come from Raw Input (OnRawMouseDelta), not from the local
        // cursor position: position-derived deltas either collapse to zero
        // (moves swallowed) or mirror the cursor on both screens (moves not
        // swallowed). Both failure modes were proven on the user's PC.
        switch (evt.Message)
        {
            case Native.WmMouseMove:
                // Pin the hidden local cursor to the center.
                if (Math.Abs(evt.X - _recenterTarget.X) > 2
                    || Math.Abs(evt.Y - _recenterTarget.Y) > 2)
                    Native.SetCursorPos(_recenterTarget.X, _recenterTarget.Y);
                return true;

            case Native.WmLButtonDown: SendButton(0, true); return true;
            case Native.WmLButtonUp: SendButton(0, false); return true;
            case Native.WmRButtonDown: SendButton(1, true); return true;
            case Native.WmRButtonUp: SendButton(1, false); return true;
            case Native.WmMButtonDown: SendButton(2, true); return true;
            case Native.WmMButtonUp: SendButton(2, false); return true;
            case Native.WmXButtonDown: SendButton(evt.XButton == 2 ? 4 : 3, true); return true;
            case Native.WmXButtonUp: SendButton(evt.XButton == 2 ? 4 : 3, false); return true;
            case Native.WmMouseWheel:
                _link.SendSession(PacketType.MouseWheel, Payloads.MouseWheel(evt.WheelDelta, false));
                return true;
            case Native.WmMouseHWheel:
                _link.SendSession(PacketType.MouseWheel, Payloads.MouseWheel(evt.WheelDelta, true));
                return true;
            default:
                return true;
        }
    }

    private void SendButton(int button, bool down) =>
        _link.SendSession(PacketType.MouseButton, Payloads.MouseButton(button, down));

    private bool OnLocalKeyboard(KeyboardHookEvent evt)
    {
        if (evt.Injected) return false;
        if (evt.VirtualKey is 0x11 or 0xA2 or 0xA3) _ctrlDown = evt.Down;
        if (evt.VirtualKey is 0x12 or 0xA4 or 0xA5) _altDown = evt.Down;

        if (_edge is null) return false;
        if (!_edge.IsRemote)
        {
            // Peer is controlling this PC: swallow local typing too,
            // except Ctrl+Alt+Esc which takes control back.
            if (!_peerControllingMe) return false;
            if (evt.Down && evt.VirtualKey == 0x1B && _ctrlDown && _altDown)
            {
                Ui(TakeOver);
                return true;
            }
            return true;
        }

        var escapeCombo = evt.Down && evt.VirtualKey == 0x1B && _ctrlDown && _altDown;
        var scrollLock = evt.Down && evt.VirtualKey == 0x91;
        if (escapeCombo || scrollLock)
        {
            var vs = SystemInformation.VirtualScreen;
            var (exitX, exitY) = _edge.ForceExit();
            ExitRemoteMode(restoreCursor: false);
            Native.SetCursorPos(vs.Left + exitX, vs.Top + exitY);
            Ui(UpdateStatus);
            return true;
        }

        _link.SendSession(PacketType.Key,
            Payloads.Key(evt.VirtualKey, evt.ScanCode, evt.Down, evt.Extended));
        return true;
    }

    private void RecenterCursor(Rectangle virtualScreen)
    {
        _recenterTarget = new Point(
            virtualScreen.Left + virtualScreen.Width / 2,
            virtualScreen.Top + virtualScreen.Height / 2);
        _lastLocalPos = _recenterTarget;
        Native.SetCursorPos(_recenterTarget.X, _recenterTarget.Y);
    }

    /// <summary>Raw relative movement while the cursor lives on the remote PC.</summary>
    private void OnRawMouseDelta(int dx, int dy, Rectangle virtualScreen)
    {
        if (_edge is null || !_edge.IsRemote || !_link.IsConnected)
            return;
        var action = _edge.OnRemoteDelta(dx, dy, out var exitX, out var exitY);
        if (action == SwitchAction.ExitRemote)
        {
            ExitRemoteMode(restoreCursor: false);
            Native.SetCursorPos(virtualScreen.Left + exitX, virtualScreen.Top + exitY);
            Ui(UpdateStatus);
            return;
        }
        _link.SendSession(PacketType.MouseMoveAbs,
            Payloads.MouseMoveAbs(_edge.VirtualX, _edge.VirtualY,
                _link.RemoteScreenWidth, _link.RemoteScreenHeight));
    }

    private void TakeOver()
    {
        if (!_link.IsConnected || _edge is null || _edge.IsRemote) return;
        if (!Settings.MutualControl || !_link.PeerMutualControl)
        {
            Log(!Settings.MutualControl
                ? "Saling kendali mati di PC ini. Nyalakan dulu toggle-nya."
                : $"Saling kendali mati di {_link.PeerName}. Nyalakan toggle-nya di sana dulu.");
            return;
        }
        if (_peerControllingMe)
        {
            _pendingTakeover = true;
            _link.SendSession(PacketType.TakeoverRequest, Array.Empty<byte>());
            Log($"Meminta {_link.PeerName} melepaskan kendali...");
            return;
        }
        _edge.ForceEnterCenter();
        EnterRemoteMode(SystemInformation.VirtualScreen);
        UpdateStatus();
    }

    private void ReleaseControl()
    {
        _pendingTakeover = false;
        if (_edge?.IsRemote == true)
        {
            ExitRemoteMode(restoreCursor: true);
            Log("Kendali dilepaskan, kursor pulang.");
        }
        else if (_peerControllingMe)
        {
            _link.SendSession(PacketType.TakeoverRequest, Array.Empty<byte>());
            Log($"Meminta {_link.PeerName} berhenti mengendalikan PC ini...");
        }
        UpdateStatus();
    }

    // ------------------------------------------------- HP touchpad input
    // HP controls this PC; when the cursor crosses to the peer, HP input
    // is forwarded there instead of injected locally (that was the
    // mirroring + dead click bug, 2026-12-27).

    private bool TouchRemote => _edge?.IsRemote == true && _link.IsConnected;

    private void TouchMove(int dx, int dy)
    {
        if (TouchRemote)
        {
            Ui(() => OnRawMouseDelta(dx, dy, SystemInformation.VirtualScreen));
            return;
        }
        InputSender.MoveRel(dx, dy);
        // Pushed against the peer edge: cross over like a physical mouse.
        if (_edge is null || !_link.IsConnected || _peerControllingMe) return;
        if (!Settings.MutualControl || !_link.PeerMutualControl) return;
        if (!Native.GetCursorPos(out var pos)) return;
        var vs = SystemInformation.VirtualScreen;
        var relX = pos.X - vs.Left;
        var relY = pos.Y - vs.Top;
        var atEdge = Settings.PeerPosition switch
        {
            EdgePosition.Right => relX >= vs.Width - 2 && dx > 0,
            EdgePosition.Left => relX <= 1 && dx < 0,
            EdgePosition.Bottom => relY >= vs.Height - 2 && dy > 0,
            EdgePosition.Top => relY <= 1 && dy < 0,
            _ => false,
        };
        if (!atEdge) return;
        Ui(() =>
        {
            if (_edge is null || _edge.IsRemote) return;
            var action = _edge.OnLocalMove(relX, relY, Environment.TickCount64);
            if (action == SwitchAction.EnterRemote) EnterRemoteMode(vs);
            else
            {
                // Touchpad pushes are discrete; second push after dwell
                // window enters. Force after a short push count via timer
                // is overkill: enter directly when still at edge.
                _edge.ForceEnterCenter();
                EnterRemoteMode(vs);
            }
        });
    }

    private void TouchClick(int button)
    {
        if (TouchRemote)
        {
            _link.SendSession(PacketType.MouseButton, Payloads.MouseButton(button, true));
            _link.SendSession(PacketType.MouseButton, Payloads.MouseButton(button, false));
        }
        else
        {
            InputSender.Button(button, true);
            InputSender.Button(button, false);
        }
    }

    private void TouchScroll(int delta)
    {
        if (TouchRemote)
            _link.SendSession(PacketType.MouseWheel, Payloads.MouseWheel(delta, false));
        else
            InputSender.Wheel(delta, false);
    }

    private void TouchType(string text)
    {
        Log($"HP mengetik {text.Length} karakter" + (TouchRemote ? $" ke {_link.PeerName}." : "."));

        if (TouchRemote)
            _link.SendSession(PacketType.TypeText, System.Text.Encoding.UTF8.GetBytes(text));
        else
            // SendKeys must run on the UI thread; the touchpad server
            // thread silently drops it.
            Ui(() => InputSender.TypeText(text));
    }

    private void TouchKey(int vk)
    {
        if (TouchRemote)
        {
            _link.SendSession(PacketType.Key, Payloads.Key(vk, 0, true, false));
            _link.SendSession(PacketType.Key, Payloads.Key(vk, 0, false, false));
        }
        else
        {
            InputSender.Key(vk, 0, true, false);
            InputSender.Key(vk, 0, false, false);
        }
    }

    private void EnterRemoteMode(Rectangle virtualScreen)
    {
        RecenterCursor(virtualScreen);
        Log($"Kursor menyeberang ke {_link.PeerName}.");
        if (!_cursorHidden)
        {
            // ShowCursor is a counter; drive it below zero so the cursor is
            // really gone from this screen while it lives on the other one.
            for (var i = 0; i < 10 && Native.ShowCursor(false) >= 0; i++) { }
            _cursorHidden = true;
        }
        _link.LocalRemote = true;
        _link.SendSession(PacketType.RemoteEnter, Array.Empty<byte>());
        _link.SendSession(PacketType.MouseMoveAbs,
            Payloads.MouseMoveAbs(_edge!.VirtualX, _edge.VirtualY,
                _link.RemoteScreenWidth, _link.RemoteScreenHeight));
        Ui(UpdateStatus);
    }

    private void ExitRemoteMode(bool restoreCursor)
    {
        // Never leave modifiers stuck down on the remote PC.
        if (_link.IsConnected && _edge?.IsRemote == true)
        {
            foreach (var vk in new[] { 0x10, 0x11, 0x12, 0x5B, 0x5C })
                _link.SendSession(PacketType.Key, Payloads.Key(vk, 0, false, false));
            _link.LocalRemote = false;
            _link.SendSession(PacketType.RemoteExit, Array.Empty<byte>());
        }
        if (_cursorHidden)
        {
            for (var i = 0; i < 10 && Native.ShowCursor(true) < 0; i++) { }
            _cursorHidden = false;
        }
        if (restoreCursor && _edge?.IsRemote == true)
        {
            var vs = SystemInformation.VirtualScreen;
            var (exitX, exitY) = _edge.ForceExit();
            Native.SetCursorPos(vs.Left + exitX, vs.Top + exitY);
        }
        else
        {
            _edge?.Reset();
        }
    }

    // ------------------------------------------------------- remote replay

    private void ApplyRemoteInput(Packet packet)
    {
        switch (packet.Type)
        {
            case PacketType.MouseMoveAbs:
                if (Payloads.TryParseMouseMoveAbs(packet.Payload, out var xn, out var yn))
                    InputSender.MoveAbs(xn, yn);
                break;
            case PacketType.MouseButton:
                if (Payloads.TryParseMouseButton(packet.Payload, out var button, out var down))
                    InputSender.Button(button, down);
                break;
            case PacketType.MouseWheel:
                if (Payloads.TryParseMouseWheel(packet.Payload, out var delta, out var horizontal))
                    InputSender.Wheel(delta, horizontal);
                break;
            case PacketType.Key:
                if (Payloads.TryParseKey(packet.Payload, out var vk, out var scan, out var keyDown, out var extended))
                    InputSender.Key(vk, scan, keyDown, extended);
                break;
            case PacketType.TypeText:
                Ui(() => InputSender.TypeText(System.Text.Encoding.UTF8.GetString(packet.Payload)));
                break;
        }
    }

    // ------------------------------------------------------------- clipboard

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == RawMouseInput.WmInput)
        {
            var vs = SystemInformation.VirtualScreen;
            if (RawMouseInput.TryGetDelta(m.LParam, vs.Width, vs.Height, out var dx, out var dy))
                OnRawMouseDelta(dx, dy, vs);
        }
        if (m.Msg == WmClipboardUpdate && _link.IsConnected && !_applyingRemoteClipboard)
        {
            try
            {
                if (Clipboard.ContainsFileDropList())
                {
                    var paths = Clipboard.GetFileDropList()
                        .Cast<string>().Where(p => File.Exists(p) || Directory.Exists(p)).ToArray();
                    var hash = Hash(string.Join("|", paths.Select(p =>
                    {
                        if (Directory.Exists(p))
                            return $"{p}:dir:{Directory.GetLastWriteTimeUtc(p).Ticks}";
                        var info = new FileInfo(p);
                        return $"{p}:{info.Length}:{info.LastWriteTimeUtc.Ticks}";
                    })));
                    if (paths.Length > 0 && hash != _lastFileClipboardHash)
                    {
                        _lastFileClipboardHash = hash;
                        _ = _files.SendFilesAsync(paths);
                    }
                }
                else if (Clipboard.ContainsImage())
                {
                    using var image = Clipboard.GetImage();
                    if (image is not null)
                    {
                        using var ms = new MemoryStream();
                        image.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
                        var png = ms.ToArray();
                        var hash = Convert.ToHexString(SHA256.HashData(png));
                        if (hash != _lastImageClipboardHash)
                        {
                            _lastImageClipboardHash = hash;
                            _ = _files.SendImageAsync(png);
                        }
                    }
                }
                else if (Clipboard.ContainsText())
                {
                    var text = Clipboard.GetText();
                    var hash = Hash(text);
                    if (hash != _lastClipboardHash && text.Length > 0)
                    {
                        _lastClipboardHash = hash;
                        _link.SendClipboardText(text);
                    }
                }
            }
            catch
            {
                // Clipboard can be briefly locked by another app; next change retries.
            }
        }
        base.WndProc(ref m);
    }

    private void ApplyRemoteClipboard(string text)
    {
        try
        {
            _applyingRemoteClipboard = true;
            _lastClipboardHash = Hash(text);
            Clipboard.SetText(text);
            Log($"Clipboard teks diterima dari {_link.PeerName} ({text.Length} karakter).");
        }
        catch (Exception ex)
        {
            Log("Gagal menerapkan clipboard: " + ex.Message);
        }
        finally
        {
            // Let the clipboard-update message for our own change pass first.
            var timer = new System.Windows.Forms.Timer { Interval = 300 };
            timer.Tick += (_, _) =>
            {
                _applyingRemoteClipboard = false;
                timer.Stop();
                timer.Dispose();
            };
            timer.Start();
        }
    }

    private void ApplyRemoteFiles(string[] paths)
    {
        try
        {
            _applyingRemoteClipboard = true;
            _lastFileClipboardHash = Hash(string.Join("|", paths.Select(p =>
            {
                if (Directory.Exists(p))
                    return $"{p}:dir:{Directory.GetLastWriteTimeUtc(p).Ticks}";
                var info = new FileInfo(p);
                return $"{p}:{info.Length}:{info.LastWriteTimeUtc.Ticks}";
            })));
            var list = new System.Collections.Specialized.StringCollection();
            list.AddRange(paths);
            Clipboard.SetFileDropList(list);
            Log($"{paths.Length} file dari {_link.PeerName} siap di-paste (Ctrl+V di Explorer).");
        }
        catch (Exception ex)
        {
            Log("Gagal menerapkan clipboard file: " + ex.Message);
        }
        finally
        {
            ReleaseClipboardGuard();
        }
    }

    private void ApplyRemoteImage(byte[] png)
    {
        try
        {
            _applyingRemoteClipboard = true;
            _lastImageClipboardHash = Convert.ToHexString(SHA256.HashData(png));
            using var ms = new MemoryStream(png);
            using var image = Image.FromStream(ms);
            Clipboard.SetImage(new Bitmap(image));
            Log($"Clipboard gambar diterima dari {_link.PeerName} ({png.Length / 1024} KB).");
        }
        catch (Exception ex)
        {
            Log("Gagal menerapkan clipboard gambar: " + ex.Message);
        }
        finally
        {
            ReleaseClipboardGuard();
        }
    }

    private void ReleaseClipboardGuard()
    {
        var timer = new System.Windows.Forms.Timer { Interval = 300 };
        timer.Tick += (_, _) =>
        {
            _applyingRemoteClipboard = false;
            timer.Stop();
            timer.Dispose();
        };
        timer.Start();
    }

    private string GuideText()
    {
        var ips = System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .Where(a => a.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
            .Select(a => a.Address.ToString())
            .Distinct()
            .ToList();
        var ipList = ips.Count > 0 ? string.Join(", ", ips) : "(tidak terdeteksi)";
        return
        "IP PERANGKAT INI: " + ipList + "\r\n" +
        "(IP 192.168.x.x / 10.x.x.x = WiFi/LAN. IP 100.x.x.x = Tailscale.)\r\n\r\n" +

        "1) MENGHUBUNGKAN DUA PC (pertama kali)\r\n" +
        "- Pasang GadLink di kedua PC, buka di keduanya. Kalau SmartScreen muncul: More info > Run anyway. Kalau Firewall bertanya: Allow access.\r\n" +
        "- Kedua PC harus satu WiFi/LAN yang sama, ATAU sama-sama login Tailscale.\r\n" +
        "- Di PC tujuan: buka menu Komputer, nyalakan izin kendali, catat KODE PAIRING 6 digit yang tampil.\r\n" +
        "- Di PC ini: isi IP PC tujuan + kode pairing itu, pilih posisi PC tujuan (kiri/kanan/atas/bawah sesuai letak fisiknya), klik Sambungkan.\r\n" +
        "- Berhasil? Status berubah jadi Terhubung. Berikutnya GadLink menyambung sendiri otomatis, tanpa kode lagi.\r\n\r\n" +

        "2) CARA TAHU IP PC TUJUAN\r\n" +
        "- Paling gampang: buka GadLink di PC tujuan, masuk menu Panduan ini. IP-nya tertulis di baris paling atas.\r\n" +
        "- Cara lain: di PC tujuan tekan Win+R, ketik cmd, Enter, lalu ketik ipconfig. Lihat baris IPv4 Address.\r\n" +
        "- Pakai Tailscale? Buka aplikasi Tailscale, IP-nya yang berawalan 100.\r\n" +
        "- Satu WiFi yang sama juga bisa pakai tombol Cari di jaringan di menu Perangkat, tanpa isi IP manual.\r\n\r\n" +

        "3) SALING MENGENDALIKAN PC <-> LAPTOP\r\n" +
        "- Geser kursor ke tepi layar ke arah PC sebelah, tahan sebentar di tengah tepi (jangan di pojok). Kursor menyeberang, mouse + keyboard sekarang mengendalikan PC sebelah.\r\n" +
        "- Berlaku dua arah: dari PC bisa menyeberang ke laptop, dari laptop juga bisa menyeberang balik mengendalikan PC.\r\n" +
        "- Kembali: geser kursor ke tepi sebaliknya sampai menyeberang balik, atau tekan Ctrl+Alt+Esc / Scroll Lock.\r\n" +
        "- Saat satu PC sedang dikendalikan, PC itu tidak bisa menyeberang balik sampai kursornya pulang.\r\n\r\n" +

        "4) COPY-PASTE TEKS, GAMBAR, FILE\r\n" +
        "- Copy (Ctrl+C) teks/gambar/file/folder di satu PC, menyeberang, lalu Paste (Ctrl+V) di PC sebelah. Berlaku dua arah, file sampai 64 GB.\r\n" +
        "- Transfer file mulai saat Ctrl+C. Tunggu sampai catatan aktivitas bilang siap di-paste, baru Ctrl+V. Jangan tutup GadLink selama transfer besar.\r\n\r\n" +

        "5) PC MENGENDALIKAN HP (mirror)\r\n" +
        "- Cara kabel: sambungkan HP pakai USB, nyalakan USB debugging di HP (Pengaturan > Opsi pengembang). Belum ada Opsi pengembang? Pengaturan > Tentang ponsel > ketuk Nomor bentukan 7 kali.\r\n" +
        "- Cara WiFi: nyalakan Wireless debugging di Opsi pengembang, ketuk Pair device with pairing code. HP menampilkan IP:port + kode 6 digit.\r\n" +
        "- Di GadLink menu HP: isi IP:port + kode dari HP, klik Pairing HP, lalu Mulai mirror HP. Layar HP tampil di PC dan bisa diklik/diketik dari PC.\r\n" +
        "- Butuh scrcpy terpasang di PC: winget install Genymobile.scrcpy\r\n\r\n" +

        "6) HP MENGENDALIKAN PC (touchpad)\r\n" +
        "- Di GadLink menu HP: klik Nyalakan touchpad. Muncul alamat seperti http://192.168.1.5:47823/?t=xxxxxx\r\n" +
        "- Buka alamat itu persis di browser HP (HP dan PC satu WiFi). Geser jari = gerakkan kursor, ketuk = klik kiri, tahan = klik kanan, dua jari = scroll, ada kolom ketik untuk mengetik di PC.\r\n" +
        "- Alamatnya ber-token dan berganti tiap GadLink dibuka ulang, jadi orang lain di WiFi yang sama tidak bisa ikut mengendalikan.\r\n\r\n" +

        "7) KALAU GAGAL\r\n" +
        "- Tidak ada jawaban: cek GadLink jalan di kedua PC, izin kendali nyala, IP benar, satu WiFi / Tailscale sama-sama connected.\r\n" +
        "- Kode salah: kode berganti setelah pairing berhasil dan setelah 5 kali gagal. Lihat kode terbaru di PC tujuan.\r\n" +
        "- Kursor tidak menyeberang: posisi PC tujuan harus benar, kursor menyentuh tepi tengah (bukan pojok), aplikasi sejenis lain (mis. AnyLeap) dimatikan dulu.\r\n" +
        "- HP tidak terdeteksi: cek USB debugging / Wireless debugging nyala, HP dan PC satu WiFi, lalu pairing ulang pakai kode baru dari HP.";
    }

    private static string Hash(string text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    // ---------------------------------------------------------------- misc

    private void SetStartWithWindows(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Run", writable: true);
            if (key is null) return;
            if (enabled) key.SetValue("GadLink", $"\"{Application.ExecutablePath}\"");
            else key.DeleteValue("GadLink", throwOnMissingValue: false);
        }
        catch (Exception ex)
        {
            Log("Gagal mengubah start otomatis: " + ex.Message);
        }
    }

    private static bool IsStartWithWindows()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Run");
            return key?.GetValue("GadLink") is not null;
        }
        catch
        {
            return false;
        }
    }

    private void ShowFromTray()
    {
        Show();
        WindowState = FormWindowState.Normal;
        Activate();
    }

    private void ExitApp()
    {
        _exiting = true;
        _link.Disconnect("aplikasi ditutup");
        ExitRemoteMode(restoreCursor: true);
        _hooks.Dispose();
        _phone.Dispose();
        _files.Dispose();
        _link.Dispose();
        _tray.Visible = false;
        RemoveClipboardFormatListener(Handle);
        Close();
    }

    private void Log(string message)
    {
        var line = $"[{DateTime.Now:HH:mm:ss}] {message}";
        _log.AppendText(line + Environment.NewLine);
        try
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GadLink");
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, "gadlink.log");
            if (File.Exists(path) && new FileInfo(path).Length > 512 * 1024)
                File.Delete(path);
            File.AppendAllText(path,
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}{Environment.NewLine}");
        }
        catch
        {
            // Logging must never break the app.
        }
    }

    private void Ui(Action action)
    {
        if (IsDisposed) return;
        if (InvokeRequired) BeginInvoke(action);
        else action();
    }
}
