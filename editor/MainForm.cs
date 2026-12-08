using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace LibertyCore.GmTool;

internal sealed class MainForm : Form
{
    private const int WmNcLButtonDown = 0xA1;
    private const int HtCaption = 0x2;

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    private static extern nint SendMessage(nint hWnd, int msg, int wParam, int lParam);

    private readonly GmApiClient _api = new();
    private readonly System.Windows.Forms.Timer _pollTimer = new() { Interval = 500 };

    private bool _serverOnline;
    private bool _sessionConnected;
    private bool _isPinned = true;
    private DevStatusDto? _lastStatus;

    private readonly Panel _headerBar = new();
    private readonly Label _lblConnDot = new();
    private readonly TlButton _btnPin = new();
    private readonly TlButton _btnMin = new();
    private readonly TlButton _btnClose = new();

    private readonly Label _lblCharInfo = new();
    private readonly Label _lblWeaponStep = new();
    private readonly Label _lblCoords = new();
    private readonly TlVitalBar _hpBar = new();
    private readonly TlVitalBar _mpBar = new();
    private readonly TextBox _txtX = new();
    private readonly TextBox _txtY = new();
    private readonly TextBox _txtZ = new();

    private readonly TlToggle _togGod = new();
    private readonly TlToggle _togNoCd = new();
    private readonly TlToggle _togInfMp = new();
    private readonly TlToggle _togFreezeAi = new();

    private readonly TlButton[] _gateButtons = new TlButton[6];
    private readonly Label _lblFooter = new();

    public MainForm()
    {
        Text = "LibertyCore // Solisium GM Console";
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.CenterScreen;
        Size = new Size(444, 718);
        BackColor = TlTheme.BgObsidian;
        ForeColor = TlTheme.TextPrimary;
        DoubleBuffered = true;
        TopMost = _isPinned;

        BuildHeader();
        BuildTelemetryCard();
        BuildTogglesCard();
        BuildTutorialGatesCard();
        BuildActionsCard();
        BuildFooter();

        _pollTimer.Tick += async (_, _) => await RefreshStatusAsync();
        _pollTimer.Start();
        Load += async (_, _) => await RefreshStatusAsync();
        FormClosed += (_, _) =>
        {
            _pollTimer.Stop();
            _pollTimer.Dispose();
            _api.Dispose();
        };
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        var outer = new Rectangle(0, 0, Width - 1, Height - 1);
        var inner = new Rectangle(4, 4, Width - 9, Height - 9);

        using var outerPen = new Pen(TlTheme.GoldBright, 1.5f);
        using var innerPen = new Pen(TlTheme.GoldDim, 1f);
        using var outerPath = TlTheme.CreateChamferedPath(outer, 10);
        using var innerPath = TlTheme.CreateChamferedPath(inner, 8);
        g.DrawPath(outerPen, outerPath);
        g.DrawPath(innerPen, innerPath);
        TlTheme.DrawCornerDiamonds(g, outer, TlTheme.GoldBright, 4);
    }

    private void BuildHeader()
    {
        _headerBar.SetBounds(8, 8, Width - 16, 40);
        _headerBar.BackColor = TlTheme.BgCard;
        _headerBar.Cursor = Cursors.SizeAll;
        _headerBar.MouseDown += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
            {
                ReleaseCapture();
                SendMessage(Handle, WmNcLButtonDown, HtCaption, 0);
            }
        };
        _headerBar.Paint += (_, e) =>
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var grad = new LinearGradientBrush(_headerBar.ClientRectangle, TlTheme.BgCardElevated, TlTheme.BgObsidian, LinearGradientMode.Vertical);
            g.FillRectangle(grad, _headerBar.ClientRectangle);
            using var linePen = new Pen(TlTheme.GoldAntique, 1f);
            g.DrawLine(linePen, 0, _headerBar.Height - 1, _headerBar.Width, _headerBar.Height - 1);

            using Font titleFont = TlTheme.CreateHeaderFont(9.5f, FontStyle.Bold);
            using var goldBrush = new SolidBrush(TlTheme.GoldBright);
            g.DrawString("LIBERTYCORE // SOLISIUM GM CONSOLE", titleFont, goldBrush, 10, 11);
        };

        _lblConnDot.SetBounds(274, 12, 62, 18);
        _lblConnDot.Font = TlTheme.CreateMonoFont(7.5f, FontStyle.Bold);
        _lblConnDot.Text = "● OFFLINE";
        _lblConnDot.ForeColor = TlTheme.HpBright;
        _lblConnDot.BackColor = Color.Transparent;
        _lblConnDot.TextAlign = ContentAlignment.MiddleRight;

        _btnPin.SetBounds(342, 7, 32, 24);
        _btnPin.Text = "PIN";
        _btnPin.Font = TlTheme.CreateUiFont(7.2f, FontStyle.Bold);
        _btnPin.IsActiveGate = _isPinned;
        _btnPin.Click += (_, _) =>
        {
            _isPinned = !_isPinned;
            TopMost = _isPinned;
            _btnPin.IsActiveGate = _isPinned;
            SetFooter($"Always On Top: {(_isPinned ? "ON" : "OFF")}");
        };

        _btnMin.SetBounds(378, 7, 22, 24);
        _btnMin.Text = "_";
        _btnMin.Click += (_, _) => WindowState = FormWindowState.Minimized;

        _btnClose.SetBounds(404, 7, 22, 24);
        _btnClose.Text = "X";
        _btnClose.AccentColor = TlTheme.HpBright;
        _btnClose.Click += (_, _) => Close();

        _headerBar.Controls.AddRange([_lblConnDot, _btnPin, _btnMin, _btnClose]);
        Controls.Add(_headerBar);
    }

    private void BuildTelemetryCard()
    {
        var card = new TlPanel
        {
            SectionTitle = "Character Telemetry & Vitals",
            Bounds = new Rectangle(12, 56, Width - 24, 198)
        };

        _lblCharInfo.SetBounds(12, 32, card.Width - 24, 20);
        _lblCharInfo.Font = TlTheme.CreateUiFont(9.5f, FontStyle.Bold);
        _lblCharInfo.ForeColor = TlTheme.TextPrimary;
        _lblCharInfo.BackColor = Color.Transparent;
        _lblCharInfo.Text = "Awaiting World Server (127.0.0.1:11099)...";

        _lblWeaponStep.SetBounds(12, 52, card.Width - 24, 18);
        _lblWeaponStep.Font = TlTheme.CreateUiFont(8.25f, FontStyle.Regular);
        _lblWeaponStep.ForeColor = TlTheme.AstralCyan;
        _lblWeaponStep.BackColor = Color.Transparent;
        _lblWeaponStep.Text = "Weapon: --   |   Tutorial Stage: --";

        _hpBar.SetBounds(12, 74, card.Width - 24, 22);
        _hpBar.Label = "HP";
        _hpBar.FillDark = TlTheme.HpDark;
        _hpBar.FillBright = TlTheme.HpBright;
        _hpBar.SetValues(0, 5562);

        _mpBar.SetBounds(12, 100, card.Width - 24, 22);
        _mpBar.Label = "MP";
        _mpBar.FillDark = TlTheme.MpDark;
        _mpBar.FillBright = TlTheme.MpBright;
        _mpBar.SetValues(0, 450);

        _lblCoords.SetBounds(12, 128, card.Width - 114, 22);
        _lblCoords.Font = TlTheme.CreateMonoFont(8.25f, FontStyle.Regular);
        _lblCoords.ForeColor = TlTheme.GoldBright;
        _lblCoords.BackColor = Color.Transparent;
        _lblCoords.Text = "XYZ: (0.0, 0.0, 0.0)";
        _lblCoords.TextAlign = ContentAlignment.MiddleLeft;

        var btnCopy = new TlButton { Text = "Copy Coords", Bounds = new Rectangle(card.Width - 102, 126, 90, 24), Font = TlTheme.CreateUiFont(7.75f, FontStyle.Bold) };
        btnCopy.Click += (_, _) =>
        {
            if (_lastStatus is not null)
            {
                string coordText = FormattableString.Invariant($"{_lastStatus.X:F2}, {_lastStatus.Y:F2}, {_lastStatus.Z:F2}");
                Clipboard.SetText(coordText);
                SetFooter($"Copied coords: {coordText}");
            }
        };

        ConfigureCoordBox(_txtX, 12, 158, 92, "X");
        ConfigureCoordBox(_txtY, 110, 158, 92, "Y");
        ConfigureCoordBox(_txtZ, 208, 158, 92, "Z");

        var btnTp = new TlButton { Text = "Teleport", Bounds = new Rectangle(306, 156, card.Width - 318, 28) };
        btnTp.Click += async (_, _) =>
        {
            if (float.TryParse(_txtX.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out float x) &&
                float.TryParse(_txtY.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out float y) &&
                float.TryParse(_txtZ.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out float z))
            {
                (bool ok, string msg) = await _api.TeleportAsync(x, y, z);
                SetFooter(msg, ok);
                await RefreshStatusAsync();
            }
            else
            {
                SetFooter("Enter valid numeric X, Y, Z coordinates.", false);
            }
        };

        card.Controls.AddRange([_lblCharInfo, _lblWeaponStep, _hpBar, _mpBar, _lblCoords, btnCopy, _txtX, _txtY, _txtZ, btnTp]);
        Controls.Add(card);
    }

    private void BuildTogglesCard()
    {
        var card = new TlPanel
        {
            SectionTitle = "Dev Combat Toggles",
            Bounds = new Rectangle(12, 262, Width - 24, 102)
        };

        int halfW = (card.Width - 32) / 2;
        _togGod.Text = "God Mode";
        _togGod.Bounds = new Rectangle(12, 34, halfW, 28);
        _togGod.CheckedChanged += async (_, _) => await ToggleFlagAsync("god");

        _togNoCd.Text = "No Cooldowns";
        _togNoCd.Bounds = new Rectangle(20 + halfW, 34, halfW, 28);
        _togNoCd.CheckedChanged += async (_, _) => await ToggleFlagAsync("nocd");

        _togInfMp.Text = "Infinite MP / Stam";
        _togInfMp.Bounds = new Rectangle(12, 66, halfW, 28);
        _togInfMp.CheckedChanged += async (_, _) => await ToggleFlagAsync("infmp");

        _togFreezeAi.Text = "Freeze Monster AI";
        _togFreezeAi.Bounds = new Rectangle(20 + halfW, 66, halfW, 28);
        _togFreezeAi.CheckedChanged += async (_, _) => await ToggleFlagAsync("freezeai");

        card.Controls.AddRange([_togGod, _togNoCd, _togInfMp, _togFreezeAi]);
        Controls.Add(card);
    }

    private void BuildTutorialGatesCard()
    {
        var card = new TlPanel
        {
            SectionTitle = "Tutorial Gate Warps (Zone 20202)",
            Bounds = new Rectangle(12, 372, Width - 24, 152)
        };

        string[] labels =
        [
            "Reset Tutorial",
            "Gate 1: Basic Combat",
            "Gate 2: Q Block",
            "Gate 3: Weapon Swap",
            "Gate 4: Shift Dash Morph",
            "Gate 5: Final Boss"
        ];

        int colW = (card.Width - 32) / 2;
        for (int i = 0; i < labels.Length; i++)
        {
            int step = i;
            int col = i % 2;
            int row = i / 2;
            var btn = new TlButton
            {
                Text = labels[i],
                Bounds = new Rectangle(12 + (col * (colW + 8)), 36 + (row * 36), colW, 30)
            };
            btn.Click += async (_, _) =>
            {
                (bool ok, string msg) = await _api.JumpTutorialAsync(step);
                SetFooter(msg, ok);
                await RefreshStatusAsync();
            };
            _gateButtons[i] = btn;
            card.Controls.Add(btn);
        }

        Controls.Add(card);
    }

    private void BuildActionsCard()
    {
        var card = new TlPanel
        {
            SectionTitle = "World & Cinematic Actions",
            Bounds = new Rectangle(12, 532, Width - 24, 144)
        };

        int fullW = card.Width - 24;
        var btnSwap = new TlButton { Text = "Force Weapon Swap (Y)", Bounds = new Rectangle(12, 36, fullW, 30) };
        btnSwap.Click += async (_, _) => await RunActionAsync("swapweapon");

        var btnBossCs = new TlButton { Text = "Trigger Boss Cutscene (SNR_FI_CS_20_MeetYan)", Bounds = new Rectangle(12, 72, fullW, 30), AccentColor = TlTheme.GoldBright };
        btnBossCs.Click += async (_, _) => await RunActionAsync("bosscutscene");

        var btnExit = new TlButton { Text = "Exit to Open World (Kastleton / Zone 20212)", Bounds = new Rectangle(12, 108, fullW, 30), AccentColor = TlTheme.AstralCyan };
        btnExit.Click += async (_, _) => await RunActionAsync("exittoopenworld");

        card.Controls.AddRange([btnSwap, btnBossCs, btnExit]);
        Controls.Add(card);
    }

    private void BuildFooter()
    {
        _lblFooter.SetBounds(14, Height - 32, Width - 28, 22);
        _lblFooter.Font = TlTheme.CreateMonoFont(8f, FontStyle.Regular);
        _lblFooter.ForeColor = TlTheme.TextSecondary;
        _lblFooter.BackColor = Color.Transparent;
        _lblFooter.Text = "Ready — polling http://127.0.0.1:11099/dev/status (500ms)";
        Controls.Add(_lblFooter);
    }

    private static void ConfigureCoordBox(TextBox box, int x, int y, int width, string placeholder)
    {
        box.SetBounds(x, y, width, 24);
        box.BackColor = TlTheme.BgInput;
        box.ForeColor = TlTheme.TextPrimary;
        box.BorderStyle = BorderStyle.FixedSingle;
        box.Font = TlTheme.CreateMonoFont(8.5f, FontStyle.Regular);
        box.PlaceholderText = placeholder;
    }

    private async Task ToggleFlagAsync(string flag)
    {
        (bool ok, string msg) = await _api.ToggleFlagAsync(flag);
        SetFooter(msg, ok);
        await RefreshStatusAsync();
    }

    private async Task RunActionAsync(string action)
    {
        (bool ok, string msg) = await _api.RunActionAsync(action);
        SetFooter(msg, ok);
        await RefreshStatusAsync();
    }

    private async Task RefreshStatusAsync()
    {
        DevStatusDto? st = await _api.GetStatusAsync();
        if (IsDisposed)
        {
            return;
        }

        _serverOnline = st is not null;
        _sessionConnected = st is { Connected: true };
        _lastStatus = st;

        if (!_serverOnline)
        {
            _lblConnDot.Text = "● OFFLINE";
            _lblConnDot.ForeColor = TlTheme.HpBright;
            _lblCharInfo.Text = "World Server Offline (127.0.0.1:11099)";
            return;
        }

        _lblConnDot.Text = _sessionConnected ? "● ONLINE" : "● IDLE";
        _lblConnDot.ForeColor = _sessionConnected ? TlTheme.AstralTeal : TlTheme.GoldBright;

        if (st is not null)
        {
            _lblCharInfo.Text = _sessionConnected
                ? $"{st.CharName}   |   Zone {st.ZoneId}   |   NPCs: {st.NearbyNpcs?.Length ?? 0}"
                : "World Online — Waiting for Client Login";
            _lblWeaponStep.Text = $"Weapon: {st.ActiveWeaponName} (Slot {st.ActiveWeaponSlot})   |   Tutorial Stage: {st.TutorialStep}";
            _hpBar.SetValues(st.Hp, Math.Max(1, st.MaxHp));
            _mpBar.SetValues(st.Mp, Math.Max(1, st.MaxMp));
            _lblCoords.Text = FormattableString.Invariant($"XYZ: ({st.X:F1}, {st.Y:F1}, {st.Z:F1})");

            if (!_txtX.Focused && string.IsNullOrWhiteSpace(_txtX.Text) && _sessionConnected)
            {
                _txtX.Text = st.X.ToString("F1", CultureInfo.InvariantCulture);
                _txtY.Text = st.Y.ToString("F1", CultureInfo.InvariantCulture);
                _txtZ.Text = st.Z.ToString("F1", CultureInfo.InvariantCulture);
            }

            _togGod.Checked = st.GodMode;
            _togNoCd.Checked = st.NoCooldown;
            _togInfMp.Checked = st.InfiniteMp;
            _togFreezeAi.Checked = st.FreezeAi;

            for (int i = 0; i < _gateButtons.Length; i++)
            {
                _gateButtons[i].IsActiveGate = _sessionConnected && i > 0 && st.TutorialStep == (i - 1);
            }
        }
    }

    private void SetFooter(string message, bool ok = true)
    {
        _lblFooter.ForeColor = ok ? TlTheme.AstralTeal : TlTheme.HpBright;
        _lblFooter.Text = $"[{DateTime.Now:HH:mm:ss}] {message}";
    }
}
