using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Globalization;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace CodexUsageWidget
{
    internal sealed class UsageWindow : Form
    {
        // Table layout: clock + button row, one status line, work bar, tabs, then
        // the provider tables (ALL) or the two large cards (CODEX / CLAUDE).
        // Width fits the Saira Condensed text with small margins; the ALL-view
        // bars keep a fixed length (BarLength).
        private const int CompactWidth = 188;
        private const int CompactHeight = 233;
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
        private static Font clockFont, statusFont, labelFont, valueFont, smallFont, microFont;
        private static readonly Font buttonFont = WidgetFont(10f, FontStyle.Regular);
        private string typeface = DefaultTypeface;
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

        private static string LegacyTypeface
        {
            get { return smallTextFamily != null ? "Saira Condensed (Light + Regular)" : widgetFontName; }
        }

        private static Font CreateFace(string name, float size, bool small)
        {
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
            if (name != LegacyTypeface && name != DefaultTypeface)
            {
                using (Font test = CreateFace(name, 10f, false))
                    if (!string.Equals(test.Name, name, StringComparison.OrdinalIgnoreCase))
                        name = notoFamily != null ? DefaultTypeface : "Segoe UI";
            }
            if (clockFont != null && activeTypeface == name) { typeface = name; return; }
            Font[] previous = { clockFont, statusFont, labelFont, valueFont, smallFont, microFont };
            activeTypeface = typeface = name;
            // Reserve a little more space for percentages in wider typefaces.
            valueColumn = name == LegacyTypeface ? 48f : 57f;
            using (Bitmap sample = new Bitmap(1, 1))
            using (Graphics g = Graphics.FromImage(sample))
            {
                g.TextRenderingHint = TextRenderingHint.AntiAlias;
                clockFont = FitFace(g, name, 22.5f, "00:00:00", 100f, false);
                statusFont = FitFace(g, name, 7.5f, "May 30 · 100.00% · 23h 59m left", 155f, true);
                labelFont = FitFace(g, name, 6.5f, "WK", 15f, true);
                valueFont = FitFace(g, name, 11f, "88.8%", valueColumn - 18f, false);
                smallFont = FitFace(g, name, 6f, "Wed 00:00", 42f, true);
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
            page.Controls.Add(new Label { Text = "Font", Location = new Point(16, 188), AutoSize = true });
            ComboBox picker = new ComboBox { AccessibleName = "Widget font", Location = new Point(71, 184),
                Width = 227, DropDownWidth = 295, DropDownStyle = ComboBoxStyle.DropDownList,
                MaxDropDownItems = 12, IntegralHeight = true };
            if (notoFamily != null) picker.Items.Add(DefaultTypeface);
            if (!picker.Items.Contains(LegacyTypeface)) picker.Items.Add(LegacyTypeface);
            HashSet<string> names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { LegacyTypeface };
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
            Label preview = new Label { Text = "12:34:56   75%   Weekly", TextAlign = ContentAlignment.MiddleCenter,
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
        
        private TimeSpan workStartTime = new TimeSpan(8, 30, 0);
        private double workHours = 9.0;
        private TimeSpan lunchStartTime = new TimeSpan(11, 45, 0);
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

        internal UsageWindow()
        {
            Text = "Codex Usage";
            ClientSize = new Size(
                (int)Math.Round(CompactWidth * uiScale),
                (int)Math.Round(CompactHeight * uiScale));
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
            Location = LoadLocation();
            SetTypeface(typeface);

            currentClockText = DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
            previousClockText = currentClockText;

            clockTimer.Interval = 40;
            clockTimer.Tick += delegate
            {
                DateTime now = DateTime.Now;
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
                int headerHeight = (int)Math.Ceiling(TabRowTop * uiScale);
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
            menu.Items.Add("Refresh Now", null, delegate { RefreshClaude(); RefreshUsage(); StartClaudePoll(true); });
            menu.Items.Add("Show Codex + Claude", null, delegate { SelectProvider(UsageProvider.All); });
            menu.Items.Add("Show Codex", null, delegate { SelectProvider(UsageProvider.Codex); });
            menu.Items.Add("Show Claude", null, delegate { SelectProvider(UsageProvider.Claude); });
            menu.Items.Add("Configure", null, delegate { ShowSettingsForm(); });
            menu.Items.Add("Show/Hide Widget", null, delegate { ToggleVisible(); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Exit", null, delegate { Close(); });
            tray.Icon = SystemIcons.Application;
            tray.Text = "Codex Usage";
            tray.ContextMenuStrip = menu;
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
                ? "Codex offline"
                : string.Format("Codex 5H {0}% W {1}%", fiveHour.Remaining, weekly.Remaining);
            string claudePart = string.Format("Claude 5H {0} W {1}",
                claude.FiveHour.FormatRemaining(now), claude.Weekly.FormatRemaining(now));
            string text = codexPart + " | " + claudePart + " left";
            // NotifyIcon.Text throws above 63 characters on .NET Framework.
            tray.Text = text.Length > 63 ? text.Substring(0, 63) : text;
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
            using (GraphicsPath path = RoundedRect(new Rectangle(0, 0, Width, Height), 12))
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
            g.ScaleTransform(uiScale, uiScale);

            DateTime now = DateTime.Now;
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
                    ? string.Format("{0}h {1}m", (int)timeLeft.TotalHours, timeLeft.Minutes)
                    : string.Format("{0}m", (int)timeLeft.TotalMinutes);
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
                DrawWorkProgressBar(g, progress, todayStart, todayEnd, isWorkDay,
                    new MarkerSpec(fiveHour, CodexFiveHourColor), new MarkerSpec(weekly, CodexWeeklyColor),
                    new MarkerSpec(claude.FiveHour, ClaudeFiveHourColor), new MarkerSpec(claude.Weekly, ClaudeWeeklyColor));
                DrawProviderTabs(g, now);
                codexSectionRect = new Rectangle(12, CodexSectionTop, cardWidth, SectionHeight);
                claudeSectionRect = new Rectangle(12, ClaudeSectionTop, cardWidth, SectionHeight);
                using (Pen divider = new Pen(Neutral(44, 48, 56), 1f))
                    g.DrawLine(divider, 12, ClaudeSectionTop - 4, CompactWidth - 12, ClaudeSectionTop - 4);
                rightColumnWidth = MeasureRightColumn(g, now, fiveHour, weekly, claude.FiveHour, claude.Weekly);
                DrawProviderSection(g, now, codexSectionRect, "CODEX", CodexTabAccent, CodexTabStatus(),
                    fiveHour, weekly, CodexFiveHourColor, CodexWeeklyColor, fiveHourFlashStartedUtc, weeklyFlashStartedUtc);
                DrawProviderSection(g, now, claudeSectionRect, "CLAUDE", ClaudeTabAccent, ClaudeTabStatus(now),
                    claude.FiveHour, claude.Weekly, ClaudeFiveHourColor, ClaudeWeeklyColor, claudeFiveHourFlashStartedUtc, claudeWeeklyFlashStartedUtc);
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

        // ALL view table for one provider: title line, then one row per window.
        // Columns: label | remaining % (right-aligned) | bar | time left / reset.
        private void DrawProviderSection(Graphics g, DateTime now, Rectangle rect, string title, Color accent, string info,
            WindowData five, WindowData week, Color fiveColor, Color weekColor, DateTime fiveFlash, DateTime weekFlash)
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

            DrawCompactRow(g, now, rect, rect.Y + 13, "5H", five, fiveColor, fiveFlash, GetFiveHourWorkRatio(now, five));
            DrawCompactRow(g, now, rect, rect.Y + 13 + SectionRowPitch, "WK", week, weekColor, weekFlash, GetScheduledWorkRatioUntilReset(now, week));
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
                RightColumnTexts(data, now, out top, out bottom);
                using (Brush brush = new SolidBrush(muted))
                {
                    SizeF topSize = g.MeasureString(top, smallFont, PointF.Empty, format);
                    g.DrawString(top, smallFont, brush, columnRight - topSize.Width, y + 1, format);
                    if (bottom.Length > 0)
                    {
                        SizeF bottomSize = g.MeasureString(bottom, smallFont, PointF.Empty, format);
                        g.DrawString(bottom, smallFont, brush, columnRight - bottomSize.Width, y + 10, format);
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

        private static void RightColumnTexts(WindowData data, DateTime now, out string top, out string bottom)
        {
            if (data.IsUsable(now)) { top = FormatCompactLeft(data.ResetsAt, now); bottom = FormatCompactReset(data.ResetsAt, now); }
            else if (data.IsAwaitingAfterReset(now)) { top = "awaiting"; bottom = "reset passed"; }
            else { top = "no data"; bottom = ""; }
        }

        // Widest right-column text across the four ALL-view rows, so all bars
        // end at the same x.
        private float MeasureRightColumn(Graphics g, DateTime now, params WindowData[] rows)
        {
            float widest = 0f;
            using (StringFormat format = (StringFormat)StringFormat.GenericTypographic.Clone())
            {
                format.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces;
                foreach (WindowData data in rows)
                {
                    string top;
                    string bottom;
                    RightColumnTexts(data, now, out top, out bottom);
                    widest = Math.Max(widest, g.MeasureString(top, smallFont, PointF.Empty, format).Width);
                    if (bottom.Length > 0)
                        widest = Math.Max(widest, g.MeasureString(bottom, smallFont, PointF.Empty, format).Width);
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
            if ((local.Date - now.Date).TotalDays < 7) return local.ToString("ddd HH:mm", CultureInfo.InvariantCulture);
            return local.ToString("MMM dd", CultureInfo.InvariantCulture);
        }

        private static string FormatCompactLeft(long unixSeconds, DateTime now)
        {
            if (unixSeconds <= 0) return "\u2014";
            TimeSpan left = DateTimeOffset.FromUnixTimeSeconds(unixSeconds).LocalDateTime - now;
            if (left < TimeSpan.Zero) left = TimeSpan.Zero;
            if (left.TotalHours >= 24) return string.Format(CultureInfo.InvariantCulture, "{0}d {1}h", (int)left.TotalDays, left.Hours);
            return string.Format(CultureInfo.InvariantCulture, "{0}:{1:00}", (int)left.TotalHours, left.Minutes);
        }

        private void DrawProviderTabs(Graphics g, DateTime now)
        {
            using (StringFormat format = (StringFormat)StringFormat.GenericTypographic.Clone())
            {
                format.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces;
                float x = 12f;
                float y = TabRowTop;
                allTabRect = DrawTab(g, "ALL", x, y, provider == UsageProvider.All, Neutral(200, 204, 212), format);
                codexTabRect = DrawTab(g, "CODEX", allTabRect.Right + 6f, y, provider == UsageProvider.Codex, CodexTabAccent, format);
                claudeTabRect = DrawTab(g, "CLAUDE", codexTabRect.Right + 6f, y, provider == UsageProvider.Claude, ClaudeTabAccent, format);

                string info = provider == UsageProvider.Claude ? ClaudeTabStatus(now)
                    : provider == UsageProvider.Codex ? CodexTabStatus() : "";
                float available = CompactWidth - 12 - claudeTabRect.Right - 2;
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
            const string stalePrefix = "stale \u00B7 ";
            if (info.StartsWith(stalePrefix))
            {
                string rest = info.Substring(stalePrefix.Length);
                if (rest.Length == 8 && rest[2] == ':' && rest[5] == ':') return stalePrefix + rest.Substring(0, 5);
                return "stale";
            }
            if (info == "stale") return "";
            int paren = info.IndexOf(" (", StringComparison.Ordinal);
            if (paren > 0) return info.Substring(0, paren);
            if (info.Length == 8 && info[2] == ':' && info[5] == ':') return info.Substring(0, 5);
            return "";
        }

        private string CodexTabStatus()
        {
            if (status.StartsWith("Connection failed")) return "offline";
            if (codexLastReadLocal == DateTime.MinValue) return "";
            return codexLastReadLocal.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        }

        // Short status shown next to the tabs: when Claude Code last delivered a value.
        private string ClaudeTabStatus(DateTime now)
        {
            if (!claude.FileFound) return claude.Error != null ? "read error" : "no data";
            long received = Math.Max(claude.FiveHour.ReceivedAt, claude.Weekly.ReceivedAt);
            if (received <= 0) return claude.StatuslineSeenAt > 0 ? "waiting" : "no data";
            // Same format as Codex: the time the values were last refreshed.
            DateTime local = DateTimeOffset.FromUnixTimeSeconds(received).LocalDateTime;
            string text = local.Date == now.Date
                ? local.ToString("HH:mm:ss", CultureInfo.InvariantCulture)
                : local.ToString("MMM dd HH:mm", CultureInfo.InvariantCulture);
            return ClaudeIsStale(now) ? "stale \u00B7 " + text : text;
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

        private string BuildInfoTipText(UsageProvider which)
        {
            if (which == UsageProvider.All)
                return BuildInfoTipText(UsageProvider.Codex) + Environment.NewLine + Environment.NewLine + BuildInfoTipText(UsageProvider.Claude);
            DateTime now = DateTime.Now;
            StringBuilder sb = new StringBuilder();
            if (which == UsageProvider.Codex)
            {
                sb.AppendLine("Codex \u2014 local Codex app-server (every 20 s)");
                sb.Append("Last successful read: ").Append(codexLastReadLocal == DateTime.MinValue ? "\u2014" : codexLastReadLocal.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
                if (status.StartsWith("Connection failed")) sb.AppendLine().Append("Last attempt failed");
                return sb.ToString();
            }
            sb.AppendLine("Claude \u2014 headless Claude Code request every 1 min + status line");
            sb.Append("Last poll OK: ").Append(claudePollOkLocal == DateTime.MinValue ? "\u2014" : claudePollOkLocal.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
            if (claudePolling) sb.Append(" (polling now)");
            sb.AppendLine();
            if (claudePollError != null) sb.Append("Last poll failed: ").AppendLine(claudePollError);
            AppendClaudeWindowLine(sb, claude.FiveHour, now);
            AppendClaudeWindowLine(sb, claude.Weekly, now);
            sb.Append("Status line last ran: ").AppendLine(FormatUnixLocal(claude.StatuslineSeenAt));
            sb.Append("Widget read file: ").Append(claude.ReadAtLocal == DateTime.MinValue ? "\u2014" : claude.ReadAtLocal.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
            if (!claude.FileFound) sb.AppendLine().Append("No data file yet: run Setup-ClaudeStatusLine.ps1, then send a message in Claude Code.");
            if (claude.Error != null) sb.AppendLine().Append("Read error: ").Append(claude.Error);
            return sb.ToString();
        }

        private static void AppendClaudeWindowLine(StringBuilder sb, WindowData data, DateTime now)
        {
            sb.Append(data.Label).Append(": ");
            if (!data.HasValue) { sb.AppendLine("\u2014 (not received yet)"); return; }
            if (data.IsAwaitingAfterReset(now))
                sb.Append("\u2014 (reset ").Append(FormatUnixLocal(data.ResetsAt)).Append(" passed; last value ")
                  .Append(data.FormatRemainingRaw()).Append(" left, waiting for Claude Code)");
            else
                sb.Append(data.FormatRemaining(now)).Append(" left");
            sb.Append(" \u00B7 received ").AppendLine(FormatUnixLocal(data.ReceivedAt));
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
                string date = now.ToString("MMM dd", CultureInfo.InvariantCulture);
                g.DrawString(date, statusFont, brush, startX, y, format);
                float x = startX + g.MeasureString(date, statusFont, PointF.Empty, format).Width;
                g.DrawString(separator, statusFont, brush, x, y, format);
                x += g.MeasureString(separator, statusFont, PointF.Empty, format).Width;
                x += DrawAnimatedText(g, previousProgressText, progressText, progressFlipStartedUtc, statusFont, muted, x, y);

                if (leaveText.Length > 0)
                {
                    g.DrawString(separator, statusFont, brush, x, y, format);
                    x += g.MeasureString(separator, statusFont, PointF.Empty, format).Width;
                    x += DrawAnimatedText(g, previousLeaveText, leaveText, leaveFlipStartedUtc, statusFont, muted, x, y);
                    g.DrawString(" left", statusFont, brush, x, y, format);
                }
            }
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

                for (int i = 0; i < current.Length; i++)
                {
                    char currentCharacter = current[i];
                    int previousIndex = i - previousOffset;
                    char previousCharacter = previousIndex >= 0 && previousIndex < previous.Length
                        ? previous[previousIndex]
                        : currentCharacter;
                    float slotWidth = g.MeasureString(currentCharacter.ToString(), font, PointF.Empty, format).Width + 0.25f;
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
                            g.DrawString(currentCharacter.ToString(), font, brush, cursor, y, format);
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
                g.DrawString(data.Label, labelFont, label, rect.X + 8, rect.Y + 5);
            using (Brush value = new SolidBrush(!usable ? Neutral(150, 156, 166) : stale ? StaleValueColor : GetUsageValueColor(flashStartedUtc)))
                g.DrawString(data.FormatRemaining(now), valueFont, value, rect.X + 7, rect.Y + 20);

            string reset = data.ResetsAt > 0 ? FormatReset(data.ResetsAt) : "\u2014";
            SizeF resetSize = g.MeasureString(reset, smallFont);
            using (Brush muted = new SolidBrush(Neutral(125, 131, 141)))
                g.DrawString(reset, smallFont, muted, rect.Right - resetSize.Width - 8, rect.Y + 6);

            string left;
            if (usable) left = FormatTimeLeft(data.ResetsAt);
            else if (data.IsAwaitingAfterReset(now)) left = "reset \u00B7 awaiting data";
            else left = "no data yet";
            SizeF leftSize = g.MeasureString(left, smallFont);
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
            bool[] days = new bool[7];
            days[(int)DayOfWeek.Tuesday] = true;
            days[(int)DayOfWeek.Thursday] = true;
            days[(int)DayOfWeek.Friday] = true;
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
            if (local.Date == now.Date) return "Today " + local.ToString("HH:mm");
            if (local.Date == now.Date.AddDays(1)) return "Tomorrow " + local.ToString("HH:mm");
            return local.ToString("MMM dd HH:mm", CultureInfo.InvariantCulture);
        }

        private static string FormatTimeLeft(long unixSeconds)
        {
            if (unixSeconds <= 0) return "\u2014";
            TimeSpan left = DateTimeOffset.FromUnixTimeSeconds(unixSeconds).LocalDateTime - DateTime.Now;
            if (left < TimeSpan.Zero) left = TimeSpan.Zero;
            return string.Format(CultureInfo.InvariantCulture, "{0:00}:{1:00} left", (int)Math.Floor(left.TotalHours), left.Minutes);
        }

        private void OnMouseDown(object sender, MouseEventArgs e)
        {
            Point logical = ToLogicalPoint(e.Location);
            if (e.Button == MouseButtons.Left && logical.Y < TabRowTop - 2 && !IsOverButton(logical))
            {
                dragging = true;
                dragOffset = e.Location;
            }
        }

        private void OnMouseMove(object sender, MouseEventArgs e)
        {
            if (dragging) Location = new Point(Cursor.Position.X - dragOffset.X, Cursor.Position.Y - dragOffset.Y);
            else UpdateInfoTip(ToLogicalPoint(e.Location), e.Location);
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
            if (IsOverButton(logical)) return;
            if (IsOverTabRow(logical)) return; // tab clicks must not also resize
            ToggleScale();
        }

        private Point ToLogicalPoint(Point point)
        {
            return new Point((int)(point.X / uiScale), (int)(point.Y / uiScale));
        }

        private void ToggleScale()
        {
            Screen screen = Screen.FromControl(this);
            Rectangle area = screen.WorkingArea;
            bool anchorRight = Math.Abs(area.Right - Right) < Math.Abs(Left - area.Left);
            bool anchorBottom = Math.Abs(area.Bottom - Bottom) < Math.Abs(Top - area.Top);
            int oldRight = Right;
            int oldBottom = Bottom;

            // 1.5x -> 2x -> 1x -> 1.5x ...
            if (uiScale < 1.25f) uiScale = 1.5f;
            else if (uiScale < 1.75f) uiScale = 2f;
            else uiScale = 1f;
            ClientSize = new Size(
                (int)Math.Round(CompactWidth * uiScale),
                (int)Math.Round(CompactHeight * uiScale));

            int nextX = anchorRight ? oldRight - Width : Left;
            int nextY = anchorBottom ? oldBottom - Height : Top;
            nextX = Math.Max(area.Left, Math.Min(area.Right - Width, nextX));
            nextY = Math.Max(area.Top, Math.Min(area.Bottom - Height, nextY));
            Location = new Point(nextX, nextY);
            SaveLocation();
            Invalidate();
        }

        private void LoadSchedule(string[] values)
        {
            int start = (int)Math.Round(workStartTime.TotalMinutes);
            int end = start + (int)Math.Round(workHours * 60);
            if (start < 0 || end <= start || end >= 1440) { start = 510; end = 1050; }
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
                f.Text = "Configure";
                f.Font = SystemFonts.MessageBoxFont;
                f.AutoScaleMode = AutoScaleMode.Dpi;
                f.AutoScaleDimensions = new SizeF(96, 96);
                f.ClientSize = new Size(348, 412);
                f.StartPosition = FormStartPosition.CenterParent;
                f.FormBorderStyle = FormBorderStyle.FixedDialog;
                f.MaximizeBox = f.MinimizeBox = false;
                TabControl tabs = new TabControl { Location = new Point(10, 10), Size = new Size(328, 344) };
                TabPage time = new TabPage("Time") { UseVisualStyleBackColor = true };
                TabPage colors = new TabPage("Appearance") { UseVisualStyleBackColor = true };
                tabs.TabPages.Add(time);
                tabs.TabPages.Add(colors);
                f.Controls.Add(tabs);
                time.Controls.Add(new Label { Text = "Work Day", Location = new Point(14, 12), AutoSize = true });
                time.Controls.Add(new Label { Text = "Start", Location = new Point(126, 12), AutoSize = true });
                time.Controls.Add(new Label { Text = "End", Location = new Point(218, 12), AutoSize = true });
                CheckBox[] days = new CheckBox[7];
                DateTimePicker[] from = new DateTimePicker[7], to = new DateTimePicker[7];
                for (int row = 0; row < 7; row++)
                {
                    int d = (row + 1) % 7;
                    int y = 36 + 29 * row;
                    string name = ((DayOfWeek)d).ToString();
                    days[d] = new CheckBox { Text = name, AutoSize = true, Location = new Point(16, y + 2), Checked = workDays[d] };
                    time.Controls.Add(days[d]);
                    from[d] = TimeInput(time, 128, y, starts[d], name + " start");
                    to[d] = TimeInput(time, 220, y, ends[d], name + " end");
                    from[d].Enabled = to[d].Enabled = days[d].Checked;
                    days[d].CheckedChanged += delegate { from[d].Enabled = to[d].Enabled = days[d].Checked; };
                }
                time.Controls.Add(new Label { BorderStyle = BorderStyle.Fixed3D, Location = new Point(16, 244), Size = new Size(286, 2) });
                time.Controls.Add(new Label { Text = "Lunch Start:", Location = new Point(14, 258), AutoSize = true });
                time.Controls.Add(new Label { Text = "Lunch End:", Location = new Point(14, 287), AutoSize = true });
                TextBox lunchA = new TextBox { Location = new Point(128, 255), Width = 82, Text = lunchStartTime.ToString(@"hh\:mm") };
                TextBox lunchB = new TextBox { Location = new Point(128, 284), Width = 82, Text = lunchEndTime.ToString(@"hh\:mm") };
                Button save = new Button { Text = "Save", Location = new Point(162, 368), Size = new Size(82, 28) };
                Button cancel = new Button { Text = "Cancel", Location = new Point(254, 368), Size = save.Size, DialogResult = DialogResult.Cancel };
                time.Controls.AddRange(new Control[] { lunchA, lunchB });
                Button bg = AddSwatch(colors, "Background", 22, widgetBackground);
                Button codex = AddSwatch(colors, "Codex Theme", 74, CodexTabAccent);
                Button claudeColor = AddSwatch(colors, "Claude Theme", 126, ClaudeTabAccent);
                ComboBox picker = AddFontPicker(colors, bg);
                Button defaults = new Button { Text = "Restore Defaults", Location = new Point(152, 268), Size = new Size(146, 30) };
                defaults.Click += delegate {
                    picker.SelectedItem = notoFamily != null ? DefaultTypeface : "Segoe UI";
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
                        MessageBox.Show(f, "Enter lunch times in HH:mm format with start before end.");
                        return;
                    }
                    for (int d = 0; d < 7; d++)
                        if (days[d].Checked && from[d].Value.TimeOfDay >= to[d].Value.TimeOfDay)
                        {
                            tabs.SelectedTab = time;
                            MessageBox.Show(f, days[d].Text + " must end after it starts on the same day.");
                            to[d].Focus();
                            return;
                        }
                    for (int d = 0; d < 7; d++)
                    {
                        workDays[d] = days[d].Checked;
                        if (from[d].Value.TimeOfDay >= to[d].Value.TimeOfDay) continue;
                        starts[d] = from[d].Value.TimeOfDay;
                        ends[d] = to[d].Value.TimeOfDay;
                    }
                    lunchStartTime = a;
                    SetTypeface((string)picker.SelectedItem);
                    ApplyColors(bg.BackColor, codex.BackColor, claudeColor.BackColor);
                    lunchEndTime = b;
                    SaveLocation();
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
                else if (workStartTime == new TimeSpan(9, 0, 0) && Math.Abs(workHours - 9.0) < 0.001)
                {
                    // Migrate the original defaults while retaining genuinely customized legacy settings.
                    workStartTime = new TimeSpan(8, 30, 0);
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
                // Existing profiles predate the selector. Keep their original face.
                typeface = values.Length > 18 && values[18].Trim().Length > 0
                    ? Uri.UnescapeDataString(values[18].Trim()) : LegacyTypeface;
                ApplyColors(ReadColor(values, 15, DefaultBackground), ReadColor(values, 16, DefaultCodex), ReadColor(values, 17, DefaultClaude));
                foreach (Screen screen in Screen.AllScreens)
                    if (screen.WorkingArea.IntersectsWith(new Rectangle(saved, ClientSize))) return saved;
            }
            catch { }
            Rectangle area = Screen.PrimaryScreen.WorkingArea;
            return new Point(area.Right - ClientSize.Width - 20, area.Bottom - ClientSize.Height - 20);
        }

        private void SaveLocation()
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
                File.WriteAllText(SettingsPath(), data);
            } catch { }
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
        // (installed family, preview) -> bundled Share Tech Mono -> HUMobydick -> Segoe UI.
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
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new UsageWindow());
        }
    }
}
