using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;

namespace Aurorix.Forms;

/// <summary>Displays project and dependency credits without inventing contributor attribution.</summary>
internal sealed class CreditsForm : Form
{
    private readonly bool _darkMode;

    public CreditsForm(bool darkMode)
    {
        _darkMode = darkMode;
        Text = "About Aurorix";
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96F, 96F);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = false;
        MinimizeBox = false;
        ClientSize = new Size(560, 380);

        Color back = darkMode ? Color.FromArgb(16, 16, 18) : SystemColors.Control;
        Color fore = darkMode ? Color.Gainsboro : SystemColors.ControlText;
        Color inputBack = darkMode ? Color.FromArgb(26, 26, 30) : SystemColors.Window;
        BackColor = back;
        ForeColor = fore;

        string version = typeof(CreditsForm).Assembly.GetName().Version?.ToString(3) ?? "unknown";
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            Padding = new Padding(18),
            BackColor = back,
        };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 58));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));

        var heading = new Label
        {
            Text = $"Aurorix  {version}",
            Name = "AboutHeading",
            Font = new Font("Segoe UI", 16, FontStyle.Bold),
            AutoSize = true,
            ForeColor = fore,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
        };
        layout.Controls.Add(heading, 0, 0);

        var details = new TextBox
        {
            Name = "CreditsDetails",
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Vertical,
            BorderStyle = darkMode ? BorderStyle.FixedSingle : BorderStyle.Fixed3D,
            BackColor = inputBack,
            ForeColor = fore,
            Font = new Font("Segoe UI", 9F),
            Dock = DockStyle.Fill,
            Text =
                "Aurorix is a Windows desktop tool for managing artwork and metadata in the Aurora dashboard.\r\n\r\n" +
                "Project license\r\n" +
                "Aurorix is distributed under the MIT License. See LICENSE in the repository.\r\n\r\n" +
                "Third-party components\r\n" +
                "FluentIcons.WinForms 2.1.348-preview and Microsoft Fluent System Icons\r\n" +
                "SkiaSharp 4.159.0\r\n" +
                "Microsoft.Data.Sqlite 11.0.1\r\n" +
                "The MIT-licensed dependencies are listed in THIRD-PARTY-NOTICES.md.\r\n\r\n" +
                "Artwork and game-data sources\r\n" +
                "XboxUnity, Internet Archive (XboxUnity cover archive), x360db, MobCat Original Xbox game data and artwork, " +
                "and LaunchBox Games Database. Provider availability and per-title coverage can vary.\r\n\r\n" +
                "GitHub toolbar mark\r\n" +
                "The monochrome GitHub link mark is sourced from Simple Icons and is distributed under CC0 1.0. " +
                "It is used only to open the Aurorix repository. GitHub retains its trademarks and brand rights.",
        };
        layout.Controls.Add(details, 0, 1);

        var actions = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            BackColor = back,
            Padding = Padding.Empty,
        };

        var close = new Button
        {
            Name = "CreditsClose",
            Text = "Close",
            Size = new Size(88, 30),
            Margin = new Padding(5, 7, 0, 0),
            DialogResult = DialogResult.OK,
        };
        var notices = new Button
        {
            Name = "CreditsNotices",
            Text = "Third-Party Notices",
            Size = new Size(144, 30),
            Margin = new Padding(5, 7, 0, 0),
        };
        notices.Click += (_, _) => OpenNotices();
        actions.Controls.Add(close);
        actions.Controls.Add(notices);
        layout.Controls.Add(actions, 0, 2);

        Controls.Add(layout);
        AcceptButton = close;
        CancelButton = close;

        foreach (Button button in new[] { close, notices })
        {
            button.UseVisualStyleBackColor = false;
            button.FlatStyle = FlatStyle.Flat;
            button.FlatAppearance.BorderSize = 1;
            button.FlatAppearance.BorderColor = button == notices
                ? AurorixThemeColors.AccentColor
                : darkMode ? Color.FromArgb(60, 60, 66) : Color.FromArgb(194, 199, 205);
            button.FlatAppearance.MouseOverBackColor = darkMode
                ? Color.FromArgb(38, 38, 42)
                : Color.FromArgb(235, 237, 239);
            button.BackColor = inputBack;
            button.ForeColor = fore;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ApplyTitleBarTheme();
    }

    private void ApplyTitleBarTheme()
    {
        if (!IsHandleCreated)
            return;

        int enabled = _darkMode ? 1 : 0;
        const uint immersiveDarkModeWindows11 = 20;
        const uint immersiveDarkModeWindows10 = 19;
        int result = NativeMethods.DwmSetWindowAttribute(Handle, immersiveDarkModeWindows11, ref enabled, sizeof(int));
        if (result < 0)
            _ = NativeMethods.DwmSetWindowAttribute(Handle, immersiveDarkModeWindows10, ref enabled, sizeof(int));
    }

    private static class NativeMethods
    {
        [System.Runtime.InteropServices.DllImport("dwmapi.dll", PreserveSig = true)]
        internal static extern int DwmSetWindowAttribute(
            IntPtr hwnd, uint attribute, ref int attributeValue, int attributeSize);
    }

    private static void OpenNotices()
    {
        const string url = "https://github.com/mamamiagit/Aurorix/blob/main/THIRD-PARTY-NOTICES.md";
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Could not open the notices page.\r\n\r\n{ex.Message}",
                "Open link failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }
}
