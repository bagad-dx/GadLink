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
            var dark = Theme.Dark ? 1 : 0;
            // DWMWA_USE_IMMERSIVE_DARK_MODE follows the chosen theme.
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
    private readonly Button _connectButton = new RoundedButton();
    private readonly Button _disconnectButton = new RoundedButton();
    private readonly ListBox _discovered = new();
    private readonly ListBox _trusted = new();
    private readonly ToggleSwitch _autoConnect = new();
    private readonly ToggleSwitch _startWithWindows = new();
    private readonly Dictionary<string, Button> _themeButtons = new();
    private readonly Label _status = new();
    private readonly Label _statusDot = new();
    private readonly Label _cursorWhere = new();
    private readonly Label _controlStatus = new();
    private readonly Label _positionHint = new();
    private readonly MonitorVisual _monitorVisual = new();
    private readonly Label _sidebarStatus = new();
    private readonly Label _sidebarDot = new();
    private readonly Label _thisDeviceName = new();
    private readonly Label _thisDeviceRole = new();
    private readonly Label _peerDeviceName = new();
    private readonly Label _peerDeviceInfo = new();
    private readonly Dictionary<EdgePosition, Button> _positionButtons = new();
    private readonly TextBox _log = new();
    private readonly TextBox _phonePairAddress = new();
    private readonly TextBox _phonePairCode = new();
    private readonly Label _touchpadUrl = new();
    private readonly Label _touchpadState = new();
    private readonly ToggleSwitch _mutualControl = new();
    private readonly Label _mutualStatus = new();
    private readonly Label _mutualDetail = new();
    private readonly Label _mutualThisState = new();
    private readonly Label _mutualPeerState = new();
    private readonly Button _takeoverButton = new RoundedButton();
    private readonly Button _releaseButton = new RoundedButton();
    private readonly Button _touchButton = new RoundedButton();
    private readonly NotifyIcon _tray = new();
    // Transfer progress banner, visible on every page while files move.
    private readonly RoundedPanel _transferBanner = new();
    private readonly Label _transferTitle = new();
    private readonly Label _transferDetail = new();
    private readonly Panel _transferBar = new();
    private double _transferFraction;
    private bool _transferFailed;
    private readonly System.Windows.Forms.Timer _transferHideTimer =
        new() { Interval = 8000 };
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

        Theme.Dark = ResolveDarkTheme();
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
        Text = "GadLink \u2014 satu mouse & keyboard untuk PC dan laptop";
        Size = new Size(1080, 760);
        MinimumSize = new Size(1040, 640);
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

        // ---------------- sidebar (slim, white) ----------------
        var sidebar = new Panel { Dock = DockStyle.Left, Width = 212, BackColor = Theme.Sidebar };
        // Hairline divider on the sidebar's right edge.
        sidebar.Paint += (_, e) =>
        {
            using var pen = new Pen(Theme.Faint, 1f);
            e.Graphics.DrawLine(pen, sidebar.Width - 1, 0, sidebar.Width - 1, sidebar.Height);
        };
        Controls.Add(sidebar);

        var logo = new PictureBox
        {
            Size = new Size(40, 40),
            Location = new Point(22, 24),
            SizeMode = PictureBoxSizeMode.Zoom,
            Image = LoadLogo(),
            BackColor = Theme.Sidebar,
        };
        sidebar.Controls.Add(logo);
        sidebar.Controls.Add(new Label
        {
            Text = "GadLink",
            Font = new Font("Segoe UI", 16f, FontStyle.Bold),
            ForeColor = Theme.Text,
            Location = new Point(72, 30),
            AutoSize = true,
            BackColor = Theme.Sidebar,
        });

        var content = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Bg, Padding = new Padding(34, 28, 34, 28) };
        Controls.Add(content);
        content.BringToFront();

        var pages = new Dictionary<string, Panel>();
        Panel MakePage(string key)
        {
            var page = new Panel
            {
                Dock = DockStyle.Fill,
                BackColor = Theme.Bg,
                Visible = false,
                AutoScroll = true,
            };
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
        void AddNav(string key, string text, NavIcon icon, int y)
        {
            var button = new NavButton(text, icon)
            {
                Location = new Point(14, y),
                Width = 182,
            };
            button.Click += (_, _) =>
            {
                foreach (var (k, page) in pages) page.Visible = k == key;
                foreach (var (k, nav) in navButtons) nav.Selected = k == key;
            };
            navButtons[key] = button;
            sidebar.Controls.Add(button);
        }

        AddNav("komputer", "Komputer", NavIcon.Computer, 104);
        AddNav("saling", "Saling Kendali", NavIcon.Mutual, 160);
        AddNav("hp", "HP", NavIcon.Phone, 216);
        AddNav("perangkat", "Perangkat", NavIcon.Devices, 272);
        AddNav("pengaturan", "Pengaturan", NavIcon.Settings, 328);
        AddNav("panduan", "Panduan", NavIcon.Guide, 384);
        computersPage.Visible = true;
        navButtons["komputer"].Selected = true;

        // Live connection state pinned to the bottom of the sidebar.
        _sidebarDot.Text = "\u25cf";
        _sidebarDot.Font = new Font("Segoe UI", 9f);
        _sidebarDot.ForeColor = Theme.Muted;
        _sidebarDot.Location = new Point(22, 646);
        _sidebarDot.Size = new Size(18, 24);
        _sidebarDot.AutoSize = false;
        _sidebarDot.Anchor = AnchorStyles.Left | AnchorStyles.Bottom;
        _sidebarDot.BackColor = Theme.Sidebar;
        sidebar.Controls.Add(_sidebarDot);
        _sidebarStatus.Location = new Point(42, 646);
        _sidebarStatus.Size = new Size(162, 46);
        _sidebarStatus.AutoSize = false;
        _sidebarStatus.ForeColor = Theme.Muted;
        _sidebarStatus.Font = new Font("Segoe UI", 9.5f);
        _sidebarStatus.Anchor = AnchorStyles.Left | AnchorStyles.Bottom;
        _sidebarStatus.BackColor = Theme.Sidebar;
        sidebar.Controls.Add(_sidebarStatus);

        // ---------------- transfer progress banner ----------------
        _transferBanner.Location = new Point(34, 596);
        _transferBanner.Size = new Size(800, 112);
        _transferBanner.Anchor = AnchorStyles.Left | AnchorStyles.Right
            | AnchorStyles.Bottom;
        _transferBanner.Radius = 18;
        _transferBanner.FillColor = Theme.Card;
        _transferBanner.BorderColor = Theme.Accent;
        _transferBanner.Visible = false;
        _transferTitle.Location = new Point(24, 14);
        _transferTitle.Size = new Size(752, 30);
        _transferTitle.AutoSize = false;
        _transferTitle.Font = new Font("Segoe UI", 12f, FontStyle.Bold);
        _transferTitle.ForeColor = Theme.Text;
        _transferTitle.BackColor = Theme.Card;
        _transferBanner.Controls.Add(_transferTitle);
        _transferBar.Location = new Point(24, 52);
        _transferBar.Size = new Size(752, 14);
        _transferBar.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        _transferBar.BackColor = Theme.Card;
        _transferBar.Paint += (_, e) =>
        {
            var g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            var track = new Rectangle(0, 0, _transferBar.Width - 1, _transferBar.Height - 1);
            using (var path = RoundedPanel.RoundedPath(track, 7))
            using (var fill = new SolidBrush(Theme.Faint))
                g.FillPath(fill, path);
            var width = (int)(_transferBar.Width
                * Math.Clamp(_transferFraction, 0, 1));
            if (width > 14)
            {
                var bar = new Rectangle(0, 0, width - 1, _transferBar.Height - 1);
                using var path = RoundedPanel.RoundedPath(bar, 7);
                using var fill = new SolidBrush(
                    _transferFailed ? Theme.Danger : Theme.Accent);
                g.FillPath(fill, path);
            }
        };
        _transferBanner.Controls.Add(_transferBar);
        _transferDetail.Location = new Point(24, 74);
        _transferDetail.Size = new Size(752, 28);
        _transferDetail.AutoSize = false;
        _transferDetail.Font = new Font("Segoe UI", 10f);
        _transferDetail.ForeColor = Theme.Muted;
        _transferDetail.BackColor = Theme.Card;
        _transferBanner.Controls.Add(_transferDetail);
        content.Controls.Add(_transferBanner);
        _transferBanner.BringToFront();
        _transferHideTimer.Tick += (_, _) =>
        {
            _transferHideTimer.Stop();
            _transferBanner.Visible = false;
        };

        // ---------------- page: Komputer ----------------
        computersPage.Controls.Add(PageTitle("Komputer",
            "Satu mouse dan keyboard untuk dua device."));

        // Status card: connection line, who-controls-whom line, two monitors.
        var statusCard = Card(0, 86, 720, 360);
        _statusDot.Text = "\u25cf";
        _statusDot.Font = new Font("Segoe UI", 11f);
        _statusDot.ForeColor = Theme.Muted;
        _statusDot.Location = new Point(28, 24);
        _statusDot.Size = new Size(22, 30);
        _statusDot.AutoSize = false;
        _statusDot.BackColor = Theme.Card;
        statusCard.Controls.Add(_statusDot);
        _status.Location = new Point(54, 20);
        _status.Size = new Size(430, 34);
        _status.AutoSize = false;
        _status.Font = new Font("Segoe UI", 13.5f, FontStyle.Bold);
        _status.ForeColor = Theme.Text;
        _status.BackColor = Theme.Card;
        statusCard.Controls.Add(_status);
        _cursorWhere.Location = new Point(492, 26);
        _cursorWhere.Size = new Size(200, 28);
        _cursorWhere.AutoSize = false;
        _cursorWhere.Font = new Font("Segoe UI", 10f);
        _cursorWhere.ForeColor = Theme.Muted;
        _cursorWhere.TextAlign = ContentAlignment.TopRight;
        _cursorWhere.BackColor = Theme.Card;
        statusCard.Controls.Add(_cursorWhere);
        _controlStatus.Location = new Point(54, 56);
        _controlStatus.Size = new Size(638, 28);
        _controlStatus.AutoSize = false;
        _controlStatus.Font = new Font("Segoe UI", 10.5f, FontStyle.Bold);
        _controlStatus.ForeColor = Theme.Muted;
        _controlStatus.BackColor = Theme.Card;
        statusCard.Controls.Add(_controlStatus);

        _monitorVisual.Location = new Point(28, 90);
        _monitorVisual.Size = new Size(664, 162);
        statusCard.Controls.Add(_monitorVisual);

        statusCard.Controls.Add(CenteredLabel("PC ini", 52, 258, 230, 11f, true, Theme.Text));
        _thisDeviceName.Location = new Point(52, 284);
        _thisDeviceName.Size = new Size(230, 26);
        _thisDeviceName.AutoSize = false;
        _thisDeviceName.Font = new Font("Segoe UI", 9.5f);
        _thisDeviceName.ForeColor = Theme.Muted;
        _thisDeviceName.TextAlign = ContentAlignment.TopCenter;
        _thisDeviceName.BackColor = Theme.Card;
        statusCard.Controls.Add(_thisDeviceName);
        _thisDeviceRole.Location = new Point(52, 308);
        _thisDeviceRole.Size = new Size(230, 26);
        _thisDeviceRole.AutoSize = false;
        _thisDeviceRole.Font = new Font("Segoe UI", 9f, FontStyle.Bold);
        _thisDeviceRole.ForeColor = Theme.Accent;
        _thisDeviceRole.TextAlign = ContentAlignment.TopCenter;
        _thisDeviceRole.BackColor = Theme.Card;
        statusCard.Controls.Add(_thisDeviceRole);

        _peerDeviceName.Location = new Point(438, 258);
        _peerDeviceName.Size = new Size(230, 28);
        _peerDeviceName.AutoSize = false;
        _peerDeviceName.Font = new Font("Segoe UI", 11f, FontStyle.Bold);
        _peerDeviceName.ForeColor = Theme.Text;
        _peerDeviceName.TextAlign = ContentAlignment.TopCenter;
        _peerDeviceName.BackColor = Theme.Card;
        statusCard.Controls.Add(_peerDeviceName);
        _peerDeviceInfo.Location = new Point(438, 284);
        _peerDeviceInfo.Size = new Size(230, 46);
        _peerDeviceInfo.AutoSize = false;
        _peerDeviceInfo.Font = new Font("Segoe UI", 9.5f);
        _peerDeviceInfo.ForeColor = Theme.Muted;
        _peerDeviceInfo.TextAlign = ContentAlignment.TopCenter;
        _peerDeviceInfo.BackColor = Theme.Card;
        statusCard.Controls.Add(_peerDeviceInfo);
        computersPage.Controls.Add(statusCard);

        // Peer position card.
        var positionCard = Card(0, 462, 720, 140);
        positionCard.Controls.Add(CardTitle("Posisi pasangan", 28, 20));
        _positionHint.Location = new Point(28, 50);
        _positionHint.Size = new Size(664, 26);
        _positionHint.AutoSize = false;
        _positionHint.Font = new Font("Segoe UI", 9.5f);
        _positionHint.ForeColor = Theme.Muted;
        _positionHint.BackColor = Theme.Card;
        positionCard.Controls.Add(_positionHint);
        var positions = new[]
        {
            (EdgePosition.Left, "Kiri"), (EdgePosition.Right, "Kanan"),
            (EdgePosition.Top, "Atas"), (EdgePosition.Bottom, "Bawah"),
        };
        for (var i = 0; i < positions.Length; i++)
        {
            var (position, label) = positions[i];
            var button = SegmentButton(label, 28 + i * 164, 82, 150);
            button.Click += (_, _) => SetPeerPosition(position);
            _positionButtons[position] = button;
            positionCard.Controls.Add(button);
        }
        computersPage.Controls.Add(positionCard);

        // Connect card (left) + allow-control card (right)
        var connectCard = Card(0, 618, 352, 246);
        connectCard.Controls.Add(CardTitle("Sambungkan ke PC lain", 24, 18));
        connectCard.Controls.Add(SmallLabel("IP PC tujuan", 24, 56));
        StyleInput(_peerIp, 24, 78, 304);
        connectCard.Controls.Add(_peerIp);
        connectCard.Controls.Add(SmallLabel("Kode pairing (kosongkan kalau sudah dipercaya)", 24, 116));
        StyleInput(_peerCode, 24, 138, 304);
        connectCard.Controls.Add(_peerCode);
        StylePrimary(_connectButton, "Sambungkan", 24, 184, 146);
        connectCard.Controls.Add(_connectButton);
        StyleGhost(_disconnectButton, "Putus sambungan", 182, 184, 146);
        connectCard.Controls.Add(_disconnectButton);
        computersPage.Controls.Add(connectCard);

        var allowCard = Card(368, 618, 352, 246);
        allowCard.Controls.Add(CardTitle("PC ini dikendalikan", 24, 18));
        _allowControl.Text = "Izinkan PC lain mengendalikan PC ini";
        _allowControl.Location = new Point(24, 56);
        _allowControl.Size = new Size(312, 30);
        _allowControl.AutoSize = false;
        _allowControl.BackColor = Theme.Card;
        allowCard.Controls.Add(_allowControl);
        allowCard.Controls.Add(SmallLabel("Kode pairing untuk PC pengendali", 24, 98));
        _pairingCode.Font = new Font("Consolas", 30f, FontStyle.Bold);
        _pairingCode.ForeColor = Theme.Accent;
        _pairingCode.Location = new Point(22, 120);
        _pairingCode.Size = new Size(190, 52);
        _pairingCode.AutoSize = false;
        _pairingCode.BackColor = Theme.Card;
        allowCard.Controls.Add(_pairingCode);
        var newCode = new RoundedButton();
        StyleGhost(newCode, "Kode baru", 222, 130, 106);
        newCode.Click += (_, _) => _link.RegeneratePairingCode();
        allowCard.Controls.Add(newCode);
        allowCard.Controls.Add(Hint(
            "Kode hanya untuk pairing pertama. Sesudah dipercaya, sambungan berikutnya otomatis tanpa kode.",
            24, 182, 304));
        computersPage.Controls.Add(allowCard);


        // ---------------- page: Saling Kendali ----------------
        mutualPage.Controls.Add(PageTitle("Saling Kendali",
            "Dua device bisa saling mengendalikan."));

        var mutualToggleCard = Card(0, 86, 720, 198);
        mutualToggleCard.Controls.Add(CardTitle("Aktifkan saling kendali", 28, 24));
        mutualToggleCard.Controls.Add(Hint(
            "Harus menyala di kedua device.", 28, 54, 520));
        _mutualControl.Text = "";
        _mutualControl.Location = new Point(636, 24);
        _mutualControl.Size = new Size(56, 28);
        _mutualControl.BackColor = Theme.Card;
        mutualToggleCard.Controls.Add(_mutualControl);
        _mutualThisState.Location = new Point(28, 90);
        _mutualThisState.Size = new Size(320, 30);
        _mutualThisState.AutoSize = false;
        _mutualThisState.Font = new Font("Segoe UI", 10f);
        _mutualThisState.ForeColor = Theme.Muted;
        _mutualThisState.BackColor = Theme.Card;
        mutualToggleCard.Controls.Add(_mutualThisState);
        _mutualPeerState.Location = new Point(368, 90);
        _mutualPeerState.Size = new Size(324, 30);
        _mutualPeerState.AutoSize = false;
        _mutualPeerState.Font = new Font("Segoe UI", 10f);
        _mutualPeerState.ForeColor = Theme.Muted;
        _mutualPeerState.BackColor = Theme.Card;
        mutualToggleCard.Controls.Add(_mutualPeerState);
        mutualToggleCard.Controls.Add(Hint(
            "Nyala di dua-duanya: kursor boleh menyeberang dua arah lewat tepi layar. " +
            "Mati: tidak ada yang menyeberang, kendali yang sedang jalan dilepaskan.",
            28, 128, 664));
        mutualPage.Controls.Add(mutualToggleCard);

        var mutualCard = Card(0, 300, 720, 312);
        _mutualStatus.Font = new Font("Segoe UI", 17f, FontStyle.Bold);
        _mutualStatus.ForeColor = Theme.Text;
        _mutualStatus.Location = new Point(28, 48);
        _mutualStatus.Size = new Size(664, 44);
        _mutualStatus.AutoSize = false;
        _mutualStatus.TextAlign = ContentAlignment.TopCenter;
        _mutualStatus.BackColor = Theme.Card;
        mutualCard.Controls.Add(_mutualStatus);
        _mutualDetail.Font = new Font("Segoe UI", 10.5f);
        _mutualDetail.ForeColor = Theme.Muted;
        _mutualDetail.Location = new Point(58, 96);
        _mutualDetail.Size = new Size(604, 56);
        _mutualDetail.AutoSize = false;
        _mutualDetail.TextAlign = ContentAlignment.TopCenter;
        _mutualDetail.BackColor = Theme.Card;
        mutualCard.Controls.Add(_mutualDetail);
        StylePrimary(_takeoverButton, "Ambil alih pasangan", 150, 164, 240);
        _takeoverButton.Height = 50;
        _takeoverButton.Click += (_, _) => TakeOver();
        mutualCard.Controls.Add(_takeoverButton);
        StyleGhost(_releaseButton, "Lepaskan kendali", 406, 164, 220);
        _releaseButton.Height = 50;
        _releaseButton.Click += (_, _) => ReleaseControl();
        mutualCard.Controls.Add(_releaseButton);
        mutualCard.Controls.Add(Hint(
            "Ambil alih: kursor langsung pindah mengendalikan pasangan tanpa geser ke tepi. " +
            "Kalau pasangan sedang mengendalikan PC ini, dia diminta lepaskan dulu, lalu giliranmu. " +
            "Lepaskan: kursor pulang, atau minta pasangan berhenti mengendalikan PC ini.",
            58, 232, 604));
        mutualPage.Controls.Add(mutualCard);

        // ---------------- page: HP ----------------
        phonePage.Controls.Add(PageTitle("HP",
            "HP jadi touchpad, PC bisa mengendalikan HP."));

        // HP controls this PC (touchpad) -- first, like the preview.
        var touchCard = Card(0, 86, 720, 262);
        touchCard.Controls.Add(CardTitle("HP mengendalikan PC", 28, 22));
        _touchpadState.Location = new Point(28, 54);
        _touchpadState.Size = new Size(640, 28);
        _touchpadState.AutoSize = false;
        _touchpadState.Font = new Font("Segoe UI", 10f);
        _touchpadState.ForeColor = Theme.Muted;
        _touchpadState.BackColor = Theme.Card;
        touchCard.Controls.Add(_touchpadState);
        touchCard.Controls.Add(Hint(
            "Buka alamat ini di browser HP (WiFi yang sama). Geser jari untuk gerakkan kursor, " +
            "ketuk untuk klik, ketik untuk mengetik di PC.",
            28, 82, 664));
        var monoBox = new RoundedPanel
        {
            Location = new Point(28, 122),
            Size = new Size(440, 52),
            FillColor = Theme.Bg,
            BorderColor = Theme.Faint,
            Radius = 12,
        };
        _touchpadUrl.Font = new Font("Consolas", 11f, FontStyle.Bold);
        _touchpadUrl.ForeColor = Theme.Text;
        _touchpadUrl.Location = new Point(16, 14);
        _touchpadUrl.Size = new Size(412, 28);
        _touchpadUrl.AutoSize = false;
        _touchpadUrl.BackColor = Theme.Bg;
        monoBox.Controls.Add(_touchpadUrl);
        touchCard.Controls.Add(monoBox);
        var shareFileButton = new RoundedButton();
        StylePrimary(shareFileButton, "Pilih file ke HP", 484, 122, 208);
        shareFileButton.Height = 52;
        var sharedFileLabel = new Label
        {
            Text = "Belum ada file dipilih. Di APK HP tekan Unduh file dari PC.",
            Location = new Point(244, 198),
            AutoSize = false,
            Size = new Size(448, 44),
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
        StyleGhost(_touchButton, "Nyalakan touchpad", 28, 192, 200);
        _touchButton.Click += (_, _) =>
        {
            if (_phone.TouchpadRunning) _phone.StopTouchpad();
            else _phone.StartTouchpad();
            RefreshTouchpadUi();
        };
        touchCard.Controls.Add(_touchButton);
        touchCard.Controls.Add(sharedFileLabel);
        phonePage.Controls.Add(touchCard);

        // This PC controls the phone (mirror).
        var mirrorCard = Card(0, 364, 720, 312);
        mirrorCard.Controls.Add(CardTitle("PC mengendalikan HP", 28, 22));
        mirrorCard.Controls.Add(Hint(
            "Mirror layar HP, kendalikan dengan mouse dan keyboard. Sambungkan HP lewat USB, " +
            "atau nyalakan Wireless debugging di HP (Pengaturan > Opsi pengembang), " +
            "lalu pairing pakai IP:port + kode 6 digit dari HP.",
            28, 54, 664));
        var mirrorButton = new RoundedButton();
        StylePrimary(mirrorButton, "Mulai mirror", 28, 116, 200);
        mirrorButton.Height = 50;
        mirrorButton.Click += async (_, _) => await _phone.StartMirrorAsync();
        mirrorCard.Controls.Add(mirrorButton);
        var pairButton = new RoundedButton();
        StyleGhost(pairButton, "Pairing HP", 244, 116, 180);
        pairButton.Height = 50;
        pairButton.Click += async (_, _) =>
        {
            var result = await _phone.PairPhoneAsync(
                _phonePairAddress.Text.Trim(), _phonePairCode.Text.Trim());
            Log("Pairing HP: " + result);
        };
        mirrorCard.Controls.Add(pairButton);
        var stopMirrorButton = new RoundedButton();
        StyleGhost(stopMirrorButton, "Berhenti", 440, 116, 140);
        stopMirrorButton.Height = 50;
        stopMirrorButton.Click += (_, _) => _phone.StopMirror();
        mirrorCard.Controls.Add(stopMirrorButton);
        mirrorCard.Controls.Add(SmallLabel("IP:port pairing dari HP", 28, 190));
        StyleInput(_phonePairAddress, 28, 214, 240);
        _phonePairAddress.PlaceholderText = "192.168.1.5:37123";
        mirrorCard.Controls.Add(_phonePairAddress);
        mirrorCard.Controls.Add(SmallLabel("Kode pairing", 284, 190));
        StyleInput(_phonePairCode, 284, 214, 140);
        _phonePairCode.PlaceholderText = "123456";
        mirrorCard.Controls.Add(_phonePairCode);
        mirrorCard.Controls.Add(Hint(
            "Isi IP:port + kode dari HP, klik Pairing HP, lalu Mulai mirror.",
            28, 256, 664));
        phonePage.Controls.Add(mirrorCard);

        // ---------------- page: Perangkat ----------------
        devicesPage.Controls.Add(PageTitle("Perangkat",
            "Cari GadLink di jaringan lokal, dan kelola perangkat yang sudah dipercaya."));
        var discoverCard = Card(0, 86, 720, 232);
        discoverCard.Controls.Add(CardTitle("Ditemukan di jaringan", 28, 20));
        StyleList(_discovered, 28, 58, 492, 104);
        discoverCard.Controls.Add(_discovered);
        var discoverButton = new RoundedButton();
        StylePrimary(discoverButton, "Cari di jaringan", 536, 58, 156);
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
            28, 176, 664));
        devicesPage.Controls.Add(discoverCard);
        _discovered.DoubleClick += (_, _) =>
        {
            if (_discovered.SelectedItem is string item)
                _peerIp.Text = item.Split('—').Last().Trim();
        };

        var trustedCard = Card(0, 334, 720, 232);
        trustedCard.Controls.Add(CardTitle("Perangkat terpercaya", 28, 20));
        StyleList(_trusted, 28, 58, 492, 104);
        trustedCard.Controls.Add(_trusted);
        var removeTrusted = new RoundedButton();
        StyleGhost(removeTrusted, "Hapus kepercayaan", 536, 58, 156);
        removeTrusted.Click += (_, _) => RemoveSelectedTrusted();
        trustedCard.Controls.Add(removeTrusted);
        trustedCard.Controls.Add(Hint(
            "Perangkat terpercaya tersambung ulang otomatis tanpa kode. " +
            "Menghapus kepercayaan berarti pairing ulang pakai kode 6 digit.",
            28, 176, 664));
        devicesPage.Controls.Add(trustedCard);

        // ---------------- page: Pengaturan ----------------
        settingsPage.Controls.Add(PageTitle("Pengaturan",
            "Nama perangkat, sambungan otomatis, dan catatan aktivitas."));
        var settingsCard = Card(0, 86, 720, 262);
        settingsCard.Controls.Add(SmallLabel("Nama perangkat ini", 28, 20));
        StyleInput(_deviceName, 28, 44, 340);
        settingsCard.Controls.Add(_deviceName);
        _autoConnect.Text = "Sambung otomatis ke perangkat terpercaya";
        _autoConnect.Location = new Point(28, 98);
        _autoConnect.Size = new Size(430, 30);
        _autoConnect.AutoSize = false;
        _autoConnect.BackColor = Theme.Card;
        settingsCard.Controls.Add(_autoConnect);
        _startWithWindows.Text = "Jalankan GadLink saat Windows menyala";
        _startWithWindows.Location = new Point(28, 138);
        _startWithWindows.Size = new Size(430, 30);
        _startWithWindows.AutoSize = false;
        _startWithWindows.BackColor = Theme.Card;
        settingsCard.Controls.Add(_startWithWindows);
        settingsCard.Controls.Add(new Label
        {
            Text = "Hotkey kursor kembali: Ctrl+Alt+Esc atau Scroll Lock. " +
                   "Tombol X menyembunyikan GadLink ke system tray; keluar lewat klik kanan ikon tray.",
            Font = new Font("Segoe UI", 9f),
            ForeColor = Theme.Muted,
            Location = new Point(472, 44),
            AutoSize = false,
            Size = new Size(220, 120),
            BackColor = Theme.Card,
        });
        settingsCard.Controls.Add(SmallLabel("Tema tampilan", 28, 184));
        var themeOptions = new[]
        {
            ("light", "Terang"), ("dark", "Gelap"), ("system", "Ikuti Windows"),
        };
        for (var i = 0; i < themeOptions.Length; i++)
        {
            var (mode, label) = themeOptions[i];
            var button = new RoundedButton();
            StyleGhost(button, label, 28 + i * 162, 208, 150);
            button.Click += (_, _) =>
            {
                Settings.ThemeMode = mode;
                _store.Save();
                ApplyTheme();
            };
            _themeButtons[mode] = button;
            settingsCard.Controls.Add(button);
        }
        settingsPage.Controls.Add(settingsCard);

        var logCard = Card(0, 364, 720, 296);
        logCard.Controls.Add(CardTitle("Catatan aktivitas", 28, 20));
        _log.Multiline = true;
        _log.ReadOnly = true;
        _log.ScrollBars = ScrollBars.Vertical;
        _log.Location = new Point(28, 56);
        _log.Size = new Size(664, 220);
        _log.Font = new Font("Consolas", 8.5f);
        _log.BackColor = Theme.InputBg;
        _log.ForeColor = Theme.Muted;
        _log.BorderStyle = BorderStyle.FixedSingle;
        logCard.Controls.Add(_log);
        settingsPage.Controls.Add(logCard);


        // ---------------- page: Panduan ----------------
        guidePage.Controls.Add(PageTitle("Panduan",
            "Cara menghubungkan PC, laptop, dan HP. Baca dari atas, ikuti urutannya."));
        var guideCard = Card(0, 86, 720, 502);
        var guideText = new TextBox
        {
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Vertical,
            Location = new Point(28, 20),
            Size = new Size(664, 462),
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
        var panel = new Panel { Location = new Point(0, 0), Size = new Size(720, 74), BackColor = Theme.Bg };
        panel.Controls.Add(new Label
        {
            Text = title,
            Font = new Font("Segoe UI", 26f, FontStyle.Bold),
            ForeColor = Theme.Text,
            Location = new Point(0, 0),
            AutoSize = true,
            BackColor = Theme.Bg,
        });
        panel.Controls.Add(new Label
        {
            Text = subtitle,
            Font = new Font("Segoe UI", 10.5f),
            ForeColor = Theme.Muted,
            Location = new Point(2, 48),
            AutoSize = false,
            Size = new Size(716, 28),
            BackColor = Theme.Bg,
        });
        return panel;
    }

    private static RoundedPanel Card(int x, int y, int width, int height) => new()
    {
        Location = new Point(x, y),
        Size = new Size(width, height),
        Radius = 18,
        FillColor = Theme.Card,
        BorderColor = Theme.Faint,
    };

    private static Label CardTitle(string text, int x, int y) => new()
    {
        Text = text,
        Font = new Font("Segoe UI", 13f, FontStyle.Bold),
        ForeColor = Theme.Text,
        Location = new Point(x, y),
        AutoSize = true,
        BackColor = Theme.Card,
    };

    private static Label SmallLabel(string text, int x, int y) => new()
    {
        Text = text,
        Font = new Font("Segoe UI", 9.5f),
        ForeColor = Theme.Muted,
        Location = new Point(x, y),
        AutoSize = true,
        BackColor = Theme.Card,
    };

    private static Label Hint(string text, int x, int y, int width) => new()
    {
        Text = text,
        Font = new Font("Segoe UI", 9f),
        ForeColor = Theme.Muted,
        Location = new Point(x, y),
        AutoSize = false,
        Size = new Size(width, 52),
        BackColor = Theme.Card,
    };

    private static Label CenteredLabel(string text, int x, int y, int width,
        float size, bool bold, Color color) => new()
    {
        Text = text,
        Font = new Font("Segoe UI", size, bold ? FontStyle.Bold : FontStyle.Regular),
        ForeColor = color,
        Location = new Point(x, y),
        AutoSize = false,
        Size = new Size(width, 28),
        TextAlign = ContentAlignment.TopCenter,
        BackColor = Theme.Card,
    };

    private static void StyleInput(TextBox input, int x, int y, int width)
    {
        input.Location = new Point(x, y);
        input.Size = new Size(width, 34);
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
        button.Size = new Size(width, 42);
        button.Font = new Font("Segoe UI", 10.5f, FontStyle.Bold);
        button.BackColor = Theme.AccentDark;
        button.ForeColor = Color.White;
        button.FlatStyle = FlatStyle.Flat;
        button.FlatAppearance.BorderSize = 1;
        button.FlatAppearance.BorderColor = Theme.AccentDark;
        button.FlatAppearance.MouseOverBackColor = Theme.AccentHover;
        button.FlatAppearance.MouseDownBackColor = Theme.AccentHover;
        button.Cursor = Cursors.Hand;
    }

    private static void StyleGhost(Button button, string text, int x, int y, int width)
    {
        button.Text = text;
        button.Location = new Point(x, y);
        button.Size = new Size(width, 42);
        button.Font = new Font("Segoe UI", 10.5f, FontStyle.Bold);
        button.BackColor = Theme.Card;
        button.ForeColor = Theme.Text;
        button.FlatStyle = FlatStyle.Flat;
        button.FlatAppearance.BorderSize = 1;
        button.FlatAppearance.BorderColor = Theme.Faint;
        button.FlatAppearance.MouseOverBackColor = Theme.Bg;
        button.FlatAppearance.MouseDownBackColor = Theme.AccentSoft;
        button.Cursor = Cursors.Hand;
    }

    private Button SegmentButton(string text, int x, int y, int width)
    {
        var button = new RoundedButton { Radius = 12 };
        StyleGhost(button, text, x, y, width);
        button.Height = 42;
        button.BackColor = Theme.Bg;
        button.ForeColor = Theme.Muted;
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
            button.BackColor = selected ? Theme.AccentDark : Theme.Bg;
            button.ForeColor = selected ? Color.White : Theme.Muted;
            button.FlatAppearance.BorderColor = selected ? Theme.AccentDark : Theme.Faint;
            button.FlatAppearance.MouseOverBackColor = selected ? Theme.AccentHover : Theme.AccentSoft;
            button.FlatAppearance.MouseDownBackColor = selected ? Theme.AccentHover : Theme.AccentSoft;
            button.Font = new Font("Segoe UI", 10.5f, FontStyle.Bold);
            button.Invalidate();
        }
    }

    /// <summary>Reflect the real touchpad server state on the HP page.</summary>
    private void RefreshTouchpadUi()
    {
        var running = _phone.TouchpadRunning;
        _touchButton.Text = running ? "Matikan touchpad" : "Nyalakan touchpad";
        _touchpadUrl.Text = running ? _phone.TouchpadUrl() : "";
        _touchpadState.Text = running
            ? "\u25cf Touchpad menyala \u2014 HP bisa mengendalikan PC ini"
            : "\u25cb Touchpad mati";
        _touchpadState.ForeColor = running ? Theme.Accent : Theme.Muted;
    }


    /// <summary>
    /// Popup izin HP: scan di APK memilih PC ini, user di PC ini yang
    /// memutuskan. Non-blocking untuk server touchpad (TaskCompletionSource),
    /// selalu di thread UI, muncul walau jendela utama di tray.
    /// </summary>
    private Task<bool> AskPhoneApprovalAsync(string phoneName, string remoteIp)
    {
        var completion = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        Ui(() =>
        {
            var form = new Form
            {
                Text = "GadLink \u2014 izin HP",
                StartPosition = FormStartPosition.CenterScreen,
                FormBorderStyle = FormBorderStyle.FixedDialog,
                MaximizeBox = false,
                MinimizeBox = false,
                ShowInTaskbar = true,
                TopMost = true,
                ClientSize = new Size(420, 210),
                BackColor = Theme.Bg,
                Font = new Font("Segoe UI", 10.5f),
            };
            var title = new Label
            {
                Text = "HP mau tersambung",
                Font = new Font("Segoe UI", 16f, FontStyle.Bold),
                ForeColor = Theme.Text,
                AutoSize = false,
                Location = new Point(24, 20),
                Size = new Size(372, 34),
            };
            var body = new Label
            {
                Text = $"{phoneName} ({remoteIp}) mau mengendalikan PC ini " +
                       "lewat touchpad GadLink. Izinkan?",
                ForeColor = Theme.Muted,
                AutoSize = false,
                Location = new Point(24, 58),
                Size = new Size(372, 52),
            };
            var allow = new RoundedButton
            {
                Text = "Izinkan",
                Location = new Point(24, 140),
                Size = new Size(180, 46),
                BackColor = Theme.AccentDark,
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 11f, FontStyle.Bold),
            };
            allow.FlatAppearance.BorderSize = 0;
            var deny = new RoundedButton
            {
                Text = "Tolak",
                Location = new Point(216, 140),
                Size = new Size(180, 46),
                BackColor = Theme.Card,
                ForeColor = Theme.Text,
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 11f, FontStyle.Bold),
            };
            deny.FlatAppearance.BorderColor = Theme.Faint;
            var timer = new System.Windows.Forms.Timer { Interval = 55000 };
            void Finish(bool approved)
            {
                timer.Stop();
                completion.TrySetResult(approved);
                form.Close();
            }
            allow.Click += (_, _) => Finish(true);
            deny.Click += (_, _) => Finish(false);
            form.FormClosed += (_, _) =>
            {
                timer.Dispose();
                completion.TrySetResult(false);
            };
            timer.Tick += (_, _) => Finish(false);
            form.Controls.Add(title);
            form.Controls.Add(body);
            form.Controls.Add(allow);
            form.Controls.Add(deny);
            form.AcceptButton = allow;
            form.CancelButton = deny;
            timer.Start();
            form.Show();
            form.Activate();
        });
        return completion.Task;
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
        _files.ProgressChanged += progress => Ui(() => ShowTransferProgress(progress));
        _phone.Log += message => Ui(() => Log(message));
        _phone.OnTouchMove = TouchMove;
        _phone.OnTouchClick = TouchClick;
        _phone.OnTouchScroll = TouchScroll;
        _phone.OnTouchType = TouchType;
        _phone.OnTouchKey = TouchKey;
        _phone.OnPairRequest = AskPhoneApprovalAsync;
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
            UpdateStatus();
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
            UpdateStatus();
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


    // ---------------------------------------------------------------- theme

    private bool ResolveDarkTheme()
    {
        return Settings.ThemeMode switch
        {
            "dark" => true,
            "light" => false,
            _ => WindowsUsesDarkTheme(),
        };
    }

    private static bool WindowsUsesDarkTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int light && light == 0;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Switch palette live: remap every captured color from the
    /// old palette to the new one, then repaint. No restart needed.</summary>
    private void ApplyTheme()
    {
        var dark = ResolveDarkTheme();
        if (dark != Theme.Dark)
        {
            Theme.Dark = dark;
            RemapColors(this, dark);
        }
        RefreshThemeButtons();
        RefreshPositionButtons();
        UpdateStatus();
        Invalidate(true);
        if (IsHandleCreated)
        {
            try
            {
                var value = dark ? 1 : 0;
                DwmSetWindowAttribute(Handle, 20, ref value, sizeof(int));
            }
            catch
            {
                // Older Windows: title bar keeps its color.
            }
        }
    }

    private void RefreshThemeButtons()
    {
        foreach (var (mode, button) in _themeButtons)
        {
            var selected = Settings.ThemeMode == mode;
            button.BackColor = selected ? Theme.AccentDark : Theme.Card;
            button.ForeColor = selected ? Color.White : Theme.Text;
            button.FlatAppearance.BorderColor = selected ? Theme.AccentDark : Theme.Faint;
            button.FlatAppearance.MouseOverBackColor =
                selected ? Theme.AccentHover : Theme.Bg;
            button.FlatAppearance.MouseDownBackColor =
                selected ? Theme.AccentHover : Theme.AccentSoft;
            button.Invalidate();
        }
    }

    // Light <-> dark pairs. Foreground and background differ for white
    // (text on accent stays white) and teal (bright for text on dark,
    // deeper fill for buttons).
    private static readonly (Color Light, Color Dark)[] BgPairs =
    {
        (Color.FromArgb(246, 248, 247), Color.FromArgb(18, 20, 19)),
        (Color.White, Color.FromArgb(30, 34, 32)),
        (Color.FromArgb(226, 232, 230), Color.FromArgb(52, 60, 57)),
        (Color.FromArgb(13, 118, 110), Color.FromArgb(13, 148, 136)),
        (Color.FromArgb(11, 102, 95), Color.FromArgb(15, 165, 150)),
        (Color.FromArgb(224, 242, 240), Color.FromArgb(19, 55, 50)),
        (Color.FromArgb(18, 32, 29), Color.FromArgb(237, 242, 240)),
        (Color.FromArgb(110, 124, 120), Color.FromArgb(154, 168, 163)),
        (Color.FromArgb(220, 38, 38), Color.FromArgb(248, 113, 113)),
    };

    private static readonly (Color Light, Color Dark)[] FgPairs =
    {
        (Color.FromArgb(18, 32, 29), Color.FromArgb(237, 242, 240)),
        (Color.FromArgb(110, 124, 120), Color.FromArgb(154, 168, 163)),
        (Color.FromArgb(13, 118, 110), Color.FromArgb(45, 212, 191)),
        (Color.FromArgb(220, 38, 38), Color.FromArgb(248, 113, 113)),
        (Color.FromArgb(226, 232, 230), Color.FromArgb(52, 60, 57)),
        (Color.FromArgb(246, 248, 247), Color.FromArgb(18, 20, 19)),
    };

    private static Color Remap(Color color, bool toDark,
        (Color Light, Color Dark)[] pairs)
    {
        if (color.IsEmpty || color.A == 0) return color;
        foreach (var (light, dark) in pairs)
        {
            if (toDark && color.ToArgb() == light.ToArgb()) return dark;
            if (!toDark && color.ToArgb() == dark.ToArgb()) return light;
        }
        return color;
    }

    private static void RemapColors(Control control, bool toDark)
    {
        control.BackColor = Remap(control.BackColor, toDark, BgPairs);
        control.ForeColor = Remap(control.ForeColor, toDark, FgPairs);
        if (control is Button button)
        {
            button.FlatAppearance.BorderColor =
                Remap(button.FlatAppearance.BorderColor, toDark, BgPairs);
            button.FlatAppearance.MouseOverBackColor =
                Remap(button.FlatAppearance.MouseOverBackColor, toDark, BgPairs);
            button.FlatAppearance.MouseDownBackColor =
                Remap(button.FlatAppearance.MouseDownBackColor, toDark, BgPairs);
        }
        if (control is RoundedPanel panel)
        {
            panel.FillColor = Remap(panel.FillColor, toDark, BgPairs);
            panel.BorderColor = Remap(panel.BorderColor, toDark, BgPairs);
        }
        if (control is NavButton nav) nav.Selected = nav.Selected;
        foreach (Control child in control.Controls) RemapColors(child, toDark);
        control.Invalidate();
    }

    private void LoadSettingsIntoUi()
    {
        _deviceName.Text = Settings.DeviceName;
        _allowControl.Checked = Settings.AllowControl;
        _peerIp.Text = Settings.LastPeerIp;
        RefreshPositionButtons();
        _autoConnect.Checked = Settings.AutoConnect;
        RefreshThemeButtons();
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
        }
        catch (Exception ex)
        {
            Log("Touchpad HP gagal nyala: " + ex.Message);
        }
        RefreshTouchpadUi();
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

    /// <summary>
    /// Single source of truth for every live status surface (Komputer card,
    /// Saling Kendali headline, sidebar, tray, monitor visual). Derived
    /// purely from real state: _link.IsConnected / PeerName /
    /// PeerMutualControl, _edge.IsRemote (this PC controls the peer),
    /// _peerControllingMe (peer controls this PC) and the local mutual
    /// toggle. Called on every link event, peer remote/mutual change,
    /// Enter/ExitRemoteMode, toggle change, and once a second via the
    /// PeerLink heartbeat StateChanged, so it can never go stale.
    /// </summary>
    private void UpdateStatus()
    {
        if (IsDisposed) return;
        if (_edge is not null)
        {
            _edge.RemoteWidth = _link.RemoteScreenWidth;
            _edge.RemoteHeight = _link.RemoteScreenHeight;
        }

        var connected = _link.IsConnected;
        var peer = string.IsNullOrWhiteSpace(_link.PeerName) ? "pasangan" : _link.PeerName;
        var iControl = connected && _edge?.IsRemote == true;
        var peerControls = connected && _peerControllingMe && !iControl;
        var mutualBothOn = Settings.MutualControl && _link.PeerMutualControl;

        _thisDeviceName.Text = string.IsNullOrWhiteSpace(Settings.DeviceName)
            ? Environment.MachineName
            : Settings.DeviceName;

        // ---- Komputer page ----
        _status.Text = connected ? $"Tersambung ke {peer}" : "Belum tersambung";
        _statusDot.ForeColor = connected ? Theme.Green : Theme.Muted;
        _cursorWhere.Text = iControl ? $"Kursor di {peer}" : "Kursor di PC ini";
        _controlStatus.Text = iControl
            ? $"PC ini mengendalikan {peer} \u2014 kursor di {peer}, Ctrl+Alt+Esc untuk kembali"
            : peerControls
                ? $"{peer} mengendalikan PC ini \u2014 mouse/keyboard PC ini ditahan, Ctrl+Alt+Esc untuk mengambil alih"
                : !connected
                    ? "Tidak ada yang mengendalikan \u2014 kursor di PC ini"
                    : !Settings.MutualControl
                        ? "Tidak ada yang mengendalikan \u2014 saling kendali mati di PC ini, kursor di PC ini"
                        : !_link.PeerMutualControl
                            ? $"Tidak ada yang mengendalikan \u2014 saling kendali mati di {peer}, kursor di PC ini"
                            : "Tidak ada yang mengendalikan \u2014 kursor di PC ini";
        _controlStatus.ForeColor = iControl || peerControls ? Theme.Accent : Theme.Muted;
        _thisDeviceRole.Text = iControl
            ? "mengendalikan pasangan"
            : peerControls
                ? "dikendalikan pasangan"
                : !connected && Settings.AllowControl
                    ? "siap dikendalikan"
                    : "kursor di sini";
        _thisDeviceRole.ForeColor = iControl || peerControls ? Theme.Accent : Theme.Muted;
        if (connected)
        {
            _peerDeviceName.Text = peer;
            _peerDeviceInfo.Text = $"di {PositionText()}"
                + (iControl ? "\ndikendalikan PC ini"
                    : peerControls ? "\nmengendalikan PC ini" : "");
        }
        else
        {
            var trusted = Settings.TrustedPeers.FirstOrDefault();
            _peerDeviceName.Text = trusted?.Name ?? "Pasangan";
            _peerDeviceInfo.Text = trusted is null
                ? $"di {PositionText()}\npairing dulu pakai kode 6 digit"
                : $"di {PositionText()}\n{trusted.LastIp} \u00b7 menunggu sambungan";
        }
        _positionHint.Text =
            $"Geser kursor melewati tepi {PositionText()} untuk menyeberang ke pasangan.";
        _monitorVisual.RefreshState(connected, iControl, Settings.PeerPosition);

        // ---- Saling Kendali page ----
        _mutualThisState.Text = Settings.MutualControl
            ? "\u25cf PC ini \u00b7 menyala"
            : "\u25cb PC ini \u00b7 mati";
        _mutualThisState.ForeColor = Settings.MutualControl ? Theme.Accent : Theme.Muted;
        _mutualPeerState.Text = !connected
            ? "\u25cb Pasangan \u00b7 belum tersambung"
            : _link.PeerMutualControl
                ? $"\u25cf {peer} \u00b7 menyala"
                : $"\u25cb {peer} \u00b7 mati";
        _mutualPeerState.ForeColor = connected && _link.PeerMutualControl
            ? Theme.Accent
            : Theme.Muted;
        _mutualStatus.Text = !connected
            ? "Belum tersambung"
            : iControl
                ? $"PC ini mengendalikan {peer}"
                : peerControls
                    ? $"{peer} mengendalikan PC ini"
                    : "Tidak ada yang mengendalikan";
        _mutualDetail.Text = !connected
            ? "Sambungkan pasangan di halaman Komputer dulu. Kursor di PC ini, tidak ada yang mengendalikan."
            : iControl
                ? $"Kursor di {peer}. Mouse dan keyboard PC ini sekarang mengendalikan {peer}. " +
                  "Ctrl+Alt+Esc atau Lepaskan kendali untuk pulang."
                : peerControls
                    ? $"Kursor di PC ini, digerakkan dari {peer}. Mouse/keyboard PC ini ditahan " +
                      "\u2014 Ctrl+Alt+Esc untuk mengambil alih."
                    : !Settings.MutualControl
                        ? "Saling kendali mati di PC ini \u2014 nyalakan toggle di atas. Kursor di PC ini."
                        : !_link.PeerMutualControl
                            ? $"Saling kendali mati di {peer} \u2014 harus menyala di kedua device. Kursor di PC ini."
                            : "Geser kursor ke tepi layar, atau ambil alih dari sini. Kursor di PC ini.";
        _takeoverButton.Text = connected && peer.Length <= 20
            ? $"Ambil alih {peer}"
            : "Ambil alih pasangan";
        _takeoverButton.Enabled = connected && mutualBothOn && !iControl;
        _releaseButton.Enabled = connected && (iControl || peerControls);
        _disconnectButton.Enabled = connected;

        // ---- sidebar + tray ----
        _sidebarDot.ForeColor = connected ? Theme.Green : Theme.Muted;
        _sidebarStatus.Text = connected ? $"Tersambung\n{peer}" : "Belum tersambung";
        _tray.Text = iControl
            ? "GadLink \u2014 mengendalikan pasangan"
            : peerControls
                ? "GadLink \u2014 dikendalikan pasangan"
                : connected
                    ? "GadLink \u2014 tersambung"
                    : "GadLink";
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
        Ui(UpdateStatus);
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

    private void ShowTransferProgress(FileTransfer.TransferProgress progress)
    {
        _transferHideTimer.Stop();
        _transferFailed = progress.Failed;
        _transferFraction = progress.Total > 0
            ? (double)progress.Done / progress.Total : 0;
        var percent = (int)Math.Round(_transferFraction * 100);
        var direction = progress.Sending
            ? $"Mengirim ke {_link.PeerName}" : $"Menerima dari {_link.PeerName}";
        if (progress.Finished)
        {
            _transferTitle.Text = progress.Sending
                ? $"Selesai terkirim: {progress.Name}"
                : $"Selesai diterima: {progress.Name}";
            _transferDetail.Text = progress.Sending
                ? $"{FormatTransferBytes(progress.Total)} terkirim. Paste di sana dengan Ctrl+V."
                : $"{FormatTransferBytes(progress.Total)} diterima. Paste dengan Ctrl+V.";
            _transferHideTimer.Start();
            _tray.ShowBalloonTip(4000, "GadLink", _transferTitle.Text,
                ToolTipIcon.Info);
        }
        else if (progress.Failed)
        {
            _transferTitle.Text = $"Transfer gagal: {progress.Name}";
            _transferDetail.Text =
                $"{FormatTransferBytes(progress.Done)} dari {FormatTransferBytes(progress.Total)} ({percent}%). {progress.Error}";
            _transferHideTimer.Start();
            _tray.ShowBalloonTip(5000, "GadLink", _transferTitle.Text,
                ToolTipIcon.Warning);
        }
        else
        {
            _transferTitle.Text = $"{direction}: {progress.Name} \u2014 {percent}%";
            var speed = progress.BytesPerSecond > 0
                ? $"{FormatTransferBytes((long)progress.BytesPerSecond)}/detik"
                : "menghitung kecepatan...";
            var eta = "";
            if (progress.BytesPerSecond > 0 && progress.Total > progress.Done)
            {
                var seconds = (progress.Total - progress.Done)
                    / progress.BytesPerSecond;
                eta = seconds >= 3600
                    ? $" \u00b7 sisa sekitar {seconds / 3600:0.0} jam"
                    : seconds >= 60
                        ? $" \u00b7 sisa sekitar {seconds / 60:0} menit"
                        : $" \u00b7 sisa sekitar {seconds:0} detik";
            }
            _transferDetail.Text =
                $"{FormatTransferBytes(progress.Done)} dari {FormatTransferBytes(progress.Total)} \u00b7 {speed}{eta}. Jangan tutup GadLink.";
        }
        _transferBanner.Visible = true;
        _transferBanner.BringToFront();
        _transferBar.Invalidate();
    }

    private static string FormatTransferBytes(long bytes) => bytes switch
    {
        >= 1024L * 1024 * 1024 => $"{bytes / 1024.0 / 1024 / 1024:0.00} GB",
        >= 1024 * 1024 => $"{bytes / 1024.0 / 1024:0.0} MB",
        >= 1024 => $"{bytes / 1024} KB",
        _ => $"{bytes} B",
    };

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
