using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Security.Cryptography;
using System.Globalization;
using System.Text;
using System.Threading.Tasks;
using System.Runtime.InteropServices;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace CodexUsageWidget
{
    internal sealed class UsageWindow : Form
    {
        // Only switch the running UI once the user saves the dialog.
        private static bool korean;
        private static readonly CultureInfo KoreanCulture = CultureInfo.GetCultureInfo("ko-KR");
        private static string T(string english, string ko) { return korean ? ko : english; }

        private static string WindowLabel(WindowData data)
        {
            return korean ? (data.Label == "WEEKLY" ? "주간" : "5시간") : data.Label;
        }

        private static string PayUnit(PayPeriod period)
        {
            return korean ? new[] { "시간", "일", "월", "년" }[(int)period] : period.ToString().ToLowerInvariant();
        }

        // Table layout: clock + button row, one status line, work bar, tabs, then
        // the provider tables (ALL) or the two large cards (CODEX / CLAUDE).
        // Width fits the Saira Condensed text with small margins; the ALL-view
        // bars keep a fixed length (BarLength).
        private const int CompactWidth = 188;
        private const int CompactHeight = 233;
        // Simple mode was removed from the settings; the saved flag is ignored.
        private bool simpleMode;
        private int WidgetHeight { get { return provider == UsageProvider.All ? AllViewHeight() : CompactHeight; } }

        // Appearance options (settings field 23, one 0/1 per flag, all on by default).
        private bool showCodex = true, showClaude = true;
        private bool showCodexFive = true, showCodexWeek = true, showClaudeFive = true, showClaudeWeek = true;
        private bool showTimeLine = true, showWorkLine = true, showTimeLeft = true, showResetTime = true;

        // Usage alerts (settings field 24): up to two thresholds on remaining %. Each
        // window alerts once per threshold per reset period (keyed by its reset time).
        private readonly bool[] alertOn = { false, false };
        private readonly int[] alertPercent = { 30, 10 };
        private readonly Dictionary<string, long> alertFired = new Dictionary<string, long>();

        private int VisibleRows(bool codexSide)
        {
            if (codexSide) return showCodex ? (showCodexFive ? 1 : 0) + (showCodexWeek ? 1 : 0) : 0;
            return showClaude ? (showClaudeFive ? 1 : 0) + (showClaudeWeek ? 1 : 0) : 0;
        }

        // ALL view: sections stack from CodexSectionTop; each is a title line plus
        // one row per visible window, with a 6 px gap and divider between them.
        private int AllViewHeight()
        {
            int y = CodexSectionTop;
            bool any = false;
            foreach (bool codexSide in new[] { true, false })
            {
                int rows = VisibleRows(codexSide);
                if (rows == 0) continue;
                if (any) y += 6;
                y += 13 + rows * SectionRowPitch;
                any = true;
            }
            return any ? y + 8 : CodexSectionTop;
        }
        private const float BarLength = 74f;
        // Clock glyph slot height (about 1.5x the clock font size in points).
        private const float ClockSlotHeight = 37f;
        // Minimum gap between a usage bar and its right-hand time column (ALL view).
        private const float BarToColumnGap = 6f;
        private float rightColumnWidth = 40f;
        private const int StatusLineTop = 47;
        private const int WorkBarTop = 63;
        // Provider tab row (Codex | Claude) sits between the work bar and the cards.
        private const int TabRowTop = 71;
        private const int TabRowHeight = 13;
        // Single-provider view (CODEX or CLAUDE tab): the original two large cards.
        private const int FiveHourCardTop = 89;
        private const int WeeklyCardTop = 159;
        // ALL view: one table (title line + 5H row + WK row) per provider.
        private const int CodexSectionTop = 89;
        private const int ClaudeSectionTop = 160;
        private const int SectionHeight = 65;
        private const int SectionRowPitch = 26;
        private static readonly Color DefaultBackground = Color.FromArgb(19, 21, 25);
        private static readonly Color DefaultCodex = Color.FromArgb(112, 164, 255);
        private static readonly Color DefaultClaude = Color.FromArgb(232, 140, 100);
        private static Color widgetBackground = DefaultBackground;
        private static Color CodexTabAccent = DefaultCodex, ClaudeTabAccent = DefaultClaude;
        private static Color CodexFiveHourColor { get { return CodexTabAccent; } }
        private static Color ClaudeFiveHourColor { get { return ClaudeTabAccent; } }
        private static Color CodexWeeklyColor { get { return WeeklyTint(CodexTabAccent); } }
        private static Color ClaudeWeeklyColor { get { return WeeklyTint(ClaudeTabAccent); } }

        private static Color WeeklyTint(Color c)
        {
            return Color.FromArgb((875 + 3*c.R + 5)/10, (945 + 3*c.G + 5)/10, (1078 + 3*c.B + 5)/10);
        }

        private static bool IsLight(Color c)
        {
            return 299*c.R + 587*c.G + 114*c.B >= 135000;
        }

        private static Color Neutral(int r, int g, int b)
        {
            if (!IsLight(widgetBackground)) return Color.FromArgb(r, g, b);
            return Color.FromArgb(255-b, 255-g, 255-r);
        }

        private static string Hex(Color c) { return (c.ToArgb() & 0xffffff).ToString("X6"); }

        private static Color ReadColor(string[] values, int index, Color fallback)
        {
            int rgb;
            if (index >= values.Length || values[index].Length != 6 ||
                !int.TryParse(values[index], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out rgb))
                return fallback;
            return Color.FromArgb(255, (rgb >> 16) & 255, (rgb >> 8) & 255, rgb & 255);
        }

        private void ApplyColors(Color background, Color codex, Color claude)
        {
            widgetBackground = background;
            CodexTabAccent = codex;
            ClaudeTabAccent = claude;
            ClearPanels();
            BackColor = background;
            ForeColor = Neutral(255, 255, 255);
            Invalidate();
        }

        private static void SetSwatch(Button button, Color color)
        {
            button.BackColor = color;
            button.ForeColor = IsLight(color) ? Color.Black : Color.White;
            button.Text = "#" + Hex(color);
        }

        private static Button AddSwatch(TabPage page, string label, int y, Color initial)
        {
            page.Controls.Add(new Label { Text = label, AutoSize = true, Location = new Point(16, y + 9) });
            Button button = new Button { AccessibleName = label, Location = new Point(152, y),
                Size = new Size(146, 34), FlatStyle = FlatStyle.Flat, UseVisualStyleBackColor = false };
            button.FlatAppearance.BorderColor = SystemColors.ControlDark;
            SetSwatch(button, initial);
            button.Click += delegate {
                using (ColorDialog picker = new ColorDialog { Color = button.BackColor, FullOpen = true })
                    if (picker.ShowDialog(page.FindForm()) == DialogResult.OK) SetSwatch(button, picker.Color);
            };
            page.Controls.Add(button);
            return button;
        }

        private readonly Timer clockTimer = new Timer();
        private readonly NotifyIcon tray = new NotifyIcon();
        private readonly ToolTip infoTip = new ToolTip();
        private bool infoTipVisible;
        private UsageProvider infoTipTarget;
        private static readonly string widgetFontName = ResolveWidgetFontName();
        // Small text uses the Regular weight of the bundled font (thin Light
        // strokes blur at 5-7.5 pt); clock and large numbers keep Light.
        private static readonly FontFamily smallTextFamily = ResolveSmallTextFamily();
        private const string DefaultTypeface = "Noto Sans";
        private static readonly PrivateFontCollection notoFonts = new PrivateFontCollection();
        private static readonly FontFamily notoFamily = LoadNoto();
        // Bundled default (SIL OFL). Pretendard GOV has Hangul and Latin, so one face
        // serves both the Korean and the English screen. Like Saira Condensed, the
        // clock and large figures use Light and small text uses Regular.
        private const string PretendardTypeface = "Pretendard GOV";
        private static readonly PrivateFontCollection pretendardFonts = new PrivateFontCollection();
        private static FontFamily pretendardFamily, pretendardLightFamily;
        private static readonly bool pretendardLoaded = LoadPretendard();
        private static Font clockFont, statusFont, labelFont, valueFont, smallFont, microFont;
        private static readonly Font buttonFont = WidgetFont(10f, FontStyle.Regular);
        private string typeface = DefaultWidgetTypeface;
        // Settings field 22. Marks a profile that has been moved to Pretendard GOV once;
        // after that the face saved in field 18 is kept, whatever it is.
        private const string FontDefaultMarker = "pretendard-gov";
        private bool fontDefaultApplied;
        private bool fontDefaultMigrated;
        private static string activeTypeface;
        private static float valueColumn = 48f;

        private static FontFamily LoadNoto()
        {
            string file = Path.Combine(Application.StartupPath, "fonts", "NotoSans-Regular.ttf");
            try
            {
                if (File.Exists(file))
                {
                    notoFonts.AddFontFile(file);
                    return notoFonts.Families[0];
                }
                return new FontFamily(DefaultTypeface);
            }
            catch { return null; }
        }

        private static bool LoadPretendard()
        {
            try
            {
                string dir = Path.Combine(Application.StartupPath, "fonts");
                string regular = Path.Combine(dir, "PretendardGOV-Regular.ttf");
                string light = Path.Combine(dir, "PretendardGOV-Light.ttf");
                if (!File.Exists(regular)) return false;
                pretendardFonts.AddFontFile(regular);
                if (File.Exists(light)) pretendardFonts.AddFontFile(light);
                foreach (FontFamily family in pretendardFonts.Families)
                {
                    if (string.Equals(family.Name, "Pretendard GOV", StringComparison.OrdinalIgnoreCase))
                        pretendardFamily = family;
                    else if (string.Equals(family.Name, "Pretendard GOV Light", StringComparison.OrdinalIgnoreCase))
                        pretendardLightFamily = family;
                }
                return pretendardFamily != null;
            }
            catch { return false; }
        }

        // Face for new installs and Restore Defaults. Saved profiles keep their face.
        private static string DefaultWidgetTypeface
        {
            get { return pretendardLoaded ? PretendardTypeface : LegacyTypeface; }
        }

        private static string LegacyTypeface
        {
            get { return smallTextFamily != null ? "Saira Condensed (Light + Regular)" : widgetFontName; }
        }

        private static Font CreateFace(string name, float size, bool small)
        {
            if (name == PretendardTypeface && pretendardFamily != null)
                return new Font(small || pretendardLightFamily == null ? pretendardFamily : pretendardLightFamily,
                    size, FontStyle.Regular, GraphicsUnit.Point);
            if (name == DefaultTypeface && notoFamily != null)
                return new Font(notoFamily, size, FontStyle.Regular, GraphicsUnit.Point);
            if (name == LegacyTypeface)
                return small ? SmallTextFont(size) : WidgetFont(size, FontStyle.Regular);
            return new Font(name, size, FontStyle.Regular, GraphicsUnit.Point);
        }

        private static Font FitFace(Graphics g, string name, float size, string sample, float limit, bool small)
        {
            Font font = CreateFace(name, size, small);
            if (name == LegacyTypeface) return font;
            using (StringFormat fmt = StringFormat.GenericTypographic)
            {
                float width = g.MeasureString(sample, font, PointF.Empty, fmt).Width;
                if (width <= limit) return font;
                font.Dispose();
                return CreateFace(name, size * limit / width, small);
            }
        }

        private void SetTypeface(string name)
        {
            if (name == DefaultTypeface && notoFamily == null) name = "Segoe UI";
            if (name == PretendardTypeface && !pretendardLoaded) name = LegacyTypeface;
            if (name != LegacyTypeface && name != DefaultTypeface && name != PretendardTypeface)
            {
                using (Font test = CreateFace(name, 10f, false))
                    if (!string.Equals(test.Name, name, StringComparison.OrdinalIgnoreCase))
                        name = notoFamily != null ? DefaultTypeface : "Segoe UI";
            }
            if (clockFont != null && activeTypeface == name) { typeface = name; return; }
            Font[] previous = { clockFont, statusFont, labelFont, valueFont, smallFont, microFont };
            activeTypeface = typeface = name;
            // Reserve a little more space for percentages in wider typefaces.
            valueColumn = (name == LegacyTypeface ? 48f : 57f) + (korean ? 6f : 0f);
            using (Bitmap sample = new Bitmap(1, 1))
            using (Graphics g = Graphics.FromImage(sample))
            {
                g.TextRenderingHint = TextRenderingHint.AntiAlias;
                clockFont = FitFace(g, name, 22.5f, "00:00:00", 100f, false);
                // Private Latin fonts may not have Hangul. Keep the selected face for clock and usage figures.
                // Pretendard GOV has Hangul, so it is used for the Korean text as well.
                string textFace = korean && name != PretendardTypeface ? "Malgun Gothic" : name;
                statusFont = FitFace(g, textFace, 7.5f, T("May 30 · 100.00% · 23h 59m left", "12월 30일 · 100.00% · 23시간 59분 남음"), 155f, true);
                labelFont = FitFace(g, textFace, 6.5f, T("WK", "5시간"), korean ? 21f : 15f, true);
                valueFont = FitFace(g, name, 11f, "88.8%", valueColumn - (korean ? 24f : 18f), false);
                smallFont = FitFace(g, textFace, 6f, T("Wed 00:00", "6일 23시간"), 42f, true);
                microFont = FitFace(g, name, 5f, "100%", 21f, true);
            }
            foreach (Font old in previous) if (old != null) old.Dispose();
            ClearPanels();
        }

        private static void ClearPanels()
        {
            foreach (Bitmap image in clockPanelCache.Values) image.Dispose();
            clockPanelCache.Clear();
            glyphSplitCache.Clear();
        }

        private ComboBox AddFontPicker(TabPage page, Button background)
        {
            page.Controls.Add(new Label { Text = T("Font", "글꼴"), Location = new Point(16, 188), AutoSize = true });
            ComboBox picker = new ComboBox { AccessibleName = T("Widget font", "위젯 글꼴"), Location = new Point(71, 184),
                Width = 227, DropDownWidth = 295, DropDownStyle = ComboBoxStyle.DropDownList,
                MaxDropDownItems = 12, IntegralHeight = true };
            if (pretendardLoaded) picker.Items.Add(PretendardTypeface);
            if (notoFamily != null) picker.Items.Add(DefaultTypeface);
            if (!picker.Items.Contains(LegacyTypeface)) picker.Items.Add(LegacyTypeface);
            HashSet<string> names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { LegacyTypeface };
            if (pretendardLoaded) { names.Add(PretendardTypeface); names.Add("Pretendard GOV Light"); }
            if (notoFamily != null) names.Add(DefaultTypeface);
            picker.BeginUpdate();
            using (InstalledFontCollection installed = new InstalledFontCollection())
            {
                foreach (FontFamily family in installed.Families)
                using (family)
                {
                    if (family.Name.StartsWith("@") || !family.IsStyleAvailable(FontStyle.Regular)
                        || !names.Add(family.Name)) continue;
                    picker.Items.Add(family.Name);
                }
            }
            picker.EndUpdate();
            if (!picker.Items.Contains(typeface)) picker.Items.Add(typeface);
            picker.SelectedItem = typeface;
            page.Controls.Add(picker);
            Label preview = new Label { Text = T("12:34:56   75%   Weekly", "12:34:56   75%   주간"), TextAlign = ContentAlignment.MiddleCenter,
                Location = new Point(16, 214), Size = new Size(282, 42), BackColor = background.BackColor,
                ForeColor = background.ForeColor, UseCompatibleTextRendering = true };
            background.BackColorChanged += delegate {
                preview.BackColor = background.BackColor;
                preview.ForeColor = IsLight(preview.BackColor) ? Color.Black : Color.White;
            };
            page.Controls.Add(preview);
            Font previewFont = null;
            EventHandler update = delegate {
                Font old = previewFont;
                previewFont = CreateFace((string)picker.SelectedItem, 12f, false);
                preview.Font = previewFont;
                if (old != null) old.Dispose();
            };
            picker.SelectedIndexChanged += update;
            preview.Disposed += delegate { if (previewFont != null) previewFont.Dispose(); };
            update(null, EventArgs.Empty);
            return picker;
        }

        private static readonly Hashtable clockPanelCache = new Hashtable();
        private bool dragging;
        private Point dragOffset;
        private bool refreshing;
        private bool claudePolling;
        private DateTime claudePollStartedUtc = DateTime.MinValue;
        private DateTime claudePollOkLocal = DateTime.MinValue;
        private string claudePollError;
        // Starts at 1.5x; double-click cycles 1.5x -> 2x -> 1x -> 1.5x.
        private const float DefaultScale = 1.5f;
        private float uiScale = DefaultScale;
        // Monitor DPI / 96. The process is DPI aware, so Windows no longer stretches
        // a 96-DPI bitmap of the widget (which made text look low-resolution); the
        // widget draws at the monitor's real pixel density instead.
        private float dpiScale = SystemDpiScale();
        private float RenderScale { get { return uiScale * dpiScale; } }

        [DllImport("user32.dll")] private static extern bool SetProcessDpiAwarenessContext(IntPtr value);
        [DllImport("user32.dll")] private static extern bool SetProcessDPIAware();
        [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hwnd);
        private const int WM_DPICHANGED = 0x02E0;

        internal static void EnableDpiAwareness()
        {
            // Per-monitor v2 (Windows 10 1703+), else system DPI aware (Vista+).
            try { if (SetProcessDpiAwarenessContext(new IntPtr(-4))) return; }
            catch (EntryPointNotFoundException) { }
            catch (DllNotFoundException) { }
            try { SetProcessDPIAware(); } catch { }
        }

        private static float SystemDpiScale()
        {
            try { using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) return Math.Max(1f, g.DpiX / 96f); }
            catch { return 1f; }
        }

        private float WindowDpiScale()
        {
            try { uint dpi = GetDpiForWindow(Handle); if (dpi > 0) return Math.Max(1f, dpi / 96f); }
            catch (EntryPointNotFoundException) { }
            return dpiScale;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            float scale = WindowDpiScale();
            if (Math.Abs(scale - dpiScale) > 0.01f) { dpiScale = scale; ResizeWidget(false); }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_DPICHANGED)
            {
                int dpi = (int)((long)m.WParam & 0xFFFF);
                if (dpi > 0) dpiScale = Math.Max(1f, dpi / 96f);
                base.WndProc(ref m);
                ResizeWidget(false);
                Invalidate();
                return;
            }
            base.WndProc(ref m);
        }
        private string lastRefreshSlot = "";
        private string status = "Loading usage...";
        private bool hasUsageSnapshot;
        private DateTime fiveHourFlashStartedUtc = DateTime.MinValue;
        private DateTime weeklyFlashStartedUtc = DateTime.MinValue;
        private string currentClockText;
        private string previousClockText;
        private DateTime clockFlipStartedUtc = DateTime.MinValue;
        private string currentProgressText = "";
        private string previousProgressText = "";
        private DateTime progressFlipStartedUtc = DateTime.MinValue;
        private string currentLeaveText = "";
        private string previousLeaveText = "";
        private DateTime leaveFlipStartedUtc = DateTime.MinValue;
        private const double UsageFlashMilliseconds = 15000.0;
        private const double ClockFlipMilliseconds = 450.0;
        
        // New installs: 09:00-18:00 every work day, lunch 12:00-13:00.
        private TimeSpan workStartTime = new TimeSpan(9, 0, 0);
        private double workHours = 9.0;
        private TimeSpan lunchStartTime = new TimeSpan(12, 0, 0);
        private TimeSpan lunchEndTime = new TimeSpan(13, 0, 0);
        private readonly bool[] workDays = CreateDefaultWorkDays();
        private readonly TimeSpan[] starts = new TimeSpan[7], ends = new TimeSpan[7];

        private WindowData fiveHour = new WindowData("5 HOURS", 0, 0, 300);
        private WindowData weekly = new WindowData("WEEKLY", 0, 0, 10080);
        private DateTime codexLastReadLocal = DateTime.MinValue;

        // Claude values come only from the local file written by ClaudeStatusBridge.exe
        // (Claude Code status line). Nothing here calls a model or reads login tokens.
        private UsageProvider provider = UsageProvider.All;
        private ClaudeSnapshot claude = ClaudeSnapshot.Empty();
        private bool hasClaudeSnapshot;
        private DateTime claudeFiveHourFlashStartedUtc = DateTime.MinValue;
        private DateTime claudeWeeklyFlashStartedUtc = DateTime.MinValue;
        private RectangleF allTabRect = RectangleF.Empty;
        private RectangleF codexTabRect = RectangleF.Empty;
        private Rectangle codexSectionRect = Rectangle.Empty;
        private Rectangle claudeSectionRect = Rectangle.Empty;
        private RectangleF claudeTabRect = RectangleF.Empty;

        // App icon: app.ico beside the exe (each size drawn for that size), else the icon
        // Build.ps1 embedded in the exe, else the Windows default.
        private static Icon LoadAppIcon(Size size)
        {
            try
            {
                string file = Path.Combine(Application.StartupPath, "app.ico");
                if (File.Exists(file)) return new Icon(file, size);
                Icon embedded = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
                if (embedded != null) return embedded;
            }
            catch (Exception) { }
            return SystemIcons.Application;
        }

        private static ToolStripItem AddMenuItem(ContextMenuStrip menu, string english, string ko, EventHandler click)
        {
            ToolStripItem item = menu.Items.Add(T(english, ko), null, click);
            menu.Opening += delegate { item.Text = T(english, ko); };
            return item;
        }

        internal UsageWindow()
        {
            ClientSize = new Size(
                (int)Math.Round(CompactWidth * RenderScale),
                (int)Math.Round(CompactHeight * RenderScale));
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            BackColor = widgetBackground;
            ForeColor = Color.White;
            TopMost = true;
            ShowInTaskbar = false;
            DoubleBuffered = true;
            Opacity = 0.96;
            Font = WidgetFont(9f, FontStyle.Regular);
            LoadSchedule(new string[0]);
            Point savedLocation = LoadLocation();
            ClientSize = new Size((int)Math.Round(CompactWidth * RenderScale), (int)Math.Round(WidgetHeight * RenderScale));
            Location = savedLocation;
            Text = T("Codex Usage", "Codex 사용량");
            RefreshLedger(DateTime.Now);
            SetTypeface(typeface);
            // Record the one-time move to Pretendard GOV right away, so it is not repeated.
            if (fontDefaultMigrated) SaveLocation();

            currentClockText = DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
            previousClockText = currentClockText;

            clockTimer.Interval = 40;
            clockTimer.Tick += delegate
            {
                DateTime now = DateTime.Now;
                RefreshLedger(now);
                string nextClockText = now.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
                if (nextClockText != currentClockText)
                {
                    previousClockText = currentClockText;
                    currentClockText = nextClockText;
                    clockFlipStartedUtc = DateTime.UtcNow;
                }
                string refreshSlot = GetRefreshSlot(now);
                if (refreshSlot != lastRefreshSlot && !refreshing)
                {
                    lastRefreshSlot = refreshSlot;
                    RefreshClaude();
                    RefreshUsage();
                    // Codex: every :00/:20/:40. Claude: only the :00 slot of each minute.
                    if (now.Second < 20) StartClaudePoll(false);
                }
                // Invalidate uses physical pixels, while painting uses logical
                // coordinates scaled by uiScale. Clear the full scaled header
                // so old clock glyphs are not left behind in enlarged mode.
                // The header ends above the provider tab row, which is only
                // repainted together with the cards.
                int headerHeight = (int)Math.Ceiling(TabRowTop * RenderScale);
                Invalidate(new Rectangle(0, 0, Width, headerHeight));
                if (AnyVisibleFlashActive())
                    Invalidate();
            };

            MouseDown += OnMouseDown;
            MouseMove += OnMouseMove;
            MouseUp += OnMouseUp;
            MouseClick += OnMouseClick;
            MouseDoubleClick += OnMouseDoubleClick;
            MouseLeave += delegate { HideInfoTip(); };
            Paint += OnPaintWidget;
            FormClosing += OnFormClosing;

            ContextMenuStrip menu = new ContextMenuStrip();
            AddMenuItem(menu, "Refresh Now", "지금 새로고침", delegate { RefreshClaude(); RefreshUsage(); StartClaudePoll(true); });
            AddMenuItem(menu, "Show Codex + Claude", "Codex와 Claude 모두 보기", delegate { SelectProvider(UsageProvider.All); });
            ToolStripItem codexMenu = AddMenuItem(menu, "Show Codex", "Codex 보기", delegate { SelectProvider(UsageProvider.Codex); });
            ToolStripItem claudeMenu = AddMenuItem(menu, "Show Claude", "Claude 보기", delegate { SelectProvider(UsageProvider.Claude); });
            menu.Opening += delegate { codexMenu.Visible = showCodex; claudeMenu.Visible = showClaude; };
            AddMenuItem(menu, "Configure", "설정", delegate { ShowSettingsForm(); });
            AddMenuItem(menu, "Show/Hide Widget", "위젯 표시/숨기기", delegate { ToggleVisible(); });
            menu.Items.Add(new ToolStripSeparator());
            AddMenuItem(menu, "Exit", "종료", delegate { Close(); });
            tray.Icon = LoadAppIcon(SystemInformation.SmallIconSize);
            Icon = LoadAppIcon(SystemInformation.IconSize);
            tray.Text = Text;
            tray.ContextMenuStrip = menu;
            ContextMenuStrip = menu;
            tray.Visible = true;
            tray.DoubleClick += delegate { ToggleVisible(); };

            Shown += delegate
            {
                ApplyRoundedRegion();
                clockTimer.Start();
                lastRefreshSlot = GetRefreshSlot(DateTime.Now);
                RefreshClaude();
                RefreshUsage();
                StartClaudePoll(true);
            };
        }

        // Claude limits via a tiny headless Claude Code request. The clock timer
        // calls this in the :00 slot of each minute; force = manual refresh /
        // startup. Never two at once, and never twice within the same ~minute.
        private void StartClaudePoll(bool force)
        {
            if (claudePolling) return;
            DateTime nowUtc = DateTime.UtcNow;
            if (!force && nowUtc - claudePollStartedUtc < TimeSpan.FromSeconds(10)) return;
            claudePolling = true;
            claudePollStartedUtc = nowUtc;
            Task.Run(delegate { return ClaudePoller.Poll(); }).ContinueWith(task =>
            {
                if (IsDisposed) return;
                try
                {
                    BeginInvoke((Action)delegate
                    {
                        claudePolling = false;
                        claudePollError = task.IsFaulted
                            ? (task.Exception.GetBaseException().Message ?? "poll failed")
                            : task.Result;
                        if (claudePollError == null) claudePollOkLocal = DateTime.Now;
                        RefreshClaude();
                    });
                }
                catch (InvalidOperationException) { }
            });
        }

        internal void SelectProvider(UsageProvider next)
        {
            if (next != UsageProvider.Codex) RefreshClaude();
            if (provider == next) return;
            provider = next;
            ResizeWidget(false);
            HideInfoTip();
            SaveLocation();
            Invalidate();
        }

        private WindowData ActiveFiveHour() { return provider == UsageProvider.Claude ? claude.FiveHour : fiveHour; }
        private WindowData ActiveWeekly() { return provider == UsageProvider.Claude ? claude.Weekly : weekly; }
        private DateTime ActiveFiveHourFlash() { return provider == UsageProvider.Claude ? claudeFiveHourFlashStartedUtc : fiveHourFlashStartedUtc; }
        private DateTime ActiveWeeklyFlash() { return provider == UsageProvider.Claude ? claudeWeeklyFlashStartedUtc : weeklyFlashStartedUtc; }

        private bool AnyVisibleFlashActive()
        {
            bool codexShown = provider != UsageProvider.Claude;
            bool claudeShown = provider != UsageProvider.Codex;
            return (codexShown && (IsUsageFlashActive(fiveHourFlashStartedUtc) || IsUsageFlashActive(weeklyFlashStartedUtc)))
                || (claudeShown && (IsUsageFlashActive(claudeFiveHourFlashStartedUtc) || IsUsageFlashActive(claudeWeeklyFlashStartedUtc)));
        }

        // Re-reads the bridge file. This is the widget's own read time; the time
        // Claude Code actually delivered each value is stored inside the file.
        internal void RefreshClaude()
        {
            ClaudeSnapshot next = ClaudeUsageReader.Read();
            if (next.Error != null && next.FileFound && hasClaudeSnapshot)
            {
                // Transient read failure (e.g. the bridge is replacing the file):
                // keep the last good values, remember the failed attempt.
                claude.Error = next.Error;
                claude.ReadAtLocal = next.ReadAtLocal;
                UpdateTrayText();
                Invalidate();
                return;
            }

            DateTime nowLocal = DateTime.Now;
            if (hasClaudeSnapshot)
            {
                DateTime nowUtc = DateTime.UtcNow;
                if (IsDrop(claude.FiveHour, next.FiveHour, nowLocal)) claudeFiveHourFlashStartedUtc = nowUtc;
                if (IsDrop(claude.Weekly, next.Weekly, nowLocal)) claudeWeeklyFlashStartedUtc = nowUtc;
            }
            claude = next;
            hasClaudeSnapshot = true;
            UpdateTrayText();
            Invalidate();
        }

        private static bool IsDrop(WindowData previous, WindowData next, DateTime now)
        {
            return previous.IsUsable(now) && next.IsUsable(now)
                && next.RemainingExact < previous.RemainingExact - 0.0001;
        }

        private void UpdateTrayText()
        {
            DateTime now = DateTime.Now;
            string codexPart = status.StartsWith("Connection failed")
                ? T("Codex offline", "Codex 연결 끊김")
                : string.Format(T("Codex 5H {0}% W {1}%", "Codex 5시간 {0}% 주간 {1}%"), fiveHour.Remaining, weekly.Remaining);
            string claudePart = string.Format(T("Claude 5H {0} W {1}", "Claude 5시간 {0} 주간 {1}"),
                claude.FiveHour.FormatRemaining(now), claude.Weekly.FormatRemaining(now));
            string text = codexPart + " | " + claudePart + T(" left", " 남음");
            // NotifyIcon.Text throws above 63 characters on .NET Framework.
            tray.Text = text.Length > 63 ? text.Substring(0, 63) : text;
            CheckAlerts();
        }

        // Windows notification when a visible provider's remaining usage reaches a set
        // alert %. Once per window and threshold per reset period; when two windows (or
        // two thresholds) trip together they share one notification.
        private void CheckAlerts()
        {
            if (!alertOn[0] && !alertOn[1]) return;
            DateTime now = DateTime.Now;
            List<string> lines = new List<string>();
            if (showCodex)
            {
                CheckAlert(now, "codex5", T("Codex 5H", "Codex 5시간"), fiveHour, lines);
                CheckAlert(now, "codexwk", T("Codex weekly", "Codex 주간"), weekly, lines);
            }
            if (showClaude)
            {
                CheckAlert(now, "claude5", T("Claude 5H", "Claude 5시간"), claude.FiveHour, lines);
                CheckAlert(now, "claudewk", T("Claude weekly", "Claude 주간"), claude.Weekly, lines);
            }
            if (lines.Count == 0) return;
            try { tray.ShowBalloonTip(10000, T("Usage alert", "사용량 알림"), string.Join("\n", lines.ToArray()), ToolTipIcon.Warning); }
            catch (Exception) { }
        }

        private void CheckAlert(DateTime now, string key, string name, WindowData data, List<string> lines)
        {
            if (!data.IsUsable(now) || data.IsStale(now)) return;
            int reached = -1;
            for (int i = 0; i < alertOn.Length; i++)
            {
                if (!alertOn[i] || data.RemainingExact > alertPercent[i]) continue;
                string slot = key + ":" + i.ToString(CultureInfo.InvariantCulture);
                long fired;
                if (alertFired.TryGetValue(slot, out fired) && fired == data.ResetsAt) continue;
                alertFired[slot] = data.ResetsAt;
                if (reached < 0 || alertPercent[i] < alertPercent[reached]) reached = i;
            }
            if (reached < 0) return;
            lines.Add(string.Format(CultureInfo.InvariantCulture, T("{0}: {1} left (alert at {2}%)", "{0}: {1} 남음 (알림 기준 {2}%)"),
                name, data.FormatRemaining(now), alertPercent[reached]));
        }

        private static string GetRefreshSlot(DateTime time)
        {
            return time.ToString("yyyyMMddHHmm", CultureInfo.InvariantCulture)
                + ":" + (time.Second / 20).ToString(CultureInfo.InvariantCulture);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            ApplyRoundedRegion();
        }

        private void ApplyRoundedRegion()
        {
            using (GraphicsPath path = RoundedRect(new Rectangle(0, 0, Width, Height), (int)Math.Round(12 * dpiScale)))
                Region = new Region(path);
        }

        private void RefreshUsage()
        {
            if (refreshing) return;
            refreshing = true;
            status = "Updating...";
            Invalidate();

            Task.Run(delegate { return CodexClient.ReadLimits(); }).ContinueWith(task =>
            {
                if (IsDisposed) return;
                BeginInvoke((Action)delegate
                {
                    refreshing = false;
                    if (task.IsFaulted)
                    {
                        status = "Connection failed";
                    }
                    else
                    {
                        ApplySnapshot(task.Result);
                        status = "Updated just now";
                        codexLastReadLocal = DateTime.Now;
                    }
                    UpdateTrayText();
                    Invalidate();
                });
            });
        }

        private void ApplySnapshot(UsageSnapshot snapshot)
        {
            if (hasUsageSnapshot)
            {
                DateTime now = DateTime.UtcNow;
                if (snapshot.FiveHour.Remaining < fiveHour.Remaining) fiveHourFlashStartedUtc = now;
                if (snapshot.Weekly.Remaining < weekly.Remaining) weeklyFlashStartedUtc = now;
            }
            fiveHour = snapshot.FiveHour;
            weekly = snapshot.Weekly;
            hasUsageSnapshot = true;
        }

        private void OnPaintWidget(object sender, PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = MainTextHint;
            g.ScaleTransform(RenderScale, RenderScale);

            DateTime now = DateTime.Now;
            if (simpleMode) { DrawSimpleWidget(g, now); return; }
            DrawFlapClock(g, 12, 8);
            
            DateTime todayStart = now.Date + starts[(int)now.DayOfWeek];
            DateTime todayEnd = now.Date + ends[(int)now.DayOfWeek];

            bool isWorkDay = workDays[(int)now.DayOfWeek];

            double progress = 0;
            if (!isWorkDay || now < todayStart) progress = 0;
            else if (now >= todayEnd) progress = 1;
            else progress = (now - todayStart).TotalSeconds / (todayEnd - todayStart).TotalSeconds;

            string progressText = string.Format(CultureInfo.InvariantCulture, "{0:0.00}%", progress * 100);
            string leaveText = "";
            if (progress > 0 && progress < 1)
            {
                TimeSpan timeLeft = todayEnd - now;
                leaveText = timeLeft.TotalHours >= 1 
                    ? string.Format(T("{0}h {1}m", "{0}시간 {1}분"), (int)timeLeft.TotalHours, timeLeft.Minutes)
                    : string.Format(T("{0}m", "{0}분"), (int)timeLeft.TotalMinutes);
            }

            UpdateFlapText(progressText, ref currentProgressText, ref previousProgressText, ref progressFlipStartedUtc);
            UpdateFlapText(leaveText, ref currentLeaveText, ref previousLeaveText, ref leaveFlipStartedUtc);
            DrawHeaderStatus(g, now, progressText, leaveText);


            DrawButton(g, ButtonRect(0), "\u00D7");
            DrawButton(g, ButtonRect(1), "\u21BB");
            DrawButton(g, ButtonRect(2), "\u23F1");

            int cardWidth = CompactWidth - 24;
            if (provider == UsageProvider.All)
            {
                // Both providers at once: one compact section each. Every bar uses
                // the same colour as its reset marker on the work-day bar.
                // Only the rows chosen in Appearance are drawn, and only their reset
                // markers go on the work-day bar.
                List<MarkerSpec> markers = new List<MarkerSpec>();
                List<WindowData> rows = new List<WindowData>();
                if (showCodex && showCodexFive) { markers.Add(new MarkerSpec(fiveHour, CodexFiveHourColor)); rows.Add(fiveHour); }
                if (showCodex && showCodexWeek) { markers.Add(new MarkerSpec(weekly, CodexWeeklyColor)); rows.Add(weekly); }
                if (showClaude && showClaudeFive) { markers.Add(new MarkerSpec(claude.FiveHour, ClaudeFiveHourColor)); rows.Add(claude.FiveHour); }
                if (showClaude && showClaudeWeek) { markers.Add(new MarkerSpec(claude.Weekly, ClaudeWeeklyColor)); rows.Add(claude.Weekly); }
                DrawWorkProgressBar(g, progress, todayStart, todayEnd, isWorkDay, markers.ToArray());
                DrawProviderTabs(g, now);
                rightColumnWidth = MeasureRightColumn(g, now, rows.ToArray());
                codexSectionRect = claudeSectionRect = Rectangle.Empty;
                int sectionTop = CodexSectionTop;
                int codexRows = VisibleRows(true), claudeRows = VisibleRows(false);
                if (codexRows > 0)
                {
                    codexSectionRect = new Rectangle(12, sectionTop, cardWidth, 13 + codexRows * SectionRowPitch);
                    DrawProviderSection(g, now, codexSectionRect, "CODEX", CodexTabAccent, CodexTabStatus(),
                        fiveHour, weekly, CodexFiveHourColor, CodexWeeklyColor, fiveHourFlashStartedUtc, weeklyFlashStartedUtc,
                        showCodexFive, showCodexWeek);
                    sectionTop = codexSectionRect.Bottom + 6;
                }
                if (claudeRows > 0)
                {
                    if (codexRows > 0)
                        using (Pen divider = new Pen(Neutral(44, 48, 56), 1f))
                            g.DrawLine(divider, 12, sectionTop - 4, CompactWidth - 12, sectionTop - 4);
                    claudeSectionRect = new Rectangle(12, sectionTop, cardWidth, 13 + claudeRows * SectionRowPitch);
                    DrawProviderSection(g, now, claudeSectionRect, "CLAUDE", ClaudeTabAccent, ClaudeTabStatus(now),
                        claude.FiveHour, claude.Weekly, ClaudeFiveHourColor, ClaudeWeeklyColor, claudeFiveHourFlashStartedUtc, claudeWeeklyFlashStartedUtc,
                        showClaudeFive, showClaudeWeek);
                }
                return;
            }

            codexSectionRect = Rectangle.Empty;
            claudeSectionRect = Rectangle.Empty;
            WindowData activeFiveHour = ActiveFiveHour();
            WindowData activeWeekly = ActiveWeekly();
            Color fiveHourColor = provider == UsageProvider.Claude ? ClaudeFiveHourColor : CodexFiveHourColor;
            Color weeklyColor = provider == UsageProvider.Claude ? ClaudeWeeklyColor : CodexWeeklyColor;
            DrawWorkProgressBar(g, progress, todayStart, todayEnd, isWorkDay,
                new MarkerSpec(activeFiveHour, fiveHourColor), new MarkerSpec(activeWeekly, weeklyColor));
            DrawProviderTabs(g, now);

            double? fiveHourWorkPace = GetFiveHourWorkRatio(now, activeFiveHour);
            double? weeklyWorkRatio = GetScheduledWorkRatioUntilReset(now, activeWeekly);
            DrawUsageCard(g, new Rectangle(12, FiveHourCardTop, cardWidth, 62), activeFiveHour, fiveHourColor, ActiveFiveHourFlash(), fiveHourWorkPace);
            DrawUsageCard(g, new Rectangle(12, WeeklyCardTop, cardWidth, 62), activeWeekly, weeklyColor, ActiveWeeklyFlash(), weeklyWorkRatio);
        }

        // The tray and right-click menu remain available in the compact view.
        private void DrawSimpleWidget(Graphics g, DateTime now)
        {
            if (provider != UsageProvider.Claude)
                DrawSimpleProvider(g, now, 7, "CODEX", CodexTabAccent, fiveHour, weekly,
                    CodexFiveHourColor, CodexWeeklyColor, fiveHourFlashStartedUtc, weeklyFlashStartedUtc);
            if (provider != UsageProvider.Codex)
                DrawSimpleProvider(g, now, provider == UsageProvider.All ? 59 : 7, "CLAUDE", ClaudeTabAccent,
                    claude.FiveHour, claude.Weekly, ClaudeFiveHourColor, ClaudeWeeklyColor,
                    claudeFiveHourFlashStartedUtc, claudeWeeklyFlashStartedUtc);
        }

        private void DrawSimpleProvider(Graphics g, DateTime now, int y, string name, Color titleColor,
            WindowData five, WindowData week, Color fiveColor, Color weekColor, DateTime fiveFlash, DateTime weekFlash)
        {
            using (Brush brush = new SolidBrush(titleColor))
                g.DrawString(name, labelFont, brush, 10, y);
            DrawSimpleRow(g, now, y+13, T("5H", "5시간"), five, fiveColor, fiveFlash);
            DrawSimpleRow(g, now, y+31, T("WK", "주간"), week, weekColor, weekFlash);
        }

        private void DrawSimpleRow(Graphics g, DateTime now, int y, string label, WindowData data,
            Color accent, DateTime flashStartedUtc)
        {
            bool usable = data.IsUsable(now);
            bool stale = data.IsStale(now);
            if (stale) accent = DimForStale(accent);
            using (StringFormat fmt = (StringFormat)StringFormat.GenericTypographic.Clone())
            using (Brush muted = new SolidBrush(Neutral(169,174,183)))
            {
                fmt.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces;
                g.DrawString(label, labelFont, muted, 10, y+3, fmt);
                string amount = data.FormatRemaining(now);
                float right = 77f;
                float width = g.MeasureString(amount, valueFont, PointF.Empty, fmt).Width;
                Color value = !usable ? Neutral(150,156,166) : stale ? StaleValueColor : GetUsageValueColor(flashStartedUtc);
                using (Brush brush = new SolidBrush(value))
                    g.DrawString(amount, valueFont, brush, right-width, y-1, fmt);
                Rectangle bar = new Rectangle(83,y+5,94,4);
                using (GraphicsPath track = RoundedRect(bar,2))
                using (Brush brush = new SolidBrush(Neutral(51,55,63)))
                    g.FillPath(brush,track);
                int fill = usable ? Math.Max(0, Math.Min(bar.Width, (int)(bar.Width*data.RemainingExact/100.0))) : 0;
                if (fill > 0)
                    using (GraphicsPath path = RoundedRect(new Rectangle(bar.X,bar.Y,fill,bar.Height),2))
                    using (Brush brush = new SolidBrush(accent)) g.FillPath(brush,path);
            }
        }

        // ALL view table for one provider: title line, then one row per window.
        // Columns: label | remaining % (right-aligned) | bar | time left / reset.
        private void DrawProviderSection(Graphics g, DateTime now, Rectangle rect, string title, Color accent, string info,
            WindowData five, WindowData week, Color fiveColor, Color weekColor, DateTime fiveFlash, DateTime weekFlash,
            bool showFive, bool showWeek)
        {
            using (StringFormat format = (StringFormat)StringFormat.GenericTypographic.Clone())
            {
                format.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces;
                using (Brush dot = new SolidBrush(accent))
                    g.FillEllipse(dot, rect.X + 1, rect.Y + 3.5f, 4, 4);
                using (Brush titleBrush = new SolidBrush(Neutral(214, 218, 225)))
                    g.DrawString(title, labelFont, titleBrush, rect.X + 8, rect.Y + 1, format);
                float infoAvailable = rect.Right - (rect.X + 8 + g.MeasureString(title, labelFont, PointF.Empty, format).Width + 6);
                while (info.Length > 0 && g.MeasureString(info, smallFont, PointF.Empty, format).Width > infoAvailable)
                    info = ShortenStatus(info);
                if (info.Length > 0)
                {
                    SizeF size = g.MeasureString(info, smallFont, PointF.Empty, format);
                    bool staleInfo = five.IsStale(now) || week.IsStale(now);
                    using (Brush muted = new SolidBrush(staleInfo ? StaleInfoColor : Neutral(125, 131, 141)))
                        g.DrawString(info, smallFont, muted, rect.Right - size.Width, rect.Y + 2, format);
                }
            }

            int rowY = rect.Y + 13;
            if (showFive)
            {
                DrawCompactRow(g, now, rect, rowY, T("5H", "5시간"), five, fiveColor, fiveFlash, GetFiveHourWorkRatio(now, five));
                rowY += SectionRowPitch;
            }
            if (showWeek)
                DrawCompactRow(g, now, rect, rowY, T("WK", "주간"), week, weekColor, weekFlash, GetScheduledWorkRatioUntilReset(now, week));
        }

        private void DrawCompactRow(Graphics g, DateTime now, Rectangle section, int y, string label, WindowData data,
            Color accent, DateTime flashStartedUtc, double? workPaceFraction)
        {
            bool usable = data.IsUsable(now);
            bool stale = data.IsStale(now);
            if (stale) accent = DimForStale(accent);
            Color muted = Neutral(125, 131, 141);
            using (StringFormat format = (StringFormat)StringFormat.GenericTypographic.Clone())
            {
                format.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces;
                using (Brush labelBrush = new SolidBrush(Neutral(169, 174, 183)))
                    g.DrawString(label, labelFont, labelBrush, section.X, y + 4, format);
                // Right-aligned so the % signs of both rows line up in one column.
                float valueRight = section.X + valueColumn;
                string remainingText = data.FormatRemaining(now);
                float remainingW = g.MeasureString(remainingText, valueFont, PointF.Empty, format).Width;
                Color valueColor = !usable ? Neutral(150, 156, 166) : stale ? StaleValueColor : GetUsageValueColor(flashStartedUtc);
                using (Brush value = new SolidBrush(valueColor))
                    g.DrawString(remainingText, valueFont, value, valueRight - remainingW, y, format);

                // Right column: time left on top, reset time under it.
                float columnRight = section.Right;
                string top;
                string bottom;
                VisibleRightTexts(data, now, out top, out bottom);
                using (Brush brush = new SolidBrush(muted))
                {
                    float topWidth = MeasureUnitText(g, top, smallFont, format);
                    // A single line sits in the middle of the row.
                    if (top.Length > 0) DrawUnitText(g, top, smallFont, brush, columnRight - topWidth, bottom.Length > 0 ? y + 1 : y + 5, format);
                    if (bottom.Length > 0)
                    {
                        float bottomWidth = MeasureUnitText(g, bottom, smallFont, format);
                        DrawUnitText(g, bottom, smallFont, brush, columnRight - bottomWidth, y + 10, format);
                    }
                }

                // Bar between the value and the right column; it ends a small gap
                // before the widest right-column text of all four rows.
                float barLeft = valueRight + 6;
                float barRight = Math.Min(barLeft + BarLength, section.Right - rightColumnWidth - BarToColumnGap);
                Rectangle bar = new Rectangle((int)barLeft, y + 7, (int)(barRight - barLeft), 4);
                using (GraphicsPath path = RoundedRect(bar, 2))
                using (Brush track = new SolidBrush(Neutral(51, 55, 63)))
                    g.FillPath(track, path);
                if (!usable) return;

                int fillWidth = Math.Max(0, (int)(bar.Width * data.RemainingExact / 100.0));
                if (fillWidth > 0)
                {
                    using (GraphicsPath path = RoundedRect(new Rectangle(bar.X, bar.Y, fillWidth, bar.Height), 2))
                    using (Brush fill = new SolidBrush(accent))
                        g.FillPath(fill, path);
                }
                // White = time left in the window, yellow = work time left. Each
                // marker gets a % caption under the bar; captions that would touch
                // are pushed apart and kept inside the bar's span.
                DrawMarkersWithCaptions(g, bar, data.TimeRemainingFraction(), workPaceFraction, format);
            }
        }

        // White marker (time left in the window) and yellow marker (work time left)
        // with % captions under the bar; captions that would touch are pushed apart
        // and kept inside the bar's span. Used by the ALL rows and the large cards.
        private void DrawMarkersWithCaptions(Graphics g, Rectangle bar, double timeFraction, double? workPaceFraction, StringFormat format)
        {
            {
                Color white = Neutral(240, 240, 240);
                Color yellow = Color.FromArgb(255, 205, 72);
                if (!showWorkLine) workPaceFraction = null;
                if (!showTimeLine)
                {
                    // Yellow line only (or nothing): one marker, one caption.
                    if (!workPaceFraction.HasValue) return;
                    DrawBarMarker(g, bar, workPaceFraction.Value, yellow);
                    string onlyText = ((int)Math.Round(workPaceFraction.Value * 100)) + "%";
                    float onlyW = g.MeasureString(onlyText, microFont, PointF.Empty, format).Width;
                    DrawMarkerCaption(g, bar, onlyText, MarkerX(bar, workPaceFraction.Value), onlyW, yellow, format);
                    return;
                }
                DrawBarMarker(g, bar, timeFraction, white);
                if (workPaceFraction.HasValue)
                    DrawBarMarker(g, bar, workPaceFraction.Value, yellow);

                string timeText = ((int)Math.Round(timeFraction * 100)) + "%";
                float timeW = g.MeasureString(timeText, microFont, PointF.Empty, format).Width;
                float timeX = MarkerX(bar, timeFraction);
                if (!workPaceFraction.HasValue)
                {
                    DrawMarkerCaption(g, bar, timeText, timeX, timeW, white, format);
                    return;
                }
                string workText = ((int)Math.Round(workPaceFraction.Value * 100)) + "%";
                float workW = g.MeasureString(workText, microFont, PointF.Empty, format).Width;
                float workX = MarkerX(bar, workPaceFraction.Value);
                float gap = (timeW + workW) / 2f + 3f;
                if (Math.Abs(timeX - workX) < gap)
                {
                    float mid = (timeX + workX) / 2f;
                    bool timeLeft = timeX <= workX;
                    timeX = mid + (timeLeft ? -gap / 2f : gap / 2f);
                    workX = mid + (timeLeft ? gap / 2f : -gap / 2f);
                    float minX = bar.X + Math.Max(timeW, workW) / 2f;
                    float maxX = bar.Right - Math.Max(timeW, workW) / 2f;
                    float shift = 0f;
                    if (Math.Min(timeX, workX) < minX) shift = minX - Math.Min(timeX, workX);
                    else if (Math.Max(timeX, workX) > maxX) shift = maxX - Math.Max(timeX, workX);
                    timeX += shift;
                    workX += shift;
                }
                DrawMarkerCaption(g, bar, timeText, timeX, timeW, white, format);
                DrawMarkerCaption(g, bar, workText, workX, workW, yellow, format);
            }
        }

        // Right column with the Appearance choices applied: time left (top) and reset
        // time (bottom) can each be hidden. Status texts stay while either is shown.
        private void VisibleRightTexts(WindowData data, DateTime now, out string top, out string bottom)
        {
            RightColumnTexts(data, now, out top, out bottom);
            if (!showTimeLeft && !showResetTime) { top = bottom = ""; return; }
            if (!data.IsUsable(now)) return;
            if (!showTimeLeft) { top = bottom; bottom = ""; }
            else if (!showResetTime) bottom = "";
        }

        private static void RightColumnTexts(WindowData data, DateTime now, out string top, out string bottom)
        {
            if (data.IsUsable(now)) { top = FormatCompactLeft(data.ResetsAt, now); bottom = FormatCompactReset(data.ResetsAt, now); }
            else if (data.IsAwaitingAfterReset(now)) { top = T("awaiting", "대기 중"); bottom = T("reset passed", "초기화됨"); }
            else { top = T("no data", "정보 없음"); bottom = ""; }
        }

        // Widest right-column text across the four ALL-view rows, so all bars
        // end at the same x.
        private float MeasureRightColumn(Graphics g, DateTime now, params WindowData[] rows)
        {
            float widest = 0f;
            if (rows.Length == 0) return 0f;
            using (StringFormat format = (StringFormat)StringFormat.GenericTypographic.Clone())
            {
                format.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces;
                foreach (WindowData data in rows)
                {
                    string top;
                    string bottom;
                    VisibleRightTexts(data, now, out top, out bottom);
                    widest = Math.Max(widest, MeasureUnitText(g, top, smallFont, format));
                    if (bottom.Length > 0)
                        widest = Math.Max(widest, MeasureUnitText(g, bottom, smallFont, format));
                }
            }
            return (float)Math.Ceiling(widest);
        }

        private static float MarkerX(Rectangle bar, double fraction)
        {
            int x = bar.X + (int)Math.Round(bar.Width * fraction);
            return Math.Max(bar.X, Math.Min(bar.Right, x));
        }

        private void DrawMarkerCaption(Graphics g, Rectangle bar, string text, float centerX, float width, Color color, StringFormat format)
        {
            float x = centerX - width / 2f;
            x = Math.Max(bar.X, Math.Min(bar.Right - width, x));
            using (Brush brush = new SolidBrush(color))
                g.DrawString(text, microFont, brush, x, bar.Bottom + 2, format);
        }

        private static void DrawBarMarker(Graphics g, Rectangle bar, double fraction, Color color)
        {
            int markerX = bar.X + (int)Math.Round(bar.Width * fraction);
            markerX = Math.Max(bar.X, Math.Min(bar.Right, markerX));
            using (Pen marker = new Pen(color, 2f))
                g.DrawLine(marker, markerX, bar.Y - 2, markerX, bar.Bottom + 2);
        }

        private static string FormatCompactReset(long unixSeconds, DateTime now)
        {
            if (unixSeconds <= 0) return "\u2014";
            DateTime local = DateTimeOffset.FromUnixTimeSeconds(unixSeconds).LocalDateTime;
            if (local.Date == now.Date) return local.ToString("HH:mm", CultureInfo.InvariantCulture);
            // Today: time only. Any other day: weekday and time (weekly resets are within a week).
            return local.ToString("ddd HH:mm", korean ? KoreanCulture : CultureInfo.InvariantCulture);
        }

        private static string FormatCompactLeft(long unixSeconds, DateTime now)
        {
            if (unixSeconds <= 0) return "\u2014";
            TimeSpan left = DateTimeOffset.FromUnixTimeSeconds(unixSeconds).LocalDateTime - now;
            if (left < TimeSpan.Zero) left = TimeSpan.Zero;
            if (left.TotalHours >= 24) return string.Format(CultureInfo.InvariantCulture, T("{0}d {1}h", "{0}일 {1}시간"), (int)left.TotalDays, left.Hours);
            return string.Format(CultureInfo.InvariantCulture, "{0}:{1:00}", (int)left.TotalHours, left.Minutes);
        }

        private void DrawProviderTabs(Graphics g, DateTime now)
        {
            using (StringFormat format = (StringFormat)StringFormat.GenericTypographic.Clone())
            {
                format.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces;
                float x = 12f;
                float y = TabRowTop;
                allTabRect = DrawTab(g, T("ALL", "전체"), x, y, provider == UsageProvider.All, Neutral(200, 204, 212), format);
                // A provider hidden in Appearance loses its tab too.
                float tabsRight = allTabRect.Right;
                codexTabRect = claudeTabRect = RectangleF.Empty;
                if (showCodex)
                {
                    codexTabRect = DrawTab(g, "CODEX", tabsRight + 6f, y, provider == UsageProvider.Codex, CodexTabAccent, format);
                    tabsRight = codexTabRect.Right;
                }
                if (showClaude)
                {
                    claudeTabRect = DrawTab(g, "CLAUDE", tabsRight + 6f, y, provider == UsageProvider.Claude, ClaudeTabAccent, format);
                    tabsRight = claudeTabRect.Right;
                }

                string info = provider == UsageProvider.Claude ? ClaudeTabStatus(now)
                    : provider == UsageProvider.Codex ? CodexTabStatus() : "";
                float available = CompactWidth - 12 - tabsRight - 2;
                // Shorten progressively so the status never runs into the tabs.
                while (info.Length > 0 && g.MeasureString(info, smallFont, PointF.Empty, format).Width > available)
                    info = ShortenStatus(info);
                if (info.Length > 0)
                {
                    SizeF size = g.MeasureString(info, smallFont, PointF.Empty, format);
                    bool staleInfo = provider == UsageProvider.Claude && ClaudeIsStale(now);
                    using (Brush muted = new SolidBrush(staleInfo ? StaleInfoColor : Neutral(125, 131, 141)))
                        g.DrawString(info, smallFont, muted, CompactWidth - 12 - size.Width, y + 1.5f, format);
                }
            }
        }

        private static RectangleF DrawTab(Graphics g, string text, float x, float y, bool active, Color accent, StringFormat format)
        {
            SizeF size = g.MeasureString(text, labelFont, PointF.Empty, format);
            using (Brush brush = new SolidBrush(active ? Neutral(236, 238, 242) : Neutral(105, 111, 121)))
                g.DrawString(text, labelFont, brush, x, y, format);
            if (active)
            {
                using (Pen underline = new Pen(accent, 1.5f))
                    g.DrawLine(underline, x, y + TabRowHeight - 1.5f, x + size.Width, y + TabRowHeight - 1.5f);
            }
            // Generous hit area so the small labels are easy to click.
            return new RectangleF(x - 3f, y - 2f, size.Width + 6f, TabRowHeight + 3f);
        }

        // "11:41:49" -> "11:41"; "stale \u00B7 11:41:49" -> "stale \u00B7 11:41" -> "stale";
        // otherwise drop a " (...)" suffix, then nothing.
        private static string ShortenStatus(string info)
        {
            string stalePrefix = T("stale \u00B7 ", "갱신 지연 · ");
            if (info.StartsWith(stalePrefix))
            {
                string rest = info.Substring(stalePrefix.Length);
                if (rest.Length == 8 && rest[2] == ':' && rest[5] == ':') return stalePrefix + rest.Substring(0, 5);
                return T("stale", "갱신 지연");
            }
            if (info == T("stale", "갱신 지연")) return "";
            int paren = info.IndexOf(" (", StringComparison.Ordinal);
            if (paren > 0) return info.Substring(0, paren);
            if (info.Length == 8 && info[2] == ':' && info[5] == ':') return info.Substring(0, 5);
            return "";
        }

        private string CodexTabStatus()
        {
            if (status.StartsWith("Connection failed")) return T("offline", "연결 끊김");
            if (codexLastReadLocal == DateTime.MinValue) return "";
            return codexLastReadLocal.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        }

        // Short status shown next to the tabs: when Claude Code last delivered a value.
        private string ClaudeTabStatus(DateTime now)
        {
            if (!claude.FileFound) return claude.Error != null ? T("read error", "읽기 오류") : T("no data", "정보 없음");
            long received = Math.Max(claude.FiveHour.ReceivedAt, claude.Weekly.ReceivedAt);
            if (received <= 0) return claude.StatuslineSeenAt > 0 ? T("waiting", "대기 중") : T("no data", "정보 없음");
            // Same format as Codex: the time the values were last refreshed.
            DateTime local = DateTimeOffset.FromUnixTimeSeconds(received).LocalDateTime;
            string text = local.Date == now.Date
                ? local.ToString("HH:mm:ss", CultureInfo.InvariantCulture)
                : local.ToString(T("MMM dd HH:mm", "M월 d일 HH:mm"), CultureInfo.InvariantCulture);
            return ClaudeIsStale(now) ? T("stale \u00B7 ", "갱신 지연 · ") + text : text;
        }

        private bool ClaudeIsStale(DateTime now)
        {
            return claude.FiveHour.IsStale(now) || claude.Weekly.IsStale(now);
        }

        private static readonly Color StaleValueColor = Color.FromArgb(120, 126, 136);
        private static readonly Color StaleInfoColor = Color.FromArgb(214, 168, 96);

        // Stale bar fill: the accent pulled most of the way toward the track colour.
        private static Color DimForStale(Color c)
        {
            return Color.FromArgb((c.R * 2 + 51 * 3) / 5, (c.G * 2 + 55 * 3) / 5, (c.B * 2 + 63 * 3) / 5);
        }

        private static string FormatAge(TimeSpan age)
        {
            if (age < TimeSpan.Zero) age = TimeSpan.Zero;
            if (age.TotalMinutes < 1) return "now";
            if (age.TotalHours < 1) return ((int)age.TotalMinutes).ToString(CultureInfo.InvariantCulture) + "m";
            if (age.TotalDays < 1) return ((int)age.TotalHours).ToString(CultureInfo.InvariantCulture) + "h";
            return ((int)age.TotalDays).ToString(CultureInfo.InvariantCulture) + "d";
        }

        private static string LocalizedError(string message)
        {
            // Keep the original diagnostic when it comes from Windows or an external tool.
            if (!korean) return message;
            switch (message)
            {
                case "poll failed": return "자동 조회 실패";
                case "claude CLI not found": return "Claude CLI를 찾을 수 없습니다.";
                case "ClaudeStatusBridge.exe not found": return "ClaudeStatusBridge.exe를 찾을 수 없습니다.";
                case "claude timed out": return "Claude 응답 시간 초과";
                case "bridge timed out": return "Claude 연동 프로그램 응답 시간 초과";
                case "claude request failed": return "Claude 요청 실패";
                case "no usage in reply": return "응답에 사용량 정보가 없습니다.";
                default: return message.Replace("invalid JSON", "잘못된 JSON 형식");
            }
        }

        private string BuildInfoTipText(UsageProvider which)
        {
            if (which == UsageProvider.All)
                return BuildInfoTipText(UsageProvider.Codex) + Environment.NewLine + Environment.NewLine + BuildInfoTipText(UsageProvider.Claude);
            DateTime now = DateTime.Now;
            StringBuilder sb = new StringBuilder();
            if (which == UsageProvider.Codex)
            {
                sb.AppendLine(T("Codex \u2014 local Codex app-server (every 20 s)", "Codex — 로컬 Codex 서버에서 20초마다 조회"));
                sb.Append(T("Last successful read: ", "마지막 조회 성공 시각 ")).Append(codexLastReadLocal == DateTime.MinValue ? "\u2014" : codexLastReadLocal.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
                if (status.StartsWith("Connection failed")) sb.AppendLine().Append(T("Last attempt failed", "최근 조회 실패"));
                return sb.ToString();
            }
            sb.AppendLine(T("Claude \u2014 headless Claude Code request every 1 min + status line", "Claude — 매분 Claude Code 자동 요청 및 상태 표시줄 연동"));
            sb.Append(T("Last poll OK: ", "마지막 자동 조회 성공 시각 ")).Append(claudePollOkLocal == DateTime.MinValue ? "\u2014" : claudePollOkLocal.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
            if (claudePolling) sb.Append(T(" (polling now)", " (조회 중)"));
            sb.AppendLine();
            if (claudePollError != null) sb.Append(T("Last poll failed: ", "최근 자동 조회 실패 · ")).AppendLine(LocalizedError(claudePollError));
            AppendClaudeWindowLine(sb, claude.FiveHour, now);
            AppendClaudeWindowLine(sb, claude.Weekly, now);
            sb.Append(T("Status line last ran: ", "상태 표시줄 마지막 실행 시각 ")).AppendLine(FormatUnixLocal(claude.StatuslineSeenAt));
            sb.Append(T("Widget read file: ", "위젯이 파일을 읽은 시각 ")).Append(claude.ReadAtLocal == DateTime.MinValue ? "\u2014" : claude.ReadAtLocal.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
            if (!claude.FileFound) sb.AppendLine().Append(T("No data file yet: run Setup-ClaudeStatusLine.ps1, then send a message in Claude Code.", "데이터가 없습니다. Setup-ClaudeStatusLine.ps1을 실행한 뒤 Claude Code에서 메시지를 보내세요."));
            if (claude.Error != null) sb.AppendLine().Append(T("Read error: ", "읽기 오류 · ")).Append(LocalizedError(claude.Error));
            return sb.ToString();
        }

        private static void AppendClaudeWindowLine(StringBuilder sb, WindowData data, DateTime now)
        {
            sb.Append(WindowLabel(data)).Append(": ");
            if (!data.HasValue) { sb.AppendLine(T("\u2014 (not received yet)", "— (아직 수신되지 않음)")); return; }
            if (data.IsAwaitingAfterReset(now))
                sb.Append(T("\u2014 (reset ", "— (초기화 시각 ")).Append(FormatUnixLocal(data.ResetsAt)).Append(T(" passed; last value ", " 경과, 마지막 잔여량 "))
                  .Append(data.FormatRemainingRaw()).Append(T(" left, waiting for Claude Code)", ", Claude Code 응답 대기 중)"));
            else
                sb.Append(data.FormatRemaining(now)).Append(T(" left", " 남음"));
            sb.Append(T(" \u00B7 received ", " · 수신 시각 ")).AppendLine(FormatUnixLocal(data.ReceivedAt));
        }

        private static string FormatUnixLocal(long unixSeconds)
        {
            if (unixSeconds <= 0) return "\u2014";
            return DateTimeOffset.FromUnixTimeSeconds(unixSeconds).LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        }

        private bool IsOverTabRow(Point logical)
        {
            return logical.Y >= TabRowTop - 2 && logical.Y <= TabRowTop + TabRowHeight + 1;
        }

        // Which provider's details to show for a hover position (null = none).
        private UsageProvider? InfoTipTarget(Point logical)
        {
            if (IsOverTabRow(logical)) return provider;
            if (provider == UsageProvider.All)
            {
                if (!codexSectionRect.IsEmpty && new Rectangle(codexSectionRect.X, codexSectionRect.Y, codexSectionRect.Width, 16).Contains(logical))
                    return UsageProvider.Codex;
                if (!claudeSectionRect.IsEmpty && new Rectangle(claudeSectionRect.X, claudeSectionRect.Y, claudeSectionRect.Width, 16).Contains(logical))
                    return UsageProvider.Claude;
            }
            return null;
        }

        private void UpdateInfoTip(Point logical, Point physical)
        {
            UsageProvider? target = InfoTipTarget(logical);
            if (target.HasValue && (!infoTipVisible || infoTipTarget != target.Value))
            {
                infoTipVisible = true;
                infoTipTarget = target.Value;
                infoTip.Show(BuildInfoTipText(target.Value), this, physical.X + 12, physical.Y + 18, 12000);
            }
            else if (!target.HasValue && infoTipVisible) HideInfoTip();
        }

        private void HideInfoTip()
        {
            if (!infoTipVisible) return;
            infoTipVisible = false;
            try { infoTip.Hide(this); } catch { }
        }

        private static void UpdateFlapText(string next, ref string current, ref string previous, ref DateTime startedUtc)
        {
            if (current.Length == 0)
            {
                current = next;
                previous = next;
            }
            else if (next != current)
            {
                previous = current;
                current = next;
                startedUtc = DateTime.UtcNow;
            }
        }

        private void DrawHeaderStatus(Graphics g, DateTime now, string progressText, string leaveText)
        {
            // One line: "Dec 03 \u00B7 54.80% \u00B7 4h 03m to leave" (changed digits still flap).
            Color muted = Neutral(145, 151, 162);
            const float startX = 12f;
            float y = StatusLineTop;
            const string separator = " \u00B7 ";
            using (StringFormat format = (StringFormat)StringFormat.GenericTypographic.Clone())
            using (Brush brush = new SolidBrush(muted))
            {
                format.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces;
                if (salaryProfile.Enabled) { DrawPayStatus(g,now,progressText,leaveText,brush,format); return; }
                string date = now.ToString(T("MMM dd", "M월 d일"), CultureInfo.InvariantCulture);
                float x = startX + DrawUnitText(g, date, statusFont, brush, startX, y, format);
                g.DrawString(separator, statusFont, brush, x, y, format);
                x += g.MeasureString(separator, statusFont, PointF.Empty, format).Width;
                x += DrawAnimatedText(g, previousProgressText, progressText, progressFlipStartedUtc, statusFont, muted, x, y);

                if (leaveText.Length > 0)
                {
                    g.DrawString(separator, statusFont, brush, x, y, format);
                    x += g.MeasureString(separator, statusFont, PointF.Empty, format).Width;
                    x += DrawAnimatedText(g, previousLeaveText, leaveText, leaveFlipStartedUtc, statusFont, muted, x, y);
                    g.DrawString(T(" left", " 남음"), statusFont, brush, x, y, format);
                }
            }
        }

        // Korean screen: unit words right after a digit (12월 18일, 6시간 21분) are drawn at
        // 70% size on the same baseline. Row labels (5시간, 주간) are not drawn through here.
        private const float KoreanUnitRatio = 0.7f;
        private static readonly string[] KoreanUnits = { "시간", "년", "월", "일", "분", "초" };
        private static readonly Hashtable unitFontCache = new Hashtable();

        private static bool[] UnitMask(string text)
        {
            bool[] mask = new bool[text.Length];
            if (!korean) return mask;
            for (int i = 1; i < text.Length; i++)
            {
                if (!char.IsDigit(text[i - 1])) continue;
                foreach (string unit in KoreanUnits)
                    if (string.CompareOrdinal(text, i, unit, 0, unit.Length) == 0)
                    {
                        for (int k = 0; k < unit.Length; k++) mask[i + k] = true;
                        break;
                    }
            }
            return mask;
        }

        private static Font UnitFont(Font font)
        {
            string key = font.Name + ":" + font.SizeInPoints.ToString(CultureInfo.InvariantCulture) + ":" + (int)font.Style;
            Font unit = (Font)unitFontCache[key];
            if (unit == null)
            {
                unit = new Font(font.FontFamily, font.SizeInPoints * KoreanUnitRatio, font.Style, GraphicsUnit.Point);
                unitFontCache[key] = unit;
            }
            return unit;
        }

        private static float Ascent(Graphics g, Font font)
        {
            FontFamily family = font.FontFamily;
            return font.GetHeight(g) * family.GetCellAscent(font.Style) / family.GetLineSpacing(font.Style);
        }

        // Draws (or with brush null only measures) text with small Korean units. Text with
        // no unit goes through one plain DrawString/MeasureString, as before.
        private static float DrawUnitText(Graphics g, string text, Font font, Brush brush, float x, float y, StringFormat format)
        {
            bool[] mask = UnitMask(text);
            if (Array.IndexOf(mask, true) < 0)
            {
                SizeF size = format == null ? g.MeasureString(text, font) : g.MeasureString(text, font, PointF.Empty, format);
                if (brush != null)
                {
                    if (format == null) g.DrawString(text, font, brush, x, y);
                    else g.DrawString(text, font, brush, x, y, format);
                }
                return size.Width;
            }
            using (StringFormat typographic = (StringFormat)StringFormat.GenericTypographic.Clone())
            {
                typographic.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces;
                Font unit = UnitFont(font);
                float dy = Ascent(g, font) - Ascent(g, unit);
                float cursor = x;
                for (int i = 0; i < text.Length; )
                {
                    int j = i;
                    while (j < text.Length && mask[j] == mask[i]) j++;
                    string run = text.Substring(i, j - i);
                    Font runFont = mask[i] ? unit : font;
                    if (brush != null) g.DrawString(run, runFont, brush, cursor, mask[i] ? y + dy : y, typographic);
                    cursor += g.MeasureString(run, runFont, PointF.Empty, typographic).Width;
                    i = j;
                }
                return cursor - x;
            }
        }

        private static float MeasureUnitText(Graphics g, string text, Font font, StringFormat format)
        {
            return DrawUnitText(g, text, font, null, 0, 0, format);
        }

        private static float DrawAnimatedText(Graphics g, string previous, string current, DateTime startedUtc, Font font, Color color, float x, float y)
        {
            using (StringFormat format = (StringFormat)StringFormat.GenericTypographic.Clone())
            {
                format.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces;
                float height = (float)Math.Ceiling(font.GetHeight(g) + 2f);
                float progress = startedUtc == DateTime.MinValue
                    ? 1f
                    : (float)Math.Max(0.0, Math.Min(1.0, (DateTime.UtcNow - startedUtc).TotalMilliseconds / ClockFlipMilliseconds));
                int previousOffset = current.Length - previous.Length;
                float cursor = x;
                bool[] unitMask = UnitMask(current);
                Font unitFont = Array.IndexOf(unitMask, true) >= 0 ? UnitFont(font) : null;
                float unitDy = unitFont == null ? 0f : Ascent(g, font) - Ascent(g, unitFont);

                for (int i = 0; i < current.Length; i++)
                {
                    char currentCharacter = current[i];
                    Font charFont = unitMask[i] ? unitFont : font;
                    float charY = unitMask[i] ? y + unitDy : y;
                    int previousIndex = i - previousOffset;
                    char previousCharacter = previousIndex >= 0 && previousIndex < previous.Length
                        ? previous[previousIndex]
                        : currentCharacter;
                    float slotWidth = g.MeasureString(currentCharacter.ToString(), charFont, PointF.Empty, format).Width + 0.25f;
                    bool changingDigit = char.IsDigit(currentCharacter)
                        && char.IsDigit(previousCharacter)
                        && currentCharacter != previousCharacter
                        && progress < 1f;

                    if (changingDigit)
                    {
                        string splitKey = "text:" + font.Name + ":" + font.SizeInPoints.ToString(CultureInfo.InvariantCulture);
                        float split;
                        if (glyphSplitCache[splitKey] != null) split = (float)glyphSplitCache[splitKey];
                        else
                            using (Bitmap sample = RenderTextPanel("0", font, color, slotWidth, height))
                                split = GlyphSplit(splitKey, sample);
                        using (Bitmap previousPanel = RenderTextPanel(previousCharacter.ToString(), font, color, slotWidth, height))
                        using (Bitmap currentPanel = RenderTextPanel(currentCharacter.ToString(), font, color, slotWidth, height))
                            DrawFlapCharacter(g, previousPanel, currentPanel, new RectangleF(cursor, y, slotWidth, height), progress, split);
                    }
                    else
                    {
                        using (Brush brush = new SolidBrush(color))
                            g.DrawString(currentCharacter.ToString(), charFont, brush, cursor, charY, format);
                    }
                    cursor += slotWidth;
                }
                return cursor - x;
            }
        }

        private static Bitmap RenderTextPanel(string text, Font font, Color color, float width, float height)
        {
            const int renderScale = 4;
            Bitmap panel = new Bitmap(
                Math.Max(1, (int)Math.Ceiling(width * renderScale)),
                Math.Max(1, (int)Math.Ceiling(height * renderScale)));
            using (Graphics panelGraphics = Graphics.FromImage(panel))
            using (Font renderFont = new Font(font.FontFamily, font.SizeInPoints * renderScale, font.Style, GraphicsUnit.Point))
            using (Brush background = new SolidBrush(widgetBackground))
            using (Brush foreground = new SolidBrush(color))
            using (StringFormat format = (StringFormat)StringFormat.GenericTypographic.Clone())
            {
                panelGraphics.TextRenderingHint = TextRenderingHint.AntiAlias;
                panelGraphics.FillRectangle(background, 0, 0, panel.Width, panel.Height);
                format.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces;
                panelGraphics.DrawString(text, renderFont, foreground, 0, 0, format);
            }
            return panel;
        }

        private void DrawFlapClock(Graphics g, float x, float y)
        {
            double elapsed = (DateTime.UtcNow - clockFlipStartedUtc).TotalMilliseconds;
            float progress = clockFlipStartedUtc == DateTime.MinValue
                ? 1f
                : (float)Math.Max(0.0, Math.Min(1.0, elapsed / ClockFlipMilliseconds));

            using (StringFormat format = (StringFormat)StringFormat.GenericTypographic.Clone())
            {
                format.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces;
                float digitWidth = g.MeasureString("0", clockFont, PointF.Empty, format).Width + 0.5f;
                float colonWidth = g.MeasureString(":", clockFont, PointF.Empty, format).Width + 0.5f;
                float cursor = x;
                float split = GlyphSplit("clock", GetClockPanel('0', digitWidth, ClockSlotHeight));

                for (int i = 0; i < currentClockText.Length; i++)
                {
                    char current = currentClockText[i];
                    char previous = i < previousClockText.Length ? previousClockText[i] : current;
                    float slotWidth = current == ':' ? colonWidth : digitWidth;
                    RectangleF slot = new RectangleF(cursor, y, slotWidth, ClockSlotHeight);
                    Bitmap currentPanel = GetClockPanel(current, slotWidth, slot.Height);

                    if (current == previous || progress >= 1f)
                    {
                        DrawClockPanel(g, currentPanel, slot, 0, currentPanel.Height);
                    }
                    else
                    {
                        Bitmap previousPanel = GetClockPanel(previous, slotWidth, slot.Height);
                        DrawFlapCharacter(g, previousPanel, currentPanel, slot, progress, split);
                    }
                    cursor += slotWidth;
                }
            }
        }

        private static Bitmap GetClockPanel(char character, float width, float height)
        {
            string key = character.ToString();
            Bitmap cached = clockPanelCache[key] as Bitmap;
            if (cached != null) return cached;

            const int renderScale = 4;
            Bitmap panel = new Bitmap(
                Math.Max(1, (int)Math.Ceiling(width * renderScale)),
                Math.Max(1, (int)Math.Ceiling(height * renderScale)));
            using (Graphics panelGraphics = Graphics.FromImage(panel))
            using (Font renderFont = new Font(clockFont.FontFamily, clockFont.SizeInPoints * renderScale, clockFont.Style, GraphicsUnit.Point))
            using (Brush background = new SolidBrush(widgetBackground))
            using (Brush foreground = new SolidBrush(Neutral(246, 247, 249)))
            using (StringFormat format = (StringFormat)StringFormat.GenericTypographic.Clone())
            {
                panelGraphics.TextRenderingHint = TextRenderingHint.AntiAlias;
                panelGraphics.FillRectangle(background, 0, 0, panel.Width, panel.Height);
                format.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces;
                panelGraphics.DrawString(character.ToString(), renderFont, foreground, 0, 0, format);
                // Center the visible ink once, before caching the shared static/flap panel.
                if (character == '1')
                {
                    panelGraphics.Flush();
                    int left = panel.Width, right = -1;
                    for (int x = 0; x < panel.Width; x++)
                        for (int y = 0; y < panel.Height; y++)
                            if (IsLight(panel.GetPixel(x, y)) != IsLight(widgetBackground))
                            {
                                left = Math.Min(left, x);
                                right = x;
                                break;
                            }
                    if (right >= left)
                    {
                        float offset = (panel.Width - 1 - left - right) / 2f;
                        panelGraphics.FillRectangle(background, 0, 0, panel.Width, panel.Height);
                        panelGraphics.DrawString("1", renderFont, foreground, offset, 0, format);
                    }
                }
            }
            clockPanelCache[key] = panel;
            return panel;
        }

        private static void DrawClockPanel(Graphics g, Bitmap panel, RectangleF destination, int sourceY, int sourceHeight)
        {
            if (destination.Height <= 0.01f || sourceHeight <= 0) return;
            g.DrawImage(panel, destination, new RectangleF(0, sourceY, panel.Width, sourceHeight), GraphicsUnit.Pixel);
        }

        // Where a digit's ink sits vertically inside its panel, as a fraction of
        // the panel height (the fold line goes through the glyph's middle, not the
        // middle of the panel: fonts leave different space above the digits).
        private static readonly Hashtable glyphSplitCache = new Hashtable();

        private static float GlyphSplit(string key, Bitmap samplePanel)
        {
            object cached = glyphSplitCache[key];
            if (cached != null) return (float)cached;
            float split = 0.5f;
            try
            {
                Color background = samplePanel.GetPixel(0, 0);
                int top = -1;
                int bottom = -1;
                for (int y = 0; y < samplePanel.Height; y++)
                {
                    for (int x = 0; x < samplePanel.Width; x++)
                    {
                        Color c = samplePanel.GetPixel(x, y);
                        if (Math.Abs(c.R - background.R) + Math.Abs(c.G - background.G) + Math.Abs(c.B - background.B) > 120)
                        {
                            if (top < 0) top = y;
                            bottom = y;
                            break;
                        }
                    }
                }
                if (top >= 0)
                    split = Math.Max(0.2f, Math.Min(0.8f, ((top + bottom) / 2f + 0.5f) / samplePanel.Height));
            }
            catch { }
            glyphSplitCache[key] = split;
            return split;
        }

        private static void DrawFlapCharacter(Graphics g, Bitmap previousPanel, Bitmap currentPanel, RectangleF slot, float progress, float split)
        {
            float topHeight = slot.Height * split;
            float bottomHeight = slot.Height - topHeight;
            float hingeY = slot.Y + topHeight;
            int previousSplit = (int)Math.Round(previousPanel.Height * split);
            int currentSplit = (int)Math.Round(currentPanel.Height * split);

            // The panel behind the moving flap: the incoming top part is already
            // present while the outgoing bottom part remains until the second act.
            DrawClockPanel(g, currentPanel, new RectangleF(slot.X, slot.Y, slot.Width, topHeight), 0, currentSplit);
            DrawClockPanel(g, previousPanel, new RectangleF(slot.X, hingeY, slot.Width, bottomHeight), previousSplit, previousPanel.Height - previousSplit);

            if (progress < 0.5f)
            {
                float phase = progress * 2f;
                float scale = (float)Math.Cos(phase * Math.PI / 2.0);
                float flapHeight = topHeight * scale;
                RectangleF flap = new RectangleF(slot.X, hingeY - flapHeight, slot.Width, flapHeight);
                DrawClockPanel(g, previousPanel, flap, 0, previousSplit);
                using (Brush shade = new SolidBrush(Color.FromArgb((int)(175 * (1f - scale)), 0, 0, 0)))
                    g.FillRectangle(shade, flap);
            }
            else
            {
                float phase = (progress - 0.5f) * 2f;
                float scale = (float)Math.Sin(phase * Math.PI / 2.0);
                float flapHeight = bottomHeight * scale;
                RectangleF flap = new RectangleF(slot.X, hingeY, slot.Width, flapHeight);
                DrawClockPanel(g, currentPanel, flap, currentSplit, currentPanel.Height - currentSplit);
                using (Brush shade = new SolidBrush(Color.FromArgb((int)(175 * (1f - scale)), 0, 0, 0)))
                    g.FillRectangle(shade, flap);
            }

            int hingeAlpha = (int)(85 * Math.Sin(Math.PI * progress));
            using (Pen hinge = new Pen(Color.FromArgb(hingeAlpha, 5, 6, 8), 0.8f))
                g.DrawLine(hinge, slot.X, hingeY, slot.Right, hingeY);
        }

        private struct MarkerSpec
        {
            internal readonly WindowData Data;
            internal readonly Color Color;
            internal MarkerSpec(WindowData data, Color color) { Data = data; Color = color; }
        }

        private void DrawWorkProgressBar(Graphics g, double progress, DateTime workStart, DateTime workEnd, bool isWorkDay, params MarkerSpec[] resetMarkers)
        {

            Rectangle workBar = new Rectangle(12, WorkBarTop, CompactWidth - 24, 3);
            using (GraphicsPath path = RoundedRect(workBar, 1))
            using (Brush track = new SolidBrush(Neutral(41, 44, 50)))
                g.FillPath(track, path);

            int fillW = Math.Max(0, (int)(workBar.Width * progress));
            if (fillW > 0)
            {
                using (GraphicsPath path = RoundedRect(new Rectangle(workBar.X, workBar.Y, fillW, workBar.Height), 1))
                using (Brush fill = new SolidBrush(Neutral(120, 130, 140)))
                    g.FillPath(fill, path);
            }

            if (!isWorkDay || workEnd <= workStart) return;
            TimeSpan[] lunchBoundaries = { lunchStartTime, lunchEndTime };
            using (Pen marker = new Pen(Neutral(240, 240, 240), 2f))
            {
                foreach (TimeSpan boundary in lunchBoundaries)
                {
                    double fraction = (boundary - workStart.TimeOfDay).TotalSeconds / (workEnd - workStart).TotalSeconds;
                    if (fraction < 0 || fraction > 1) continue;
                    float markerX = workBar.X + (float)(workBar.Width * fraction);
                    g.DrawLine(marker, markerX, workBar.Y - 2, markerX, workBar.Bottom + 2);
                }
            }

            if (isWorkDay)
            {
                // Only reset times that are still valid for the shown provider
                // (Codex values are always used as before).
                DateTime now = DateTime.Now;
                foreach (MarkerSpec spec in resetMarkers)
                    DrawWorkResetMarker(g, workBar, workStart, workEnd, spec.Data.IsUsable(now) ? spec.Data.ResetsAt : 0, spec.Color);
            }
        }

        private static void DrawWorkResetMarker(Graphics g, Rectangle bar, DateTime workStart, DateTime workEnd, long resetsAt, Color color)
        {
            if (resetsAt <= 0 || workEnd <= workStart) return;
            DateTime reset = DateTimeOffset.FromUnixTimeSeconds(resetsAt).LocalDateTime;
            if (reset < workStart || reset > workEnd) return;

            float markerX = bar.X + (float)(bar.Width * (reset - workStart).TotalSeconds / (workEnd - workStart).TotalSeconds);
            using (Pen marker = new Pen(color, 2f))
                g.DrawLine(marker, markerX, bar.Y - 2, markerX, bar.Bottom + 2);
        }

        private void DrawUsageCard(Graphics g, Rectangle rect, WindowData data, Color accent, DateTime flashStartedUtc, double? workPaceFraction)
        {
            using (GraphicsPath path = RoundedRect(rect, 8))
            using (Brush card = new SolidBrush(Neutral(31, 34, 40)))
                g.FillPath(card, path);

            DateTime now = DateTime.Now;
            bool usable = data.IsUsable(now);
            bool stale = data.IsStale(now);
            if (stale) accent = DimForStale(accent);

            using (Brush label = new SolidBrush(Neutral(169, 174, 183)))
                g.DrawString(WindowLabel(data), labelFont, label, rect.X + 8, rect.Y + 5);
            using (Brush value = new SolidBrush(!usable ? Neutral(150, 156, 166) : stale ? StaleValueColor : GetUsageValueColor(flashStartedUtc)))
                g.DrawString(data.FormatRemaining(now), valueFont, value, rect.X + 7, rect.Y + 20);

            string reset = data.ResetsAt > 0 ? FormatReset(data.ResetsAt) : "\u2014";
            float resetWidth = MeasureUnitText(g, reset, smallFont, null);
            if (showResetTime)
                using (Brush muted = new SolidBrush(Neutral(125, 131, 141)))
                    DrawUnitText(g, reset, smallFont, muted, rect.Right - resetWidth - 8, rect.Y + 6, null);

            string left;
            if (usable) left = FormatTimeLeft(data.ResetsAt);
            else if (data.IsAwaitingAfterReset(now)) left = T("reset \u00B7 awaiting data", "초기화 후 갱신 대기 중");
            else left = T("no data yet", "정보 없음");
            SizeF leftSize = g.MeasureString(left, smallFont);
            if (showTimeLeft || !usable)
                using (Brush muted = new SolidBrush(Neutral(125, 131, 141)))
                    g.DrawString(left, smallFont, muted, rect.Right - leftSize.Width - 8, rect.Y + 23);

            Rectangle bar = new Rectangle(rect.X + 8, rect.Bottom - 16, rect.Width - 16, 4);
            using (GraphicsPath path = RoundedRect(bar, 2))
            using (Brush track = new SolidBrush(Neutral(51, 55, 63)))
                g.FillPath(track, path);
            // Missing or post-reset Claude values: show the empty track only. The
            // value is unknown, so it must not look like 0% or 100% remaining.
            if (!usable) return;
            int fillWidth = Math.Max(0, (int)(bar.Width * data.RemainingExact / 100.0));
            if (fillWidth > 0)
            {
                using (GraphicsPath path = RoundedRect(new Rectangle(bar.X, bar.Y, fillWidth, bar.Height), 2))
                using (Brush fill = new SolidBrush(accent))
                    g.FillPath(fill, path);
            }

            using (StringFormat format = (StringFormat)StringFormat.GenericTypographic.Clone())
            {
                format.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces;
                DrawMarkersWithCaptions(g, bar, data.TimeRemainingFraction(), workPaceFraction, format);
            }
        }

        private double? GetFiveHourWorkRatio(DateTime now, WindowData data)
        {
            if (!data.IsUsable(now)) return null;
            if (data.ResetsAt <= 0 || data.DurationMins <= 0) return null;

            DateTime reset = DateTimeOffset.FromUnixTimeSeconds(data.ResetsAt).LocalDateTime;
            if (reset <= now) return 0.0;
            DateTime windowStart = reset.AddMinutes(-data.DurationMins);
            double remainingWorkSeconds = GetEffectiveWorkSeconds(now, reset);
            double totalWorkSeconds = GetEffectiveWorkSeconds(windowStart, reset);
            if (totalWorkSeconds <= 0) return null;
            return Math.Max(0.0, Math.Min(1.0, remainingWorkSeconds / totalWorkSeconds));
        }

        private enum PayPeriod { Hour, Day, Month, Year }
        private const decimal MaxAmount = 999999999999m;
        private static readonly Font wonFont = new Font("Malgun Gothic", 7.5f);
        private SalaryProfile salaryProfile = new SalaryProfile();
        private string protectedSalary;
        private DateTime nextBoundary;
        private bool salaryError;

        private static string ProtectSalary(SalaryProfile profile)
        {
            string json = new JavaScriptSerializer().Serialize(profile);
            return Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(json), null, DataProtectionScope.CurrentUser));
        }

        private void LoadSalary(string data)
        {
            protectedSalary = data;
            try
            {
                string raw = Encoding.UTF8.GetString(ProtectedData.Unprotect(
                    Convert.FromBase64String(data), null, DataProtectionScope.CurrentUser));
                SalaryProfile p;
                if (raw.StartsWith("{")) p = new JavaScriptSerializer().Deserialize<SalaryProfile>(raw);
                else
                {
                    // The old unchecked option accepted take-home input. Never tax it twice.
                    string[] old = raw.Split('|');
                    p = new SalaryProfile { Period=int.Parse(old[1]), Enabled=old[0]=="1",
                        Amount=decimal.Parse(old[2], CultureInfo.InvariantCulture), Net=old[3]=="1" };
                    if (old[3]=="0" && p.Amount>0) { p.Enabled=false; p.Amount=0; }
                }
                p.RestoreRate();
                if (p.TaxRate < 0m || p.TaxRate > 100m) return;
                if (p.Since<0 || p.Since>4 || p.Period<0 || p.Period>3 || p.Amount<0 || p.Amount>MaxAmount) return;
                salaryProfile=p;
            }
            catch (Exception) { salaryError=true; }
        }

        private static bool TryWon(string text, out decimal amount)
        {
            amount=0;
            text=text.Trim();
            return System.Text.RegularExpressions.Regex.IsMatch(text, @"^(?:[0-9]{1,12}|[0-9]{1,3}(?:,[0-9]{3}){1,3})$") &&
                decimal.TryParse(text,NumberStyles.AllowThousands,CultureInfo.InvariantCulture,out amount) && amount<=MaxAmount;
        }

        private DateTime SalaryStart(SalaryProfile p, DateTime now)
        {
            if (p.Since==0) return new DateTime(now.Year,1,1);
            if (p.Since==2) return new DateTime(p.Custom);
            if (p.Since==3) return new DateTime(now.Year,now.Month,1);
            if (p.Since==4) return now.Date.AddDays(-(((int)now.DayOfWeek+6)%7));   // Monday 00:00
            int d=(int)now.DayOfWeek;
            return workDays[d] ? now.Date+starts[d] : now.Date.AddDays(1);
        }

        private decimal AnnualPay(SalaryProfile p,int year)
        {
            if (p.Period==(int)PayPeriod.Year) return p.Amount;
            if (p.Period==(int)PayPeriod.Month) return p.Amount*12m;
            DateTime first=new DateTime(year,1,1), end=first.AddYears(1);
            if (p.Period==(int)PayPeriod.Hour) return p.Amount*(decimal)GetEffectiveWorkSeconds(first,end)/3600m;
            int days=0;
            for(DateTime d=first;d<end;d=d.AddDays(1))
                if(GetEffectiveWorkSeconds(d,d.AddDays(1))>0) days++;
            return p.Amount*days;
        }

        private PayQuote Quote(SalaryProfile p, DateTime date, bool trace=false)
        {
            return new Payroll().Quote(date, AnnualPay(p,date.Year), p.Options, trace, korean);
        }

        private static DateTime NextYear(DateTime at)
        {
            return new DateTime(at.Year + 1, 1, 1);
        }

        // Keep past slices intact. Only the work calendar and seconds per year change at New Year.
        private void UpdateLedger(SalaryProfile p, DateTime now)
        {
            DateTime first = SalaryStart(p, now);
            if (first > now) first = now;
            var saved = p.History;
            if (saved.Count == 0 || first.Ticks < saved[0].Start)
            {
                DateTime until = saved.Count == 0 ? now : new DateTime(saved[0].Start);
                p.History = new List<PaySlice>();
                for (DateTime d = first; d < until; d = NextYear(d))
                    p.Append(d, AnnualPay(p, d.Year));
                p.History.AddRange(saved);
            }
            if (p.History.Count > 0)
            {
                DateTime last = new DateTime(p.History[p.History.Count - 1].Start);
                for (DateTime d = NextYear(last); d < now; d = NextYear(d))
                    p.Append(d, AnnualPay(p, d.Year));
            }
            p.Append(now, AnnualPay(p, now.Year));
        }

        private void RefreshLedger(DateTime now)
        {
            if (!salaryProfile.Enabled || now < nextBoundary) return;
            try
            {
                UpdateLedger(salaryProfile, now);
                protectedSalary = ProtectSalary(salaryProfile);
                SaveLocation();
                salaryError = false;
                nextBoundary = NextYear(now);
            }
            catch (Exception)
            {
                salaryError = true;
                nextBoundary = now.AddSeconds(5);
            }
        }

        // Always computed fresh from the current pay and work schedule: the pay for the
        // scheduled work time (checked days, shift hours, lunch excluded) between start and
        // now. E.g. week start, Tue/Thu/Fri, Thursday 12:00 -> all of Tuesday plus Thursday
        // from clock-in to the start of lunch. Each year uses that year's annual amount
        // spread over its scheduled work seconds, so an hourly rate is paid per hour worked.
        private decimal AccruedNow(SalaryProfile p, DateTime start, DateTime now)
        {
            decimal total = 0m;
            for (DateTime from = start; from < now; )
            {
                DateTime yearStart = new DateTime(from.Year, 1, 1), nextYear = yearStart.AddYears(1);
                DateTime end = now < nextYear ? now : nextYear;
                double yearSeconds = GetEffectiveWorkSeconds(yearStart, nextYear);
                if (yearSeconds > 0)
                {
                    decimal annual = AnnualPay(p, from.Year);
                    if (p.Net) annual = p.AfterTax(annual);
                    total += annual * (decimal)GetEffectiveWorkSeconds(from, end) / (decimal)yearSeconds;
                }
                from = end;
            }
            return total;
        }

        private string SalaryText(DateTime now)
        {
            if(salaryError) return "—";
            decimal earned=AccruedNow(salaryProfile,SalaryStart(salaryProfile,now),now);
            return Math.Round(earned,0,MidpointRounding.AwayFromZero).ToString("N0",CultureInfo.InvariantCulture);
        }

        private static float AnimatedWidth(Graphics g,string text,StringFormat fmt)
        {
            float w=0;
            bool[] mask=UnitMask(text);
            for(int i=0;i<text.Length;i++)
                w+=g.MeasureString(text[i].ToString(),mask[i]?UnitFont(statusFont):statusFont,PointF.Empty,fmt).Width+0.25f;
            return w;
        }

        private void DrawPayStatus(Graphics g,DateTime now,string progressText,string leaveText,Brush muted,StringFormat fmt)
        {
            string date=now.ToString(T("MMM dd", "M월 d일"),CultureInfo.InvariantCulture)+" · ";
            string remaining=leaveText.Length==0 ? "" : " · "+leaveText;
            string number=SalaryText(now);
            float dateWidth=MeasureUnitText(g,date,statusFont,fmt);
            float textWidth=dateWidth+AnimatedWidth(g,progressText,fmt)+AnimatedWidth(g,remaining,fmt);
            float wonWidth=g.MeasureString("\u20A9",wonFont,PointF.Empty,fmt).Width+1;
            float amountWidth=wonWidth+g.MeasureString(number,statusFont,PointF.Empty,fmt).Width;
            float available=CompactWidth-24;
            float scale=Math.Min(1,available/(textWidth+6+amountWidth));
            GraphicsState state=g.Save();
            g.TranslateTransform(12,StatusLineTop);
            g.ScaleTransform(scale,1);
            Color color=Neutral(155,161,172);
            DrawUnitText(g,date,statusFont,muted,0,0,fmt);
            float x=dateWidth+DrawAnimatedText(g,previousProgressText,progressText,progressFlipStartedUtc,statusFont,color,dateWidth,0);
            if(remaining.Length>0)
                DrawAnimatedText(g," · "+previousLeaveText,remaining,leaveFlipStartedUtc,statusFont,color,x,0);
            float left=available/scale-amountWidth;
            using(Brush value=new SolidBrush(Neutral(145,151,162)))
            {
                g.DrawString("\u20A9",wonFont,value,left,0,fmt);
                g.DrawString(number,statusFont,value,left+wonWidth,0,fmt);
            }
            g.Restore(state);
        }


        private static NumericUpDown Number(Control parent,int x,int y,int width,decimal minimum,decimal maximum,decimal value,int places)
        {
            NumericUpDown n=new NumericUpDown { Location=new Point(x,y),Width=width,Minimum=minimum,
                Maximum=maximum,DecimalPlaces=places,Value=value,TextAlign=HorizontalAlignment.Right };
            parent.Controls.Add(n);
            return n;
        }
        private static Label Caption(Control parent,string text,int x,int y)
        {
            Label l=new Label { Text=text,Location=new Point(x,y),AutoSize=true };
            parent.Controls.Add(l);
            return l;
        }

        private static string Won(decimal value)
        {
            return "₩" + Math.Round(value, 0, MidpointRounding.AwayFromZero).ToString("N0", CultureInfo.InvariantCulture);
        }

        private Contributions EditContributions(Form owner, Contributions old, string grossText, PayPeriod period)
        {
            using (Form f = new Form())
            using (ToolTip tip = new ToolTip())
            {
                f.Text = T("Deduction details", "공제 상세");
                f.Font = SystemFonts.MessageBoxFont;
                f.AutoScaleMode = AutoScaleMode.Dpi;
                f.AutoScaleDimensions = new SizeF(96,96);
                f.ClientSize = new Size(700, 485);
                f.StartPosition = FormStartPosition.CenterParent;
                f.FormBorderStyle = FormBorderStyle.FixedDialog;
                f.MaximizeBox = f.MinimizeBox = false;
                f.BackColor = Color.FromArgb(250,250,251);
                Color accent = Color.FromArgb(82,87,119);
                Panel right = new Panel { Location = new Point(390,0), Size = new Size(310,485), BackColor = Color.White };
                Panel heading = new Panel { Dock = DockStyle.Top, Height = 90, BackColor = accent };
                right.Controls.Add(heading);
                f.Controls.Add(right);
                Font titleFont = new Font(f.Font,FontStyle.Bold);
                Font valueFont = new Font(f.Font.FontFamily, 16f, FontStyle.Bold);
                f.Disposed += delegate { titleFont.Dispose(); valueFont.Dispose(); };
                Label header = Caption(heading,T("Estimated monthly take-home", "월 예상 실수령액"),18,14);
                header.ForeColor=Color.White; header.Font=titleFont;
                Label totalNet=Caption(heading,"—",18,39);
                totalNet.ForeColor=Color.White; totalNet.Font=valueFont;
                Label required=Caption(f,T("Salary", "급여 정보"),20,18); required.Font=titleFont;
                Caption(f,T("Pay period", "급여 기준"),20,55);
                Label unit=Caption(f,T("Per ", "기준  ")+PayUnit(period),20,79);
                Caption(f,T("Gross amount", "세전 급여"),20,116);
                TextBox grossDisplay=new TextBox { Text=grossText, Location=new Point(20,140), Width=335,
                    TextAlign=HorizontalAlignment.Right, ReadOnly=true, BackColor=Color.White };
                f.Controls.Add(grossDisplay);
                Label source=Caption(f,T("Edit your pay in the Salary tab.", "급여 금액과 기준은 급여 탭에서 변경합니다."),20,169);
                source.ForeColor=Color.DimGray;
                f.Controls.Add(new Label { BorderStyle=BorderStyle.Fixed3D, Location=new Point(20,204), Size=new Size(335,2) });
                Label optional=Caption(f,T("Deductions", "공제 조건"),20,224); optional.Font=titleFont;
                Caption(f,T("Family (including you)", "부양가족 수 (본인 포함)"),20,257);
                Caption(f,T("Children aged 8–20", "공제 대상 자녀 (8~20세)"),190,257);
                NumericUpDown family=Number(f,20,281,125,1,999,Math.Max(1,old.Family),0);
                NumericUpDown children=Number(f,190,281,125,0,998,Math.Max(0,old.Children),0);
                Caption(f,T("Non-taxable pay / month (KRW)", "월 비과세 급여 (원)"),20,324);
                TextBox exempt=new TextBox { Location=new Point(20,349), Width=240, TextAlign=HorizontalAlignment.Right,
                    Text=old.Exempt.ToString("N0",CultureInfo.InvariantCulture) };
                f.Controls.Add(exempt);
                Label assumption=Caption(f,T("Other saved insurance and withholding settings are retained.", "기존 보험 가입·감면 및 원천징수 설정도 유지됩니다."),20,392);
                assumption.ForeColor=Color.DimGray;
                assumption.MaximumSize=new Size(340,0);
                Label rightTitle=Caption(right,T("Monthly deductions", "월 공제액"),18,108); rightTitle.Font=titleFont;
                string[] names={T("National pension","국민연금"),T("Health insurance","건강보험"),
                    T("Long-term care","장기요양보험"),T("Employment insurance","고용보험"),
                    T("Income tax","소득세"),T("Local income tax","지방소득세"),T("Total deductions","공제액 합계")};
                Label[] amounts=new Label[names.Length];
                for(int i=0;i<names.Length;i++)
                {
                    int y=139+i*34;
                    Label name=Caption(right,names[i],18,y);
                    if(i==names.Length-1) name.Font=titleFont;
                    amounts[i]=new Label { Location=new Point(165,y-3),Size=new Size(125,22),
                        TextAlign=ContentAlignment.MiddleRight,Text="—" };
                    if(i==names.Length-1) amounts[i].Font=titleFont;
                    right.Controls.Add(amounts[i]);
                    if(i<names.Length-1) right.Controls.Add(new Label { BackColor=Color.FromArgb(232,232,235),
                        Location=new Point(18,y+22),Size=new Size(272,1) });
                }
                Label status = new Label { Location=new Point(18,382),Size=new Size(276,40),ForeColor=Color.DimGray };
                right.Controls.Add(status);
                Button apply=new Button { Text=T("Apply","적용"),Location=new Point(125,439),Size=new Size(78,28),Enabled=false };
                Button cancel=new Button { Text=T("Cancel","취소"),Location=new Point(211,439),Size=new Size(78,28),DialogResult=DialogResult.Cancel };
                right.Controls.AddRange(new Control[]{apply,cancel});
                f.AcceptButton=apply; f.CancelButton=cancel;
                Contributions selected=null;
                EventHandler recalculate=delegate {
                    apply.Enabled=false; selected=null; totalNet.Text="—";
                    foreach(Label item in amounts) item.Text="—";
                    decimal gross, untaxed;
                    if(!TryWon(grossText,out gross) || !TryWon(exempt.Text,out untaxed))
                    {status.Text=T("Enter a valid amount in whole won.","금액을 0원 이상의 정수로 입력하세요.");return;}
                    if(children.Value>=family.Value)
                    {status.Text=T("Include children in the family count.","자녀를 포함한 부양가족 수를 입력하세요.");return;}
                    try {
                        Contributions c=new Contributions {
                            Family=(int)family.Value,Children=(int)children.Value,Exempt=untaxed,Percent=old.Percent,
                            Covered=(bool[])old.Covered.Clone(),Relief=(decimal[])old.Relief.Clone(),
                            PensionBase=old.PensionBase,MedicalBase=old.MedicalBase,EmploymentBase=old.EmploymentBase
                        };
                        PayQuote q=Quote(new SalaryProfile { Amount=gross,Period=(int)period,Options=c },DateTime.Now);
                        if(gross>0 && q.Annual==0) {status.Text=T("Set working hours in Time first.","먼저 근무 시간 탭에서 근무 시간을 설정하세요.");return;}
                        decimal[] values={q.Pension,q.Medical,q.Care,q.Employment,q.Tax,q.Local,q.Total};
                        for(int i=0;i<values.Length;i++) amounts[i].Text=Won(values[i]);
                        totalNet.Text=Won(q.NetYear/12m);
                        status.Text=q.Provisional
                            ? T("Estimate · Some rates or limits are provisional.","예상액 · 일부 요율 또는 상하한은 잠정 적용")
                            : T("Estimated monthly withholding.","월 원천징수 기준 예상액");
                        selected=c; apply.Enabled=true;
                    } catch(Exception) {status.Text=T("Check the payroll data files.","급여 계산용 데이터 파일을 확인하세요.");}
                };
                family.ValueChanged+=recalculate;
                children.ValueChanged+=recalculate;
                exempt.TextChanged+=recalculate;
                apply.Click+=delegate {if(selected!=null) f.DialogResult=DialogResult.OK;};
                recalculate(null,EventArgs.Empty);
                return f.ShowDialog(owner)==DialogResult.OK && selected!=null ? selected : old;
            }
        }

        private double GetEffectiveWorkSeconds(DateTime rangeStart, DateTime rangeEnd)
        {
            if (rangeEnd <= rangeStart) return 0.0;

            double effectiveSeconds = 0.0;
            for (DateTime date = rangeStart.Date; date <= rangeEnd.Date; date = date.AddDays(1))
            {
                if (!workDays[(int)date.DayOfWeek]) continue;

                DateTime shiftStart = date + starts[(int)date.DayOfWeek];
                DateTime shiftEnd = date + ends[(int)date.DayOfWeek];

                DateTime overlapStart = shiftStart > rangeStart ? shiftStart : rangeStart;
                DateTime overlapEnd = shiftEnd < rangeEnd ? shiftEnd : rangeEnd;
                if (overlapEnd <= overlapStart) continue;

                double workSeconds = (overlapEnd - overlapStart).TotalSeconds;
                DateTime lunchStart = date + lunchStartTime;
                DateTime lunchEnd = date + lunchEndTime;
                DateTime lunchOverlapStart = lunchStart > overlapStart ? lunchStart : overlapStart;
                DateTime lunchOverlapEnd = lunchEnd < overlapEnd ? lunchEnd : overlapEnd;
                if (lunchOverlapEnd > lunchOverlapStart)
                    workSeconds -= (lunchOverlapEnd - lunchOverlapStart).TotalSeconds;

                effectiveSeconds += Math.Max(0.0, workSeconds);
            }
            return effectiveSeconds;
        }

        private double? GetScheduledWorkRatioUntilReset(DateTime now, WindowData data)
        {
            if (!data.IsUsable(now)) return null;
            if (data.ResetsAt <= 0) return null;
            DateTime reset = DateTimeOffset.FromUnixTimeSeconds(data.ResetsAt).LocalDateTime;
            if (reset <= now) return 0.0;

            double scheduledWorkSeconds = GetEffectiveWorkSeconds(now, reset);
            double weeklyScheduledSeconds = GetEffectiveWorkSeconds(reset.AddDays(-7), reset);

            if (weeklyScheduledSeconds <= 0) return null;
            return Math.Max(0.0, Math.Min(1.0, scheduledWorkSeconds / weeklyScheduledSeconds));
        }

        private static bool[] CreateDefaultWorkDays()
        {
            // New installs: Monday to Friday.
            bool[] days = new bool[7];
            for (int d = (int)DayOfWeek.Monday; d <= (int)DayOfWeek.Friday; d++) days[d] = true;
            return days;
        }

        private static bool IsUsageFlashActive(DateTime startedUtc)
        {
            return startedUtc != DateTime.MinValue
                && (DateTime.UtcNow - startedUtc).TotalMilliseconds < UsageFlashMilliseconds;
        }

        private static Color GetUsageValueColor(DateTime startedUtc)
        {
            Color normal = Neutral(255, 255, 255);
            if (!IsUsageFlashActive(startedUtc)) return normal;
            double t = (DateTime.UtcNow - startedUtc).TotalMilliseconds / UsageFlashMilliseconds;
            t = t * t * (3.0 - 2.0 * t);
            Color warning = Color.FromArgb(255, 74, 86);
            return Color.FromArgb(
                (int)Math.Round(warning.R + (normal.R - warning.R) * t),
                (int)Math.Round(warning.G + (normal.G - warning.G) * t),
                (int)Math.Round(warning.B + (normal.B - warning.B) * t));
        }

        // Button row at the top right, right to left: 0 = close, 1 = refresh,
        // 2 = settings. Drawing and hit-testing share these rectangles.
        private static Rectangle ButtonRect(int index)
        {
            return new Rectangle(CompactWidth - 28 - index * 20, 8, 20, 22);
        }

        private static bool IsOverButton(Point logical)
        {
            return logical.Y <= 32 && logical.X >= ButtonRect(2).X - 2;
        }

        private void DrawButton(Graphics g, Rectangle rect, string text)
        {
            using (Brush brush = new SolidBrush(Neutral(150, 156, 166)))
            using (StringFormat format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                g.DrawString(text, buttonFont, brush, rect, format);
        }

        private static string FormatReset(long unixSeconds)
        {
            if (unixSeconds <= 0) return "\u2014";
            DateTime local = DateTimeOffset.FromUnixTimeSeconds(unixSeconds).LocalDateTime;
            DateTime now = DateTime.Now;
            if (local.Date == now.Date) return T("Today ", "오늘 ") + local.ToString("HH:mm");
            if (local.Date == now.Date.AddDays(1)) return T("Tomorrow ", "내일 ") + local.ToString("HH:mm");
            return local.ToString(T("MMM dd HH:mm", "M월 d일 HH:mm"), CultureInfo.InvariantCulture);
        }

        private static string FormatTimeLeft(long unixSeconds)
        {
            if (unixSeconds <= 0) return "\u2014";
            TimeSpan left = DateTimeOffset.FromUnixTimeSeconds(unixSeconds).LocalDateTime - DateTime.Now;
            if (left < TimeSpan.Zero) left = TimeSpan.Zero;
            return string.Format(CultureInfo.InvariantCulture, T("{0:00}:{1:00} left", "{0:00}:{1:00} 남음"), (int)Math.Floor(left.TotalHours), left.Minutes);
        }

        private void OnMouseDown(object sender, MouseEventArgs e)
        {
            Point logical = ToLogicalPoint(e.Location);
            if (e.Button == MouseButtons.Left && (simpleMode || (logical.Y < TabRowTop - 2 && !IsOverButton(logical))))
            {
                dragging = true;
                dragOffset = e.Location;
            }
        }

        private void OnMouseMove(object sender, MouseEventArgs e)
        {
            if (dragging) Location = new Point(Cursor.Position.X - dragOffset.X, Cursor.Position.Y - dragOffset.Y);
            else if (!simpleMode) UpdateInfoTip(ToLogicalPoint(e.Location), e.Location);
        }

        private void OnMouseUp(object sender, MouseEventArgs e)
        {
            if (!dragging) return;
            dragging = false;
            SaveLocation();
        }

        private void OnMouseClick(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            if (simpleMode) return;
            Point logical = ToLogicalPoint(e.Location);
            if (allTabRect.Contains(logical)) { SelectProvider(UsageProvider.All); return; }
            if (codexTabRect.Contains(logical)) { SelectProvider(UsageProvider.Codex); return; }
            if (claudeTabRect.Contains(logical)) { SelectProvider(UsageProvider.Claude); return; }
            if (IsOverTabRow(logical)) return;
            if (ButtonRect(2).Contains(logical)) ShowSettingsForm();
            else if (ButtonRect(1).Contains(logical)) { RefreshClaude(); RefreshUsage(); StartClaudePoll(true); }
            else if (ButtonRect(0).Contains(logical)) Hide();
            else if (status.StartsWith("Connection failed")) RefreshUsage();
        }

        private void OnMouseDoubleClick(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            Point logical = ToLogicalPoint(e.Location);
            if (!simpleMode && IsOverButton(logical)) return;
            if (!simpleMode && IsOverTabRow(logical)) return; // tab clicks must not also resize
            ToggleScale();
        }

        private Point ToLogicalPoint(Point point)
        {
            return new Point((int)(point.X / RenderScale), (int)(point.Y / RenderScale));
        }

        private void ToggleScale()
        {
            ResizeWidget(true);
            SaveLocation();
            Invalidate();
        }

        private void ResizeWidget(bool cycleScale)
        {
            Screen screen = Screen.FromControl(this);
            Rectangle area = screen.WorkingArea;
            bool anchorRight = Math.Abs(area.Right - Right) < Math.Abs(Left - area.Left);
            bool anchorBottom = Math.Abs(area.Bottom - Bottom) < Math.Abs(Top - area.Top);
            int oldRight = Right;
            int oldBottom = Bottom;

            // 1.5x -> 2x -> 1x -> 1.5x ...
            if (cycleScale)
                uiScale = uiScale < 1.25f ? 1.5f : uiScale < 1.75f ? 2f : 1f;
            ClientSize = new Size(
                (int)Math.Round(CompactWidth * RenderScale),
                (int)Math.Round(WidgetHeight * RenderScale));

            int nextX = anchorRight ? oldRight - Width : Left;
            int nextY = anchorBottom ? oldBottom - Height : Top;
            nextX = Math.Max(area.Left, Math.Min(area.Right - Width, nextX));
            nextY = Math.Max(area.Top, Math.Min(area.Bottom - Height, nextY));
            Location = new Point(nextX, nextY);
        }

        private void LoadSchedule(string[] values)
        {
            int start = (int)Math.Round(workStartTime.TotalMinutes);
            int end = start + (int)Math.Round(workHours * 60);
            if (start < 0 || end <= start || end >= 1440) { start = 540; end = 1080; }
            for (int i = 0; i < 7; i++)
            {
                starts[i] = TimeSpan.FromMinutes(start);
                ends[i] = TimeSpan.FromMinutes(end);
                if (values.Length <= 8 + i) continue;
                string[] pair = values[8 + i].Split('-');
                TimeSpan a, b;
                if (pair.Length == 2 && TimeSpan.TryParseExact(pair[0], @"hh\:mm", CultureInfo.InvariantCulture, out a)
                    && TimeSpan.TryParseExact(pair[1], @"hh\:mm", CultureInfo.InvariantCulture, out b) && a < b)
                {
                    starts[i] = a;
                    ends[i] = b;
                }
            }
        }

        private static DateTimePicker TimeInput(Control form, int x, int y, TimeSpan time, string name)
        {
            DateTimePicker input = new DateTimePicker {
                Location = new Point(x, y), Width = 82, Format = DateTimePickerFormat.Custom,
                CustomFormat = "HH:mm", ShowUpDown = true, Value = DateTime.Today + time, AccessibleName = name
            };
            form.Controls.Add(input);
            return input;
        }

        private void ShowSettingsForm()
        {
            using (Form f = new Form())
            {
                f.Text = T("Configure", "설정");
                f.Icon = Icon;
                f.Font = SystemFonts.MessageBoxFont;
                f.AutoScaleMode = AutoScaleMode.Dpi;
                f.AutoScaleDimensions = new SizeF(96, 96);
                f.ClientSize = new Size(348, 442);
                f.StartPosition = FormStartPosition.CenterParent;
                f.FormBorderStyle = FormBorderStyle.FixedDialog;
                f.MaximizeBox = f.MinimizeBox = false;
                TabControl tabs = new TabControl { Location = new Point(10, 10), Size = new Size(328, 344) };
                TabPage time = new TabPage(T("Time", "근무 시간")) { UseVisualStyleBackColor = true };
                TabPage colors = new TabPage(T("Theme", "테마")) { UseVisualStyleBackColor = true };
                tabs.TabPages.Add(time);
                tabs.TabPages.Add(colors);
                TabPage salary = new TabPage(T("Salary", "급여")) { UseVisualStyleBackColor = true };
                tabs.TabPages.Add(salary);
                TabPage alert = new TabPage(T("Alert", "알림")) { UseVisualStyleBackColor = true };
                tabs.TabPages.Add(alert);
                TabPage language = new TabPage(T("Appearance", "화면 설정")) { UseVisualStyleBackColor = true };
                tabs.TabPages.Add(language);

                // Alert: up to two thresholds on remaining usage.
                Label alertIntro = Caption(alert, T("Show a Windows notification when the remaining usage of Codex or Claude (5H or weekly) falls to the set % or below.",
                    "Codex·Claude의 5시간·주간 남은 사용량이 설정한 % 이하로 떨어지면 Windows 알림을 띄웁니다."), 14, 14);
                alertIntro.MaximumSize = new Size(290, 0);
                CheckBox[] alertBoxes = new CheckBox[2];
                NumericUpDown[] alertValues = new NumericUpDown[2];
                for (int i = 0; i < 2; i++)
                {
                    int y = 72 + 36 * i;
                    alertBoxes[i] = new CheckBox { Text = T("Alert ", "알림 ") + (i + 1).ToString(CultureInfo.InvariantCulture),
                        Location = new Point(16, y + 2), AutoSize = true, Checked = alertOn[i] };
                    alert.Controls.Add(alertBoxes[i]);
                    alertValues[i] = Number(alert, 120, y, 60, 1, 99, alertPercent[i], 0);
                    alertValues[i].AccessibleName = alertBoxes[i].Text + " %";
                    Caption(alert, T("% left or less", "% 이하로 남으면"), 186, y + 3);
                    int index = i;
                    alertValues[i].Enabled = alertBoxes[i].Checked;
                    alertBoxes[i].CheckedChanged += delegate { alertValues[index].Enabled = alertBoxes[index].Checked; };
                }
                Label alertNote = Caption(alert, T("Each window alerts once per threshold until it resets. Hidden providers do not alert.",
                    "같은 기준으로는 초기화될 때까지 한 번만 알립니다. 숨긴 AI는 알리지 않습니다."), 14, 150);
                alertNote.MaximumSize = new Size(290, 0);
                Button alertTest = new Button { Text = T("Test notification", "알림 미리 보기"), Location = new Point(16, 200), Size = new Size(150, 28) };
                alertTest.Click += delegate {
                    try { tray.ShowBalloonTip(5000, T("Usage alert", "사용량 알림"),
                        T("Codex 5H: 30% left (alert at 30%)", "Codex 5시간: 30% 남음 (알림 기준 30%)"), ToolTipIcon.Warning); }
                    catch (Exception) { }
                };
                alert.Controls.Add(alertTest);

                // Appearance: what the ALL view shows, then the display language at the bottom.
                Caption(language, T("Show", "표시할 AI와 줄"), 14, 12);
                CheckBox codexShow = new CheckBox { Text = "Codex", Location = new Point(16, 34), AutoSize = true, Checked = showCodex };
                CheckBox codexFiveShow = new CheckBox { Text = T("5H", "5시간"), Location = new Point(120, 34), AutoSize = true, Checked = showCodexFive };
                CheckBox codexWeekShow = new CheckBox { Text = T("Weekly", "주간"), Location = new Point(200, 34), AutoSize = true, Checked = showCodexWeek };
                CheckBox claudeShow = new CheckBox { Text = "Claude", Location = new Point(16, 58), AutoSize = true, Checked = showClaude };
                CheckBox claudeFiveShow = new CheckBox { Text = T("5H", "5시간"), Location = new Point(120, 58), AutoSize = true, Checked = showClaudeFive };
                CheckBox claudeWeekShow = new CheckBox { Text = T("Weekly", "주간"), Location = new Point(200, 58), AutoSize = true, Checked = showClaudeWeek };
                Caption(language, T("Bar lines", "막대 선"), 14, 90);
                CheckBox timeLineShow = new CheckBox { Text = T("White line (time to reset)", "흰 선 (초기화까지 남은 시간)"), Location = new Point(16, 110), AutoSize = true, Checked = showTimeLine };
                CheckBox workLineShow = new CheckBox { Text = T("Yellow line (work time left)", "노란 선 (남은 근무시간)"), Location = new Point(16, 132), AutoSize = true, Checked = showWorkLine };
                Caption(language, T("Right column", "오른쪽 정보"), 14, 162);
                CheckBox timeLeftShow = new CheckBox { Text = T("Time left", "남은 시간"), Location = new Point(16, 182), AutoSize = true, Checked = showTimeLeft };
                CheckBox resetShow = new CheckBox { Text = T("Reset time", "초기화 시각"), Location = new Point(150, 182), AutoSize = true, Checked = showResetTime };
                language.Controls.AddRange(new Control[] { codexShow, codexFiveShow, codexWeekShow, claudeShow, claudeFiveShow, claudeWeekShow,
                    timeLineShow, workLineShow, timeLeftShow, resetShow });
                EventHandler providerRows = delegate {
                    codexFiveShow.Enabled = codexWeekShow.Enabled = codexShow.Checked;
                    claudeFiveShow.Enabled = claudeWeekShow.Enabled = claudeShow.Checked;
                };
                codexShow.CheckedChanged += providerRows;
                claudeShow.CheckedChanged += providerRows;
                providerRows(null, EventArgs.Empty);

                string languageLabel = T("Display language", "표시 언어");
                Caption(language, languageLabel, 14, 216);
                ComboBox languages = new ComboBox {
                    AccessibleName = languageLabel, Location = new Point(16, 236), Width = 284,
                    DropDownStyle = ComboBoxStyle.DropDownList
                };
                languages.Items.AddRange(new string[] { "English", "한국어" });
                languages.SelectedIndex = korean ? 1 : 0;
                language.Controls.Add(languages);
                Label languageHint = Caption(language, "", 14, 266);
                languageHint.MaximumSize = new Size(290, 0);
                EventHandler previewLanguage = delegate {
                    languageHint.Text = languages.SelectedIndex == 1
                        ? "저장하면 위젯과 설정이 한국어로 표시됩니다."
                        : "Save to use English in the widget and settings.";
                };
                languages.SelectedIndexChanged += previewLanguage;
                previewLanguage(null, EventArgs.Empty);

                SalaryProfile current=salaryProfile;
                Contributions options=current.Options ?? new Contributions();
                bool automatic=current.AutoRate;
                bool updatingRate=false;
                CheckBox enablePay=new CheckBox { Text=T("Enable", "급여 표시"),Checked=current.Enabled,Location=new Point(16,12),AutoSize=true };
                salary.Controls.Add(enablePay);
                Label perLabel=Caption(salary,T("Per", "급여 단위"),14,48);
                ComboBox per=new ComboBox { Location=new Point(114,44),Width=186,DropDownStyle=ComboBoxStyle.DropDownList };
                per.Items.AddRange(korean ? new string[] { "시급", "일급", "월급", "연봉" } : Enum.GetNames(typeof(PayPeriod))); per.SelectedIndex=current.Period;
                Label won=Caption(salary,T("\u20A9  Gross", "₩  세전 금액"),14,80);
                TextBox pay=new TextBox { Location=new Point(114,77),Width=186,TextAlign=HorizontalAlignment.Right,
                    Text=current.Amount.ToString("N0",CultureInfo.InvariantCulture),MaxLength=32 };
                pay.Enter+=delegate { pay.SelectAll(); };
                CheckBox tax = new CheckBox { Text=T("Show net pay", "세후로 표시"), Location=new Point(16,113),
                    AutoSize=true, Checked=current.Net };
                Label rateLabel = Caption(salary, T("Tax rate (%)", "공제율 (%)"), 14, 147);
                TextBox rate = new TextBox { Location=new Point(114,144), Width=99, TextAlign=HorizontalAlignment.Right,
                    AccessibleName=rateLabel.Text, ImeMode=ImeMode.Disable,
                    Text=current.TaxRate.GetValueOrDefault().ToString("0.##",CultureInfo.InvariantCulture) };
                rate.Enter += delegate { rate.SelectAll(); };
                Button detail = new Button { Text=T("Detail...", "상세..."), Location=new Point(220,141), Size=new Size(80,27) };
                salary.Controls.Add(detail);
                Action calculateRate = delegate {
                    decimal amount;
                    if (!TryWon(pay.Text, out amount)) return;
                    try {
                        PayQuote q=Quote(new SalaryProfile {Period=per.SelectedIndex, Amount=amount, Options=options}, DateTime.Now);
                        updatingRate=true;
                        rate.Text=Math.Min(100m,Math.Max(0m,q.Deduction*100m)).ToString("0.00",CultureInfo.InvariantCulture);
                    } catch (Exception) {
                        MessageBox.Show(f,T("Unable to calculate. Check payroll data.", "계산할 수 없습니다. 급여 데이터를 확인하세요."));
                    } finally {updatingRate=false;}
                };
                detail.Click += delegate {
                    Contributions selected=EditContributions(f,options,pay.Text,(PayPeriod)per.SelectedIndex);
                    if (!Object.ReferenceEquals(selected,options)) {options=selected;automatic=true;calculateRate();}
                };
                bool normalizingRate=false;
                rate.TextChanged += delegate {
                    if (normalizingRate) return;
                    if (!updatingRate) automatic=false;
                    string normalized = SalaryProfile.NormalizeRate(rate.Text);
                    if (normalized != rate.Text)
                    {
                        int start=rate.SelectionStart, length=rate.SelectionLength;
                        normalizingRate=true;
                        try { rate.Text=normalized; rate.Select(start,length); }
                        finally { normalizingRate=false; }
                    }
                };
                pay.TextChanged += delegate { if (automatic) calculateRate(); };
                per.SelectedIndexChanged += delegate { if (automatic) calculateRate(); };
                if (automatic) calculateRate();

                Label startLabel=Caption(salary,T("Since", "누적 기준"),14,181);
                ComboBox since=new ComboBox { Location=new Point(114,178),Width=186,DropDownStyle=ComboBoxStyle.DropDownList };
                // Saved values: 0 year, 1 work start, 2 custom, 3 month, 4 week.
                // Shown as year, month, week, work start, custom.
                int[] sinceOrder={0,3,4,1,2};
                since.Items.AddRange(new string[]{T("Start of year", "연초부터"),T("Start of month", "월초부터"),T("Start of week", "주초부터"),T("Work start", "출근 시부터"),T("Custom", "직접 지정")});
                since.SelectedIndex=Math.Max(0,Array.IndexOf(sinceOrder,current.Since));
                var custom=new DateTimePicker { Location=new Point(114,211),Width=186,Format=DateTimePickerFormat.Custom,
                    CustomFormat="yyyy-MM-dd  HH:mm:ss",MinDate=new DateTime(2025,1,1),ShowUpDown=true,Value=new DateTime(current.Custom) };
                var when=Caption(salary,T("Start time", "시작 일시"),14,215);
                Label summary=new Label { Location=new Point(14,254),Size=new Size(290,54) };
                salary.Controls.AddRange(new Control[]{per,pay,tax,rate,since,custom,summary});
                string rateError = T("Enter 0 to 100 with up to two decimal places.", "공제율은 0~100 사이로 소수점 두 자리까지 입력하세요.");
                EventHandler updatePay=delegate {
                    perLabel.Enabled=per.Enabled=won.Enabled=pay.Enabled=tax.Enabled=
                        startLabel.Enabled=since.Enabled=enablePay.Checked;
                    rateLabel.Enabled=rate.Enabled=detail.Enabled=enablePay.Checked && tax.Checked;
                    custom.Enabled=when.Enabled=enablePay.Checked && sinceOrder[since.SelectedIndex]==2;
                    if (!enablePay.Checked) { summary.Text=""; return; }
                    decimal amount, percent;
                    if (!TryWon(pay.Text,out amount)) {
                        summary.Text=T("Enter a non-negative amount in whole won.", "금액은 0원 이상 정수로 입력하세요."); return;
                    }
                    if (!SalaryProfile.TryRate(rate.Text, out percent) && tax.Checked) {
                        summary.Text=rateError; return;
                    }
                    var sample = new SalaryProfile { Period=per.SelectedIndex, Amount=amount, TaxRate=percent };
                    int year = DateTime.Now.Year;
                    decimal annual = AnnualPay(sample,year);
                    decimal shown = tax.Checked ? sample.AfterTax(amount) : amount;
                    // Per second of scheduled work (lunch excluded), the rate the widget accrues at.
                    double yearWork = GetEffectiveWorkSeconds(new DateTime(year, 1, 1), new DateTime(year + 1, 1, 1));
                    decimal perSecond = yearWork > 0 ? (tax.Checked ? sample.AfterTax(annual) : annual) / (decimal)yearWork : 0m;
                    string basis = tax.Checked ? T("Net pay", "세후 금액") : T("Gross pay", "세전 금액");
                    summary.Text = string.Format(CultureInfo.InvariantCulture,
                        T("{0}   {1} / {2}\r\n{3:N4} KRW per work second", "{0}   {1} / {2}\r\n근무 1초당 {3:N4}원"),
                        basis, Won(shown), PayUnit((PayPeriod)per.SelectedIndex), perSecond);
                };
                rate.TextChanged+=updatePay;
                enablePay.CheckedChanged+=updatePay;
                tax.CheckedChanged+=updatePay;
                pay.TextChanged+=updatePay;
                per.SelectedIndexChanged+=updatePay;
                since.SelectedIndexChanged+=updatePay;
                salary.Enter+=updatePay;
                updatePay(null,EventArgs.Empty);

                f.Controls.Add(tabs);
                time.Controls.Add(new Label { Text = T("Work Day", "근무 요일"), Location = new Point(14, 12), AutoSize = true });
                time.Controls.Add(new Label { Text = T("Start", "출근"), Location = new Point(126, 12), AutoSize = true });
                time.Controls.Add(new Label { Text = T("End", "퇴근"), Location = new Point(218, 12), AutoSize = true });
                CheckBox[] days = new CheckBox[7];
                DateTimePicker[] from = new DateTimePicker[7], to = new DateTimePicker[7];
                for (int row = 0; row < 7; row++)
                {
                    int d = (row + 1) % 7;
                    int y = 36 + 29 * row;
                    string name = korean ? KoreanCulture.DateTimeFormat.GetDayName((DayOfWeek)d) : ((DayOfWeek)d).ToString();
                    days[d] = new CheckBox { Text = name, AutoSize = true, Location = new Point(16, y + 2), Checked = workDays[d] };
                    time.Controls.Add(days[d]);
                    from[d] = TimeInput(time, 128, y, starts[d], name + T(" start", " 출근"));
                    to[d] = TimeInput(time, 220, y, ends[d], name + T(" end", " 퇴근"));
                    from[d].Enabled = to[d].Enabled = days[d].Checked;
                    days[d].CheckedChanged += delegate { from[d].Enabled = to[d].Enabled = days[d].Checked; };
                }
                Font todayFont = new Font(f.Font, FontStyle.Bold);
                System.Windows.Forms.Timer todayTimer = new System.Windows.Forms.Timer { Interval = 30000 };
                DayOfWeek markedDay = (DayOfWeek)(-1);
                EventHandler markToday = delegate {
                    DayOfWeek today = DateTime.Now.DayOfWeek;
                    if (today == markedDay) return;
                    markedDay = today;
                    for (int d = 0; d < days.Length; d++)
                        days[d].Font = d == (int)today ? todayFont : f.Font;
                };
                todayTimer.Tick += markToday;
                f.Disposed += delegate { todayTimer.Dispose(); todayFont.Dispose(); };
                markToday(null, EventArgs.Empty);
                todayTimer.Start();
                time.Controls.Add(new Label { BorderStyle = BorderStyle.Fixed3D, Location = new Point(16, 244), Size = new Size(286, 2) });
                time.Controls.Add(new Label { Text = T("Lunch Start:", "점심 시작"), Location = new Point(14, 258), AutoSize = true });
                time.Controls.Add(new Label { Text = T("Lunch End:", "점심 종료"), Location = new Point(14, 287), AutoSize = true });
                TextBox lunchA = new TextBox { Location = new Point(128, 255), Width = 82, Text = lunchStartTime.ToString(@"hh\:mm") };
                TextBox lunchB = new TextBox { Location = new Point(128, 284), Width = 82, Text = lunchEndTime.ToString(@"hh\:mm") };
                Button save = new Button { Text = T("Save", "저장"), Location = new Point(162, 398), Size = new Size(82, 28) };
                Button cancel = new Button { Text = T("Cancel", "취소"), Location = new Point(254, 398), Size = save.Size, DialogResult = DialogResult.Cancel };
                time.Controls.AddRange(new Control[] { lunchA, lunchB });
                Button bg = AddSwatch(colors, T("Background", "배경색"), 22, widgetBackground);
                Button codex = AddSwatch(colors, T("Codex Theme", "Codex 테마색"), 74, CodexTabAccent);
                Button claudeColor = AddSwatch(colors, T("Claude Theme", "Claude 테마색"), 126, ClaudeTabAccent);
                ComboBox picker = AddFontPicker(colors, bg);
                Button defaults = new Button { Text = T("Restore Defaults", "기본값 복원"), Location = new Point(152, 268), Size = new Size(146, 30) };
                defaults.Click += delegate {
                    picker.SelectedItem = DefaultWidgetTypeface;
                    SetSwatch(bg, DefaultBackground);
                    SetSwatch(codex, DefaultCodex);
                    SetSwatch(claudeColor, DefaultClaude);
                };
                colors.Controls.Add(defaults);
                f.Controls.AddRange(new Control[] { save, cancel });
                f.AcceptButton = save;
                f.CancelButton = cancel;
                save.Click += delegate {
                    TimeSpan a, b;
                    if (!TimeSpan.TryParseExact(lunchA.Text, @"hh\:mm", CultureInfo.InvariantCulture, out a)
                        || !TimeSpan.TryParseExact(lunchB.Text, @"hh\:mm", CultureInfo.InvariantCulture, out b) || a >= b)
                    {
                        tabs.SelectedTab = time; lunchA.Focus();
                        MessageBox.Show(f, T("Enter lunch times in HH:mm format with start before end.", "점심 시간을 HH:mm 형식으로 입력하세요. 종료 시각은 시작 시각보다 늦어야 합니다."));
                        return;
                    }
                    for (int d = 0; d < 7; d++)
                        if (days[d].Checked && from[d].Value.TimeOfDay >= to[d].Value.TimeOfDay)
                        {
                            tabs.SelectedTab = time;
                            MessageBox.Show(f, days[d].Text + T(" must end after it starts on the same day.", " 퇴근 시각은 같은 날의 출근 시각보다 늦어야 합니다."));
                            to[d].Focus();
                            return;
                        }
                    decimal amount;
                    if (!TryWon(pay.Text,out amount))
                    {
                        tabs.SelectedTab=salary;
                        MessageBox.Show(f,T("Enter a non-negative amount in whole won (up to 12 digits).", "금액은 0원 이상, 최대 12자리의 정수로 입력하세요."));
                        pay.Focus(); return;
                    }
                    decimal percent;
                    if (!SalaryProfile.TryRate(rate.Text, out percent))
                    {
                        if (rate.Enabled)
                        {
                            tabs.SelectedTab=salary;
                            MessageBox.Show(f,rateError);
                            rate.Focus(); rate.SelectAll(); return;
                        }
                        percent=current.TaxRate.GetValueOrDefault();
                    }
                    DateTime changed=DateTime.Now;
                    RefreshLedger(changed);
                    var updated=new SalaryProfile { Enabled=enablePay.Checked, Amount=amount, Net=tax.Checked,
                        Period=per.SelectedIndex, Since=sinceOrder[since.SelectedIndex], Custom=custom.Value.Ticks,
                        TaxRate=percent, Options=options, AutoRate=automatic, History=new List<PaySlice>(salaryProfile.History) };
                    var oldDays=(bool[])workDays.Clone();
                    var oldStarts=(TimeSpan[])starts.Clone();
                    var oldEnds=(TimeSpan[])ends.Clone();
                    TimeSpan oldLunchA=lunchStartTime,oldLunchB=lunchEndTime;
                    for (int d = 0; d < 7; d++)
                    {
                        workDays[d] = days[d].Checked;
                        if (from[d].Value.TimeOfDay >= to[d].Value.TimeOfDay) continue;
                        starts[d] = from[d].Value.TimeOfDay;
                        ends[d] = to[d].Value.TimeOfDay;
                    }
                    lunchStartTime = a;
                    lunchEndTime = b;
                    try {
                        if(updated.Enabled) UpdateLedger(updated,changed);
                        protectedSalary=ProtectSalary(updated);
                    }
                    catch(Exception) {
                        oldDays.CopyTo(workDays,0);oldStarts.CopyTo(starts,0);oldEnds.CopyTo(ends,0);
                        lunchStartTime=oldLunchA;lunchEndTime=oldLunchB;
                        tabs.SelectedTab=salary;
                        MessageBox.Show(f,T("Could not save pay settings. Check Windows account protection.", "급여 설정을 저장할 수 없습니다. Windows 계정 보호 설정을 확인하세요."));
                        return;
                    }
                    salaryProfile=updated;
                    nextBoundary=NextYear(changed);
                    salaryError=false;
                    if (korean != (languages.SelectedIndex == 1))
                    {
                        korean = languages.SelectedIndex == 1;
                        activeTypeface = null;
                        previousLeaveText = currentLeaveText = "";
                        HideInfoTip();
                        Text = T("Codex Usage", "Codex 사용량");
                        UpdateTrayText();
                    }
                    for (int i = 0; i < 2; i++)
                    {
                        alertOn[i] = alertBoxes[i].Checked;
                        alertPercent[i] = (int)alertValues[i].Value;
                    }
                    alertFired.Clear();   // new thresholds are checked afresh
                    showCodex = codexShow.Checked; showClaude = claudeShow.Checked;
                    showCodexFive = codexFiveShow.Checked; showCodexWeek = codexWeekShow.Checked;
                    showClaudeFive = claudeFiveShow.Checked; showClaudeWeek = claudeWeekShow.Checked;
                    showTimeLine = timeLineShow.Checked; showWorkLine = workLineShow.Checked;
                    showTimeLeft = timeLeftShow.Checked; showResetTime = resetShow.Checked;
                    // The tab of a hidden provider disappears; leave its view for ALL.
                    if ((provider == UsageProvider.Codex && !showCodex) || (provider == UsageProvider.Claude && !showClaude))
                        provider = UsageProvider.All;
                    codexSectionRect = claudeSectionRect = Rectangle.Empty;
                    HideInfoTip();
                    ResizeWidget(false);
                    CheckAlerts();
                    SetTypeface((string)picker.SelectedItem);
                    ApplyColors(bg.BackColor, codex.BackColor, claudeColor.BackColor);
                    if (!SaveLocation())
                        MessageBox.Show(f, T("Changes are in memory only. Check free disk space and save again.",
                            "변경 사항이 현재 실행 중인 위젯에만 적용됐습니다. 디스크 여유 공간을 확인한 뒤 다시 저장하세요."));
                    Invalidate();
                    f.DialogResult = DialogResult.OK;
                };
                f.ShowDialog(this);
            }
        }

        private void ToggleVisible()
        {
            if (Visible) Hide();
            else { Show(); WindowState = FormWindowState.Normal; Activate(); }
        }

        private void OnFormClosing(object sender, FormClosingEventArgs e)
        {
            SaveLocation();
            tray.Visible = false;
            tray.Dispose();
        }

        private static string SettingsPath()
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CodexUsageWidget");
            Directory.CreateDirectory(dir);
            return Path.Combine(dir, "position.txt");
        }

        private Point LoadLocation()
        {
            try
            {
                string[] values = File.ReadAllText(SettingsPath()).Split(',');
                Point saved = new Point(int.Parse(values[0]), int.Parse(values[1]));
                if (values.Length >= 4)
                {
                    TimeSpan.TryParse(values[2], out workStartTime);
                    double.TryParse(values[3], NumberStyles.Any, CultureInfo.InvariantCulture, out workHours);
                }
                if (values.Length >= 5)
                {
                    for (int i = 0; i < workDays.Length; i++) workDays[i] = false;
                    string[] savedDays = values[4].Split('|');
                    foreach (string savedDay in savedDays)
                    {
                        int dayIndex;
                        if (int.TryParse(savedDay, out dayIndex) && dayIndex >= 0 && dayIndex < workDays.Length)
                            workDays[dayIndex] = true;
                    }
                }
                if (values.Length >= 7)
                {
                    TimeSpan savedLunchStart;
                    TimeSpan savedLunchEnd;
                    if (TimeSpan.TryParseExact(values[5], @"hh\:mm", CultureInfo.InvariantCulture, out savedLunchStart)
                        && TimeSpan.TryParseExact(values[6], @"hh\:mm", CultureInfo.InvariantCulture, out savedLunchEnd)
                        && savedLunchStart < savedLunchEnd)
                    {
                        lunchStartTime = savedLunchStart;
                        lunchEndTime = savedLunchEnd;
                    }
                }
                if (values.Length >= 8)
                {
                    string savedView = values[7].Trim().ToLowerInvariant();
                    if (savedView == "codex") provider = UsageProvider.Codex;
                    else if (savedView == "claude") provider = UsageProvider.Claude;
                    else provider = UsageProvider.All;
                }
                LoadSchedule(values);
                korean = values.Length > 20 && values[20].Trim() == "ko";
                simpleMode = false;   // simple mode was removed
                if (values.Length > 23)
                {
                    string flags = values[23].Trim();
                    Func<int, bool> on = i => i >= flags.Length || flags[i] != '0';
                    showCodex = on(0); showClaude = on(1);
                    showCodexFive = on(2); showCodexWeek = on(3); showClaudeFive = on(4); showClaudeWeek = on(5);
                    showTimeLine = on(6); showWorkLine = on(7); showTimeLeft = on(8); showResetTime = on(9);
                }
                if ((provider == UsageProvider.Codex && !showCodex) || (provider == UsageProvider.Claude && !showClaude))
                    provider = UsageProvider.All;
                if (values.Length > 24)
                {
                    string[] a = values[24].Split('|');
                    for (int i = 0; i < 2 && 2 * i + 1 < a.Length; i++)
                    {
                        int pct;
                        alertOn[i] = a[2 * i] == "1";
                        if (int.TryParse(a[2 * i + 1], NumberStyles.Integer, CultureInfo.InvariantCulture, out pct) && pct >= 1 && pct <= 99)
                            alertPercent[i] = pct;
                    }
                }
                if (values.Length > 19 && values[19].Length > 0) LoadSalary(values[19]);
                string savedFace = values.Length > 18 && values[18].Trim().Length > 0
                    ? Uri.UnescapeDataString(values[18].Trim()) : LegacyTypeface;
                fontDefaultApplied = values.Length > 22 && values[22].Trim() == FontDefaultMarker;
                // The first run after installing this version moves the profile to Pretendard GOV
                // once. A face chosen and saved after that is kept on every later run.
                if (!fontDefaultApplied && pretendardLoaded)
                {
                    typeface = PretendardTypeface;
                    fontDefaultApplied = fontDefaultMigrated = true;
                }
                else typeface = savedFace;
                ApplyColors(ReadColor(values, 15, DefaultBackground), ReadColor(values, 16, DefaultCodex), ReadColor(values, 17, DefaultClaude));
                foreach (Screen screen in Screen.AllScreens)
                    if (screen.WorkingArea.IntersectsWith(new Rectangle(saved, ClientSize))) return saved;
            }
            catch { }
            Rectangle area = Screen.PrimaryScreen.WorkingArea;
            return new Point(area.Right - ClientSize.Width - 20, area.Bottom - ClientSize.Height - 20);
        }

        private bool SaveLocation()
        {
            try {
                StringBuilder savedDays = new StringBuilder();
                for (int i = 0; i < workDays.Length; i++)
                {
                    if (!workDays[i]) continue;
                    if (savedDays.Length > 0) savedDays.Append('|');
                    savedDays.Append(i.ToString(CultureInfo.InvariantCulture));
                }
                string data = string.Format(CultureInfo.InvariantCulture, "{0},{1},{2},{3},{4},{5},{6},{7}", Location.X, Location.Y, workStartTime.ToString(), workHours.ToString(CultureInfo.InvariantCulture), savedDays.ToString(), lunchStartTime.ToString(@"hh\:mm"), lunchEndTime.ToString(@"hh\:mm"), provider.ToString().ToLowerInvariant());
                for (int i = 0; i < 7; i++)
                    data += "," + starts[i].ToString(@"hh\:mm") + "-" + ends[i].ToString(@"hh\:mm");
                data += "," + Hex(widgetBackground) + "," + Hex(CodexTabAccent) + "," + Hex(ClaudeTabAccent);
                data += "," + Uri.EscapeDataString(typeface);
                // Keep the salary slot even when empty so legacy field indices stay stable.
                data += "," + protectedSalary + "," + (korean ? "ko" : "en") + "," + (simpleMode ? "1" : "0");
                data += "," + (fontDefaultApplied || pretendardLoaded ? FontDefaultMarker : "");
                bool[] flagValues = { showCodex, showClaude, showCodexFive, showCodexWeek, showClaudeFive, showClaudeWeek,
                    showTimeLine, showWorkLine, showTimeLeft, showResetTime };
                StringBuilder flagText = new StringBuilder();
                foreach (bool flag in flagValues) flagText.Append(flag ? '1' : '0');
                data += "," + flagText.ToString();
                data += "," + string.Format(CultureInfo.InvariantCulture, "{0}|{1}|{2}|{3}",
                    alertOn[0] ? "1" : "0", alertPercent[0], alertOn[1] ? "1" : "0", alertPercent[1]);
                // A failed write (e.g. a full drive) must not truncate the previous settings.
                string path = SettingsPath();
                string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    File.WriteAllText(temp, data);
                    if (File.Exists(path)) File.Replace(temp, path, null);
                    else File.Move(temp, path);
                }
                finally { if (File.Exists(temp)) File.Delete(temp); }
                return true;
            } catch { return false; }
        }

        // Text smoothing for everything except the clock/flap panels (which are
        // rendered at 4x and scaled down). CODEX_USAGE_WIDGET_TEXT_HINT =
        // aa | gridfit | cleartype lets other modes be previewed.
        private static readonly TextRenderingHint MainTextHint = ResolveTextHint();

        private static TextRenderingHint ResolveTextHint()
        {
            string value = (Environment.GetEnvironmentVariable("CODEX_USAGE_WIDGET_TEXT_HINT") ?? "").Trim().ToLowerInvariant();
            if (value == "gridfit") return TextRenderingHint.AntiAliasGridFit;
            if (value == "cleartype") return TextRenderingHint.ClearTypeGridFit;
            if (value == "aa") return TextRenderingHint.AntiAlias;
            // Default: ClearType with grid fitting, the sharpest for the thin
            // Saira Condensed Light at small sizes.
            return TextRenderingHint.ClearTypeGridFit;
        }

        // A font loaded from a file (not installed in Windows), if any.
        private static PrivateFontCollection privateFonts;
        private static FontFamily privateFontFamily;

        // Bundled widget font (SIL OFL), loaded from the "fonts" folder next to the
        // exe without installing it in Windows.
        // (Other candidate .ttf files are kept in the folder as alternatives.)
        private const string BundledFontFile = "SairaCondensed-Light.ttf";

        // Font order: CODEX_USAGE_WIDGET_FONT_FILE (preview) -> CODEX_USAGE_WIDGET_FONT
        // (installed family, preview) -> bundled Saira Condensed -> HUMobydick -> Segoe UI.
        private static string ResolveWidgetFontName()
        {
            string wanted = Environment.GetEnvironmentVariable("CODEX_USAGE_WIDGET_FONT");
            string loaded = LoadPrivateFont(Environment.GetEnvironmentVariable("CODEX_USAGE_WIDGET_FONT_FILE"), wanted);
            if (loaded != null) return loaded;
            try
            {
                using (InstalledFontCollection fonts = new InstalledFontCollection())
                {
                    if (!string.IsNullOrEmpty(wanted))
                        foreach (FontFamily family in fonts.Families)
                            if (string.Equals(family.Name, wanted, StringComparison.OrdinalIgnoreCase))
                                return family.Name;
                }
            }
            catch { }
            try
            {
                string bundled = Path.Combine(Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), "fonts"), BundledFontFile);
                loaded = LoadPrivateFont(bundled, null);
                if (loaded != null) return loaded;
            }
            catch { }
            try
            {
                using (InstalledFontCollection fonts = new InstalledFontCollection())
                {
                    foreach (FontFamily family in fonts.Families)
                    {
                        if (family.Name.IndexOf("HUMobydick", StringComparison.OrdinalIgnoreCase) >= 0)
                            return family.Name;
                    }
                }
            }
            catch { }
            return "Segoe UI";
        }

        private static string LoadPrivateFont(string file, string wantedName)
        {
            try
            {
                if (string.IsNullOrEmpty(file) || !File.Exists(file)) return null;
                PrivateFontCollection collection = new PrivateFontCollection();
                collection.AddFontFile(file);
                if (collection.Families.Length == 0) return null;
                FontFamily chosen = collection.Families[0];
                foreach (FontFamily family in collection.Families)
                    if (string.Equals(family.Name, wantedName, StringComparison.OrdinalIgnoreCase))
                        chosen = family;
                privateFonts = collection;
                privateFontFamily = chosen;
                return chosen.Name;
            }
            catch { return null; }
        }

        private const string BundledSmallFontFile = "SairaCondensed-Regular.ttf";
        private static PrivateFontCollection smallTextFonts;

        private static FontFamily ResolveSmallTextFamily()
        {
            try
            {
                // Only together with the bundled main font (not during previews).
                if (privateFontFamily == null || widgetFontName != privateFontFamily.Name) return null;
                if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CODEX_USAGE_WIDGET_FONT_FILE"))) return null;
                string file = Path.Combine(Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), "fonts"), BundledSmallFontFile);
                if (!File.Exists(file)) return null;
                smallTextFonts = new PrivateFontCollection();
                smallTextFonts.AddFontFile(file);
                return smallTextFonts.Families.Length > 0 ? smallTextFonts.Families[0] : null;
            }
            catch { return null; }
        }

        private static Font SmallTextFont(float size)
        {
            if (smallTextFamily != null)
            {
                try { return new Font(smallTextFamily, size, FontStyle.Regular, GraphicsUnit.Point); }
                catch { }
            }
            return WidgetFont(size, FontStyle.Regular);
        }

        private static Font WidgetFont(float size, FontStyle style)
        {
            try
            {
                if (privateFontFamily != null && widgetFontName == privateFontFamily.Name)
                    return new Font(privateFontFamily, size, style, GraphicsUnit.Point);
                return new Font(widgetFontName, size, style, GraphicsUnit.Point);
            }
            catch
            {
                return new Font("Segoe UI", size, style, GraphicsUnit.Point);
            }
        }

        private static GraphicsPath RoundedRect(Rectangle bounds, int radius)
        {
            int d = radius * 2;
            GraphicsPath path = new GraphicsPath();
            path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
            path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
            path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
            path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
    }

    internal enum UsageProvider { All, Codex, Claude }

    internal sealed class WindowData
    {
        internal readonly string Label;
        internal readonly int Remaining;          // Codex display value (whole percent)
        internal readonly double RemainingExact;  // 100 - used, clamped to 0..100
        internal readonly bool HasValue;
        internal readonly long ResetsAt;
        internal readonly int DurationMins;
        internal readonly long ReceivedAt;        // Claude: when Claude Code delivered it (unix s)
        // Claude: once ResetsAt has passed the stored value is no longer current, and
        // the next value is unknown until Claude Code sends one. Never assume 0% used.
        internal readonly bool UnknownAfterReset;
        private readonly bool wholePercent;

        internal WindowData(string label, int used, long resetsAt, int durationMins)
        {
            Label = label;
            Remaining = Math.Max(0, Math.Min(100, 100 - used));
            RemainingExact = Remaining;
            HasValue = true;
            ResetsAt = resetsAt;
            DurationMins = durationMins;
            wholePercent = true;
        }

        private WindowData(string label, double? usedPercentage, long resetsAt, int durationMins, long receivedAt)
        {
            Label = label;
            HasValue = usedPercentage.HasValue;
            RemainingExact = HasValue ? Math.Max(0.0, Math.Min(100.0, 100.0 - usedPercentage.Value)) : 0.0;
            Remaining = (int)Math.Round(RemainingExact);
            ResetsAt = HasValue ? resetsAt : 0;
            DurationMins = durationMins;
            ReceivedAt = HasValue ? receivedAt : 0;
            UnknownAfterReset = true;
        }

        internal static WindowData ClaudeMissing(string label, int durationMins)
        {
            return new WindowData(label, null, 0, durationMins, 0);
        }

        internal static WindowData Claude(string label, double usedPercentage, long resetsAt, int durationMins, long receivedAt)
        {
            return new WindowData(label, usedPercentage, resetsAt, durationMins, receivedAt);
        }

        internal bool IsAwaitingAfterReset(DateTime now)
        {
            return UnknownAfterReset && HasValue && ResetsAt > 0
                && DateTimeOffset.FromUnixTimeSeconds(ResetsAt).LocalDateTime <= now;
        }

        // Claude only: a usable value that Claude Code delivered long ago (no CLI
        // response since). Still shown, but dimmed so it does not look current.
        internal static readonly TimeSpan StaleAfter = TimeSpan.FromMinutes(30);

        internal bool IsStale(DateTime now)
        {
            if (!UnknownAfterReset || ReceivedAt <= 0 || !IsUsable(now)) return false;
            return now - DateTimeOffset.FromUnixTimeSeconds(ReceivedAt).LocalDateTime > StaleAfter;
        }

        internal bool IsUsable(DateTime now)
        {
            if (!HasValue) return false;
            if (UnknownAfterReset && (ResetsAt <= 0 || IsAwaitingAfterReset(now))) return false;
            return true;
        }

        internal string FormatRemaining(DateTime now)
        {
            if (wholePercent) return Remaining + "%";
            return IsUsable(now) ? FormatRemainingRaw() : "\u2014";
        }

        internal string FormatRemainingRaw()
        {
            if (!HasValue) return "\u2014";
            if (wholePercent || Math.Abs(RemainingExact - Math.Round(RemainingExact)) < 0.05)
                return Math.Round(RemainingExact).ToString("0", CultureInfo.InvariantCulture) + "%";
            return RemainingExact.ToString("0.0", CultureInfo.InvariantCulture) + "%";
        }

        internal double TimeRemainingFraction()
        {
            if (ResetsAt <= 0 || DurationMins <= 0) return 0;
            double minutes = (DateTimeOffset.FromUnixTimeSeconds(ResetsAt).LocalDateTime - DateTime.Now).TotalMinutes;
            return Math.Max(0, Math.Min(1, minutes / DurationMins));
        }
    }

    internal sealed class UsageSnapshot
    {
        internal WindowData FiveHour;
        internal WindowData Weekly;
    }

    internal sealed class ClaudeSnapshot
    {
        internal bool FileFound;
        internal string Error;
        internal long StatuslineSeenAt;           // last status-line run (with or without limits)
        internal DateTime ReadAtLocal = DateTime.MinValue; // when the widget last read the file
        internal WindowData FiveHour;
        internal WindowData Weekly;

        internal static ClaudeSnapshot Empty()
        {
            ClaudeSnapshot s = new ClaudeSnapshot();
            s.FiveHour = WindowData.ClaudeMissing("5 HOURS", 300);
            s.Weekly = WindowData.ClaudeMissing("WEEKLY", 10080);
            return s;
        }
    }

    // Reads the file written by ClaudeStatusBridge.exe (Claude Code status line).
    internal static class ClaudeUsageReader
    {
        internal static string DataFile()
        {
            string overridePath = Environment.GetEnvironmentVariable("CODEX_USAGE_WIDGET_CLAUDE_FILE");
            if (!string.IsNullOrEmpty(overridePath)) return overridePath;
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "CodexUsageWidget", "claude-usage.json");
        }

        internal static ClaudeSnapshot Read()
        {
            ClaudeSnapshot snapshot = ClaudeSnapshot.Empty();
            snapshot.ReadAtLocal = DateTime.Now;
            string path = DataFile();
            if (!File.Exists(path)) return snapshot;
            snapshot.FileFound = true;

            string text = null;
            for (int attempt = 0; attempt < 3 && text == null; attempt++)
            {
                try
                {
                    using (FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (StreamReader reader = new StreamReader(stream, Encoding.UTF8))
                        text = reader.ReadToEnd();
                }
                catch (IOException ex)
                {
                    snapshot.Error = ex.Message;
                    System.Threading.Thread.Sleep(40);
                }
                catch (UnauthorizedAccessException ex)
                {
                    snapshot.Error = ex.Message;
                    break;
                }
            }
            if (text == null) return snapshot;

            IDictionary root;
            try { root = new JavaScriptSerializer().DeserializeObject(text) as IDictionary; }
            catch (Exception ex) { snapshot.Error = "invalid JSON: " + ex.Message; return snapshot; }
            if (root == null) { snapshot.Error = "invalid JSON"; return snapshot; }

            snapshot.Error = null;
            snapshot.StatuslineSeenAt = ToLong(Get(root, "statusline_seen_at"));
            snapshot.FiveHour = ParseWindow(root, "five_hour", "5 HOURS", 300);
            snapshot.Weekly = ParseWindow(root, "seven_day", "WEEKLY", 10080);
            return snapshot;
        }

        private static WindowData ParseWindow(IDictionary root, string key, string label, int durationMins)
        {
            IDictionary window = Get(root, key) as IDictionary;
            double used;
            long resetsAt = ToLong(Get(window, "resets_at"));
            if (window == null || !TryDouble(Get(window, "used_percentage"), out used) || resetsAt <= 0)
                return WindowData.ClaudeMissing(label, durationMins);
            return WindowData.Claude(label, used, resetsAt, durationMins, ToLong(Get(window, "received_at")));
        }

        private static object Get(IDictionary dict, string key)
        {
            return dict != null && dict.Contains(key) ? dict[key] : null;
        }

        private static bool TryDouble(object value, out double result)
        {
            result = 0;
            if (value == null || value is string || value is bool) return false;
            try { result = Convert.ToDouble(value, CultureInfo.InvariantCulture); }
            catch { return false; }
            return !double.IsNaN(result) && !double.IsInfinity(result);
        }

        private static long ToLong(object value)
        {
            double d;
            return TryDouble(value, out d) ? (long)Math.Floor(d) : 0;
        }
    }

    internal static class CodexClient
    {
        internal static string ResolveCodexExecutable()
        {
            string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string[] paths = {
                Path.Combine(profile, @".codex\.sandbox-bin\codex.exe"),
                Path.Combine(profile, @".codex\plugins\.plugin-appserver\codex.exe")
            };
            foreach (string p in paths) {
                if (File.Exists(p)) return p;
            }
            return "codex";
        }

        internal static UsageSnapshot ReadLimits()
        {
            ProcessStartInfo info = new ProcessStartInfo(ResolveCodexExecutable(), "app-server --listen stdio://");
            info.UseShellExecute = false;
            info.CreateNoWindow = true;
            info.RedirectStandardInput = true;
            info.RedirectStandardOutput = true;
            info.RedirectStandardError = true;
            info.StandardOutputEncoding = Encoding.UTF8;
            info.StandardErrorEncoding = Encoding.UTF8;

            string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CODEX_HOME")) && !string.IsNullOrEmpty(profile))
                info.EnvironmentVariables["CODEX_HOME"] = Path.Combine(profile, ".codex");

            using (Process process = Process.Start(info))
            {
                process.StandardInput.WriteLine("{\"id\":1,\"method\":\"initialize\",\"params\":{\"clientInfo\":{\"name\":\"codex-usage-widget\",\"version\":\"1.0.0\"}}}");
                process.StandardInput.Flush();
                JavaScriptSerializer json = new JavaScriptSerializer();
                DateTime deadline = DateTime.UtcNow.AddSeconds(15);

                while (DateTime.UtcNow < deadline)
                {
                    string line = ReadLineWithTimeout(process.StandardOutput, 15000);
                    if (line == null) break;
                    IDictionary message = json.DeserializeObject(line) as IDictionary;
                    if (message == null || !message.Contains("id")) continue;
                    int id = Convert.ToInt32(message["id"]);
                    if (id == 1)
                    {
                        process.StandardInput.WriteLine("{\"method\":\"initialized\"}");
                        process.StandardInput.WriteLine("{\"id\":2,\"method\":\"account/rateLimits/read\",\"params\":null}");
                        process.StandardInput.Flush();
                    }
                    else if (id == 2)
                    {
                        if (message.Contains("error")) throw new InvalidOperationException("Codex usage request failed.");
                        UsageSnapshot snapshot = ParseSnapshot(message["result"] as IDictionary);
                        try { process.Kill(); } catch { }
                        return snapshot;
                    }
                }
                try { process.Kill(); } catch { }
                throw new TimeoutException("Codex usage request timed out.");
            }
        }

        private static string ReadLineWithTimeout(StreamReader reader, int milliseconds)
        {
            Task<string> task = reader.ReadLineAsync();
            if (!task.Wait(milliseconds)) throw new TimeoutException();
            return task.Result;
        }

        private static UsageSnapshot ParseSnapshot(IDictionary root)
        {
            if (root == null) throw new InvalidDataException("No result returned.");
            IDictionary all = root["rateLimitsByLimitId"] as IDictionary;
            IDictionary codex = null;
            if (all != null)
            {
                codex = all["codex"] as IDictionary;
            }
            if (codex == null) codex = root["rateLimits"] as IDictionary;
            if (codex == null) throw new InvalidDataException("Codex rate limits are unavailable.");

            UsageSnapshot snapshot = new UsageSnapshot();
            snapshot.FiveHour = ParseWindow("5 HOURS", codex["primary"] as IDictionary);
            snapshot.Weekly = ParseWindow("WEEKLY", codex["secondary"] as IDictionary);
            return snapshot;
        }

        private static WindowData ParseWindow(string label, IDictionary window)
        {
            if (window == null) return new WindowData(label, 100, 0, 0);
            int used = window["usedPercent"] == null ? 100 : Convert.ToInt32(window["usedPercent"]);
            long reset = window["resetsAt"] == null ? 0 : Convert.ToInt64(window["resetsAt"]);
            int duration = window["windowDurationMins"] == null ? 0 : Convert.ToInt32(window["windowDurationMins"]);
            return new WindowData(label, used, reset, duration);
        }
    }

    // Asks Claude Code for the current Claude limits with one tiny headless request
    // (Haiku, no tools, no MCP, no saved session: about 1k tokens). The usage comes
    // back as a "rate_limit_event" in stream-json; the values are then handed to
    // ClaudeStatusBridge.exe exactly like a status line run, so file locking and
    // merging stay in one place. The user chose this over status-line-only updates.
    internal static class ClaudePoller
    {
        internal static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

        private const string ClaudeArgs =
            "-p \"Reply with OK.\" --model haiku --tools \"\" --system-prompt \"Reply with OK.\" " +
            "--strict-mcp-config --disable-slash-commands --setting-sources local " +
            "--no-session-persistence --output-format stream-json --verbose";

        internal static string ResolveClaude()
        {
            string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string local = Path.Combine(profile, @".local\bin\claude.exe");
            if (File.Exists(local)) return local;
            string path = Environment.GetEnvironmentVariable("PATH") ?? "";
            foreach (string dir in path.Split(';'))
            {
                if (dir.Trim().Length == 0) continue;
                try
                {
                    string candidate = Path.Combine(dir.Trim(), "claude.exe");
                    if (File.Exists(candidate)) return candidate;
                }
                catch { }
            }
            return null;
        }

        private static string ResolveBridge()
        {
            string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string installed = Path.Combine(profile, @".claude\codex-usage-widget\ClaudeStatusBridge.exe");
            if (File.Exists(installed)) return installed;
            string beside = Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), "ClaudeStatusBridge.exe");
            return File.Exists(beside) ? beside : null;
        }

        // Returns null on success, otherwise a short reason.
        internal static string Poll()
        {
            string claudeExe = ResolveClaude();
            if (claudeExe == null) return "claude CLI not found";
            string bridgeExe = ResolveBridge();
            if (bridgeExe == null) return "ClaudeStatusBridge.exe not found";

            string work = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"CodexUsageWidget\claude-poll");
            Directory.CreateDirectory(work);

            ProcessStartInfo info = new ProcessStartInfo(claudeExe, ClaudeArgs);
            info.UseShellExecute = false;
            info.CreateNoWindow = true;
            info.RedirectStandardInput = true;
            info.RedirectStandardOutput = true;
            info.RedirectStandardError = true;
            info.StandardOutputEncoding = Encoding.UTF8;
            info.WorkingDirectory = work;

            string output;
            using (Process process = Process.Start(info))
            {
                process.StandardInput.Close();
                Task<string> read = process.StandardOutput.ReadToEndAsync();
                process.StandardError.ReadToEndAsync();
                if (!read.Wait(45000))
                {
                    try { process.Kill(); } catch { }
                    return "claude timed out";
                }
                output = read.Result;
                process.WaitForExit(5000);
            }

            IDictionary windows = null;
            JavaScriptSerializer json = new JavaScriptSerializer();
            foreach (string line in output.Split('\n'))
            {
                if (line.IndexOf("\"rate_limit_event\"", StringComparison.Ordinal) < 0) continue;
                try
                {
                    IDictionary message = json.DeserializeObject(line.Trim()) as IDictionary;
                    IDictionary rateInfo = message == null ? null : message["rate_limit_info"] as IDictionary;
                    windows = rateInfo == null ? null : rateInfo["unifiedWindows"] as IDictionary;
                }
                catch { }
                if (windows != null) break;
            }
            if (windows == null)
                return output.IndexOf("\"is_error\":true", StringComparison.Ordinal) >= 0 ? "claude request failed" : "no usage in reply";

            Dictionary<string, object> rateLimits = new Dictionary<string, object>();
            AddWindow(rateLimits, "five_hour", windows["five_hour"] as IDictionary);
            AddWindow(rateLimits, "seven_day", windows["seven_day"] as IDictionary);
            if (rateLimits.Count == 0) return "no usage in reply";

            // A new session id per poll: the bridge then always treats the poll as a
            // fresh delivery (its "unchanged for this session" rule is for idle
            // status lines that re-send old numbers).
            Dictionary<string, object> input = new Dictionary<string, object>();
            input["session_id"] = "widget-poll-" + DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
            input["rate_limits"] = rateLimits;
            byte[] payload = new UTF8Encoding(false).GetBytes(json.Serialize(input));

            ProcessStartInfo bridge = new ProcessStartInfo(bridgeExe);
            bridge.UseShellExecute = false;
            bridge.CreateNoWindow = true;
            bridge.RedirectStandardInput = true;
            bridge.RedirectStandardOutput = true;
            bridge.RedirectStandardError = true;
            bridge.WorkingDirectory = work;
            // Do not run the user's chained status line for a poll.
            bridge.EnvironmentVariables["CODEX_USAGE_WIDGET_CLAUDE_CHAIN"] = Path.Combine(work, "no-chain.json");
            using (Process process = Process.Start(bridge))
            {
                process.StandardInput.BaseStream.Write(payload, 0, payload.Length);
                process.StandardInput.Close();
                process.StandardOutput.ReadToEndAsync();
                process.StandardError.ReadToEndAsync();
                if (!process.WaitForExit(15000))
                {
                    try { process.Kill(); } catch { }
                    return "bridge timed out";
                }
            }
            return null;
        }

        private static void AddWindow(Dictionary<string, object> target, string name, IDictionary window)
        {
            if (window == null || window["utilization"] == null || window["resetsAt"] == null) return;
            double utilization = Convert.ToDouble(window["utilization"], CultureInfo.InvariantCulture);
            long resetsAt = Convert.ToInt64(window["resetsAt"], CultureInfo.InvariantCulture);
            Dictionary<string, object> value = new Dictionary<string, object>();
            value["used_percentage"] = Math.Round(utilization * 100.0, 1);
            value["resets_at"] = resetsAt;
            target[name] = value;
        }
    }

    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            if (args.Length > 0 && args[0] == "--probe")
            {
                UsageSnapshot s = CodexClient.ReadLimits();
                Console.WriteLine("five_hour_remaining=" + s.FiveHour.Remaining);
                Console.WriteLine("weekly_remaining=" + s.Weekly.Remaining);
                Console.WriteLine("five_hour_resets_at=" + s.FiveHour.ResetsAt);
                Console.WriteLine("five_hour_duration_mins=" + s.FiveHour.DurationMins);
                return;
            }
            UsageWindow.EnableDpiAwareness();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new UsageWindow());
        }
    }
}
