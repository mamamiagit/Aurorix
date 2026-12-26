using System.Drawing;
using System.Drawing.Drawing2D;
using System.Net.Http;
using System.Windows.Forms;

namespace AuroraAssetTool.Forms;

/// <summary>
/// Shown before MainForm. Checks internet connectivity (needed for the Online Assets tab)
/// and shows a short welcome, then lets the user continue or exit.
/// </summary>
public sealed class SplashForm : Form
{
    public bool Continue { get; private set; }

    private readonly bool _darkMode;
    private readonly Label _statusLabel = new();
    private readonly LegacyGreenProgressBar _progressBar = new();
    private readonly Button _retryButton = new();
    private readonly Button _continueButton = new();
    private readonly Button _exitButton = new();

    // Same near-black palette MainForm's ApplyTheme uses, so the splash screen and the main
    // window feel like one consistent app rather than two different shades of "dark".
    private static readonly Color DarkBack = Color.FromArgb(16, 16, 18);
    private static readonly Color DarkFore = Color.Gainsboro;

    public SplashForm(bool darkMode = false, bool skipConnectivityCheck = false)
    {
        _darkMode = darkMode;

        Text = "Aurorix";
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96F, 96F);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterScreen;
        MaximizeBox = false;
        MinimizeBox = false;
        ClientSize = new Size(520, 310);
        BackColor = _darkMode ? DarkBack : SystemColors.Control;

        BuildLayout();
        if (skipConnectivityCheck)
        {
            _statusLabel.Text = "Ready. Online Asset search requires an internet connection.";
            _progressBar.Style = ProgressBarStyle.Blocks;
            _progressBar.Value = 100;
            _continueButton.Enabled = true;
        }
        else
        {
            Shown += async (_, _) => await CheckConnectivityAsync();
        }
    }

    private void BuildLayout()
    {
        Color fore = _darkMode ? DarkFore : SystemColors.ControlText;
        Color back = _darkMode ? DarkBack : SystemColors.Control;
        Color border = _darkMode ? Color.FromArgb(60, 60, 66) : SystemColors.ControlDark;

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5,
            Padding = new Padding(28, 24, 28, 20), Margin = Padding.Empty, BackColor = back,
        };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));

        root.Controls.Add(new Label
        {
            Text = "Aurorix", Name = "SplashTitle",
            Font = new Font("Segoe UI", 20, FontStyle.Bold),
            ForeColor = fore, AutoSize = true, Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft, Margin = Padding.Empty,
        }, 0, 0);

        root.Controls.Add(new Label
        {
            Text = "Cover Art, Backgrounds, Icons, Banners, and Screenshots - All In One Place.",
            Font = new Font("Segoe UI", 9), ForeColor = fore, AutoSize = true,
            MaximumSize = new Size(460, 0), Dock = DockStyle.Fill,
            Margin = new Padding(2, 3, 2, 0),
        }, 0, 1);

        var statusHost = new Panel { Dock = DockStyle.Fill, BackColor = back, Margin = Padding.Empty };
        _statusLabel.Name = "SplashStatus";
        _statusLabel.Text = "Checking network connectivity...";
        _statusLabel.ForeColor = fore;
        _statusLabel.AutoSize = true;
        _statusLabel.Location = new Point(2, 8);
        statusHost.Controls.Add(_statusLabel);
        root.Controls.Add(statusHost, 0, 2);

        _progressBar.Name = "SplashProgress";
        _progressBar.DarkMode = _darkMode;
        _progressBar.Style = ProgressBarStyle.Marquee;
        _progressBar.MarqueeAnimationSpeed = 30;
        _progressBar.Dock = DockStyle.Fill;
        _progressBar.Margin = new Padding(0, 2, 0, 2);
        root.Controls.Add(_progressBar, 0, 3);

        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false, AutoSize = false, BackColor = back,
            Margin = Padding.Empty, Padding = Padding.Empty,
        };

        foreach (Button button in new[] { _retryButton, _continueButton, _exitButton })
        {
            button.AutoSize = false;
            button.Size = new Size(86, 30);
            button.Margin = new Padding(5, 6, 0, 0);
            button.FlatStyle = FlatStyle.Flat;
            button.FlatAppearance.BorderSize = 1;
            button.FlatAppearance.BorderColor = border;
            button.BackColor = _darkMode ? Color.FromArgb(28, 28, 32) : SystemColors.Control;
            button.ForeColor = fore;
        }

        _retryButton.Name = "SplashRetry";
        _retryButton.Text = "Retry";
        _retryButton.Visible = false;
        _retryButton.Click += async (_, _) => await CheckConnectivityAsync();

        _continueButton.Name = "SplashContinue";
        _continueButton.Text = "Continue";
        _continueButton.Enabled = false;
        _continueButton.Click += (_, _) => { Continue = true; Close(); };

        _exitButton.Name = "SplashExit";
        _exitButton.Text = "Exit";
        _exitButton.Click += (_, _) => { Continue = false; Close(); };

        buttons.Controls.Add(_exitButton);
        buttons.Controls.Add(_continueButton);
        buttons.Controls.Add(_retryButton);
        root.Controls.Add(buttons, 0, 4);
        Controls.Add(root);
    }

    private async Task CheckConnectivityAsync()
    {
        Color fore = _darkMode ? DarkFore : Color.Black;

        _retryButton.Visible = false;
        _continueButton.Enabled = false;
        _progressBar.Style = ProgressBarStyle.Marquee;
        _statusLabel.Text = "Checking network connectivity...";
        _statusLabel.ForeColor = fore;

        bool online = await IsInternetAvailableAsync();
        if (IsDisposed || Disposing || !IsHandleCreated) return;

        _progressBar.Style = ProgressBarStyle.Continuous;
        _progressBar.Value = 100;

        _statusLabel.Text = online
            ? "Connected. Online Asset search will work."
            : "Couldn't reach the internet. Online Asset search will not.";
        _statusLabel.ForeColor = fore;
        _retryButton.Visible = !online;

        _continueButton.Enabled = true;
        _continueButton.Focus();
    }

    private static async Task<bool> IsInternetAvailableAsync()
    {
        // Try a few well-known, high-uptime endpoints rather than relying on just one -
        // a single domain can be blocked by a firewall/DNS filter, or briefly slow, even
        // when the connection itself is fine.
        string[] testUrls =
        {
            "https://www.msftconnecttest.com/connecttest.txt",
            "https://www.gstatic.com/generate_204",
            "https://www.cloudflare.com",
        };

        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(6) };

        foreach (string url in testUrls)
        {
            try
            {
                using var response = await http.GetAsync(url);
                if (response.IsSuccessStatusCode || (int)response.StatusCode == 204)
                    return true;
            }
            catch
            {
                // try the next one
            }
        }

        return false;
    }

    /// <summary>
    /// The stock WinForms ProgressBar wraps the native Win32 common control and always paints
    /// itself using whatever the current OS theme says - there's no supported way to recolor it
    /// to the green gradient look older Windows versions (XP/7) used. This is a small, fully
    /// self-drawn stand-in (inherits Control, not ProgressBar) that paints that look directly
    /// with GDI+, so it looks the same regardless of OS/theme. It only implements the handful
    /// of members SplashForm actually uses (Style, Value, MarqueeAnimationSpeed).
    /// </summary>
    private sealed class LegacyGreenProgressBar : Control
    {
        private readonly System.Windows.Forms.Timer _marqueeTimer = new() { Interval = 30 };
        private int _marqueeOffset;
        private int _value;
        private ProgressBarStyle _style = ProgressBarStyle.Blocks;

        public LegacyGreenProgressBar()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                      ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Height = 23;
            _marqueeTimer.Tick += (_, _) =>
            {
                _marqueeOffset += 4;
                if (_marqueeOffset > Width) _marqueeOffset = -40;
                Invalidate();
            };
        }

        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public int Minimum { get; set; } = 0;
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public int Maximum { get; set; } = 100;

        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public int Value
        {
            get => _value;
            set { _value = Math.Clamp(value, Minimum, Maximum); Invalidate(); }
        }

        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public ProgressBarStyle Style
        {
            get => _style;
            set
            {
                _style = value;
                if (_style == ProgressBarStyle.Marquee) _marqueeTimer.Start();
                else _marqueeTimer.Stop();
                Invalidate();
            }
        }

        // Kept only so existing call sites that set this on a normal ProgressBar still compile -
        // this control always animates the marquee at a fixed, smooth interval instead.
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public int MarqueeAnimationSpeed { get; set; }

        /// <summary>When true, paints the empty track dark instead of white - the green fill
        /// itself reads fine on either background, but the track needs to match the form.</summary>
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public bool DarkMode { get; set; }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            var rect = ClientRectangle;

            Color trackBack = DarkMode ? Color.FromArgb(26, 26, 30) : Color.White;
            Color trackBorder = DarkMode ? Color.FromArgb(60, 60, 66) : Color.Silver;

            using (var background = new SolidBrush(trackBack))
                g.FillRectangle(background, rect);
            using (var border = new Pen(trackBorder))
                g.DrawRectangle(border, 0, 0, rect.Width - 1, rect.Height - 1);

            Rectangle fillRect;
            if (_style == ProgressBarStyle.Marquee)
            {
                int blockWidth = Math.Max(30, rect.Width / 6);
                var raw = new Rectangle(_marqueeOffset, 2, blockWidth, rect.Height - 4);
                fillRect = Rectangle.Intersect(raw, new Rectangle(2, 2, rect.Width - 4, rect.Height - 4));
            }
            else
            {
                double pct = Maximum > Minimum ? (double)(_value - Minimum) / (Maximum - Minimum) : 0;
                int fillWidth = (int)((rect.Width - 4) * pct);
                fillRect = new Rectangle(2, 2, Math.Max(0, fillWidth), rect.Height - 4);
            }

            if (fillRect.Width > 0 && fillRect.Height > 0)
            {
                // Light-to-dark green vertical gradient plus a glossy highlight near the top -
                // the classic look progress bars had on older Windows versions (XP/7), before
                // flat solid-color bars became the default.
                using var gradient = new LinearGradientBrush(
                    fillRect, Color.FromArgb(190, 235, 150), Color.FromArgb(40, 140, 40), LinearGradientMode.Vertical);
                g.FillRectangle(gradient, fillRect);

                var highlight = new Rectangle(fillRect.X, fillRect.Y, fillRect.Width, Math.Max(1, fillRect.Height / 3));
                using var highlightBrush = new SolidBrush(Color.FromArgb(110, Color.White));
                g.FillRectangle(highlightBrush, highlight);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _marqueeTimer.Dispose();
            base.Dispose(disposing);
        }
    }
}
