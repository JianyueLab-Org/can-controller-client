using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using vatsys;

namespace VCH
{
    /// <summary>
    /// A EuroScope-style ground list: every aircraft on the ground (optionally only
    /// at some airports), in VCH's own order, drawn straight over the radar with a
    /// see-through background. Click a column to set the ground state, the request
    /// or hold short; click the number to move the aircraft to another place.
    /// <para>
    /// It is a per-pixel-alpha layered window: the background is drawn with alpha 1,
    /// invisible but still clickable, so the whole row is a target and not only the
    /// glyphs (a TransparencyKey window would let clicks fall through the gaps).
    /// </para>
    /// </summary>
    internal sealed class GroundListWindow : Form
    {
        private const int Pad = 4;

        private const int BorderW = 2;

        private const int TitleBarH = 25;

        private const double AtAirportNm = 6;

        private static GroundListWindow instance;

        private readonly Timer timer = new Timer { Interval = 500 };

        private readonly List<KeyValuePair<Rectangle, Action<MouseButtons>>> hotspots = new List<KeyValuePair<Rectangle, Action<MouseButtons>>>();

        private readonly Column[] columns;

        private List<Row> rows = new List<Row>();

        private List<string> shownOrder = new List<string>();

        /// <summary>The airports the last refresh filtered by (AUTO or manual).</summary>
        private string[] currentAirports = new string[0];

        private Rectangle titleRect;

        private Rectangle closeRect;

        private Rectangle fieldsRect;

        private Rectangle airportsRect;

        /// <summary>The title bar button under the mouse (F, airports or X), or empty.</summary>
        private Rectangle hover;

        /// <summary>Always shown: the row has to say which aircraft it is.</summary>
        private const string FixedColumn = "C/S";

        private bool dragging;

        private bool handlingClick;

        private bool rendering;

        private Point dragOffset;

        private GroundListWindow()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            Text = "VCH Ground List";

            columns = new[]
            {
                new Column("#", 2, (r, i) => (i + 1).ToString(), null, (r, i, b) => OnSequenceClick(r, i)),
                new Column("C/S", 8, (r, i) => r.Callsign, CallsignColour, (r, i, b) => OnSequenceClick(r, i)),
                new Column("TYP", 4, (r, i) => r.Ctx.Fdr?.AircraftType, null, null),
                new Column("ADEP", 4, (r, i) => r.Ctx.Fdr?.DepAirport, null, null),
                new Column("ADES", 4, (r, i) => r.Ctx.Fdr?.DesAirport, null, null),
                new Column("RWY", 3, (r, i) => Safe(() => r.Ctx.Fdr?.RunwayString), null, null),
                new Column("SID", 7, (r, i) => Safe(() => r.Ctx.Fdr?.SIDSTARString), null, null),
                new Column("STS", 4, (r, i) => StateText(r.Data), StateColour, (r, i, b) => VchMenus.ShowStateMenu(r.Ctx)),
                new Column("REQ", 4, (r, i) => RequestText(r), RequestColour, (r, i, b) =>
                {
                    if (b == MouseButtons.Right)
                    {
                        VchMenus.ShowStateMenu(r.Ctx);
                    }
                    else
                    {
                        VchMenus.ShowRequestMenu(r.Ctx);
                    }
                }),
                new Column("T", 3, (r, i) => r.Data.Request == null ? "" : (int)r.Data.Request.Age(DateTime.UtcNow).TotalMinutes + "m", TimeColour, null),
                new Column("HS", 5, (r, i) => r.Data.HoldShort, (r, i) => VchSettings.ResolveColour(VchColourItem.Hos, Colours.Identities.InteractiveText), (r, i, b) => VchMenus.ShowHoldShortMenu(r.Ctx)),
            };

            timer.Tick += (s, e) => RefreshList();
            VchSettings.Changed += OnSettingsChanged;
        }

        // ---- Z order --------------------------------------------------------

        /// <summary>Kept alive here: the hook calls it from native code.</summary>
        private ZOrder.WinEventProc foregroundProc;

        private IntPtr foregroundHook;

        /// <summary>
        /// "Always on top" means on top of vatSys, not of every program: the list is
        /// topmost only while a vatSys window is in the foreground. When another
        /// program comes forward the list drops back behind it, with vatSys.
        /// </summary>
        private void ApplyZOrder()
        {
            if (IsDisposed || !IsHandleCreated)
            {
                return;
            }

            IntPtr fg = ZOrder.GetForegroundWindow();
            bool vatSysActive = ZOrder.IsOwnProcess(fg);
            bool top = VchSettings.GroundListTopMost && vatSysActive;
            if (top)
            {
                ZOrder.SetTopMost(Handle, true);
            }
            else
            {
                ZOrder.SetTopMost(Handle, false);

                // HWND_NOTOPMOST puts it above all normal windows; go behind the
                // other program's window again.
                if (fg != IntPtr.Zero && !vatSysActive)
                {
                    ZOrder.PlaceBehind(Handle, fg);
                }
            }

            // The airport window and a menu opened from the list (e.g. the F menu) stay above it.
            AirportSelectWindow.FollowList(vatSysActive, fg);
            VchMenus.BringOpenMenuToFront();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            if (foregroundHook == IntPtr.Zero)
            {
                foregroundProc = (hook, evt, hwnd, idObject, idChild, thread, time) =>
                {
                    if (Visible)
                    {
                        ApplyZOrder();
                    }
                };
                foregroundHook = ZOrder.HookForeground(foregroundProc);
            }
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            if (foregroundHook != IntPtr.Zero)
            {
                ZOrder.Unhook(foregroundHook);
                foregroundHook = IntPtr.Zero;
            }

            base.OnHandleDestroyed(e);
        }

        // ---- Opening / closing ----------------------------------------------

        public static bool IsOpen => instance != null && !instance.IsDisposed && instance.Visible;

        public static void Toggle()
        {
            if (IsOpen)
            {
                instance.CloseList();
            }
            else
            {
                Open();
            }
        }

        public static void Open()
        {
            if (instance == null || instance.IsDisposed)
            {
                instance = new GroundListWindow();
            }

            Form main = SettingsWindow.MainForm;
            if (!instance.Visible)
            {
                instance.Location = instance.InitialLocation(main);
                if (main != null && !main.IsDisposed)
                {
                    instance.Show(main);
                }
                else
                {
                    instance.Show();
                }
            }

            VchSettings.GroundListVisible = true;
            instance.ApplyZOrder();
            instance.timer.Start();
            instance.RefreshList();
        }

        private void CloseList()
        {
            timer.Stop();
            AirportSelectWindow.CloseWindow();
            Hide();
            VchSettings.GroundListVisible = false;
        }

        private Point InitialLocation(Form main)
        {
            Point? saved = VchSettings.GroundListLocation;
            if (saved.HasValue && Screen.AllScreens.Any(s => s.WorkingArea.Contains(new Point(saved.Value.X + 20, saved.Value.Y + 10))))
            {
                return saved.Value;
            }

            Rectangle area = main != null && !main.IsDisposed ? main.Bounds : Screen.PrimaryScreen.WorkingArea;
            return new Point(area.Left + 60, area.Top + 120);
        }

        protected override CreateParams CreateParams
        {
            get
            {
                const int WS_EX_LAYERED = 0x00080000;
                const int WS_EX_TOOLWINDOW = 0x00000080;
                const int WS_EX_NOACTIVATE = 0x08000000;
                CreateParams cp = base.CreateParams;

                // Never activated: clicking the list leaves the focus (and vatSys'
                // and other plugins' activation handling) alone, like a label click.
                cp.ExStyle |= WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
                return cp;
            }
        }

        protected override bool ShowWithoutActivation => true;

        protected override void WndProc(ref Message m)
        {
            const int WM_MOUSEACTIVATE = 0x0021;
            const int MA_NOACTIVATE = 3;
            if (m.Msg == WM_MOUSEACTIVATE)
            {
                m.Result = (IntPtr)MA_NOACTIVATE;
                return;
            }

            base.WndProc(ref m);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            // Closed by the user (Alt+F4 etc.): just hide, keep the window for later.
            if (e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                CloseList();
                return;
            }

            base.OnFormClosing(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                timer.Dispose();
                VchSettings.Changed -= OnSettingsChanged;
            }

            base.Dispose(disposing);
        }

        private void OnSettingsChanged(object sender, EventArgs e)
        {
            if (IsDisposed || !IsHandleCreated)
            {
                return;
            }

            BeginInvoke(new Action(() =>
            {
                if (Visible)
                {
                    ApplyZOrder();
                    RefreshList();
                }
            }));
        }

        // ---- Data -------------------------------------------------------------

        private void RefreshList()
        {
            if (IsDisposed || !Visible || rendering)
            {
                if (rendering)
                {
                    VchDebug.Log("refresh ignored: re-entered");
                }

                return;
            }

            rendering = true;
            try
            {
                CollectRows();
                Render();
            }
            catch (Exception ex)
            {
                timer.Stop();
                VchDebug.Log("refresh error " + ex);
                Errors.Add(new Exception("VCH ground list: " + ex.Message, ex), "VCH");
            }
            finally
            {
                rendering = false;
            }
        }

        private void CollectRows()
        {
            string[] airports = GroundListAirportFilter.Current();
            currentAirports = airports;
            List<Airspace2.Airport> filter = airports.Select(VchData.FindAirport).Where(a => a?.LatLong != null).ToList();

            List<string> onGround = new List<string>();
            List<string> airborne = new List<string>();
            Dictionary<string, Row> shown = new Dictionary<string, Row>(StringComparer.OrdinalIgnoreCase);

            foreach (RDP.RadarTrack rt in RDP.RadarTracks)
            {
                FlightContext? c = FlightContext.From(null, null, rt);
                if (!c.HasValue)
                {
                    continue;
                }

                FlightContext ctx = c.Value;
                if (!rt.OnGround)
                {
                    airborne.Add(ctx.Callsign);
                    continue;
                }

                onGround.Add(ctx.Callsign);
                if (airports.Length > 0 && (ctx.Position == null
                    || !filter.Any(a => Conversions.CalculateDistance(ctx.Position, a.LatLong) <= AtAirportNm)))
                {
                    continue;
                }

                shown[ctx.Callsign] = new Row { Callsign = ctx.Callsign, Ctx = ctx };
            }

            shownOrder = GroundSequence.Update(onGround, airborne, shown.Keys);
            rows = shownOrder.Select(cs => shown[cs]).ToList();
            foreach (Row r in rows)
            {
                r.Data = VchData.Snapshot(r.Callsign);
                double? dep = VchData.DistanceFromOrigin(r.Ctx);
                double? des = VchData.DistanceToDestination(r.Ctx);
                r.Arrival = des.HasValue && (!dep.HasValue || des.Value < dep.Value);
            }
        }

        private static string Safe(Func<string> get)
        {
            try
            {
                return get();
            }
            catch (Exception)
            {
                return "";
            }
        }

        private static string StateText(FlightData f)
        {
            if (f.State != GroundState.None)
            {
                return VchData.StateText(f.State);
            }

            return f.Cleared ? "CLR" : "-";
        }

        private static Color? StateColour(Row r, int i)
        {
            switch (r.Data.State)
            {
                case GroundState.Startup: return VchSettings.GetColour(VchColourItem.GlStup);
                case GroundState.Pushback: return VchSettings.GetColour(VchColourItem.GlPush);
                case GroundState.Taxi: return VchSettings.GetColour(VchColourItem.GlTaxi);
                case GroundState.Departure: return VchSettings.GetColour(VchColourItem.GlDepa);
                default: return r.Data.Cleared ? VchSettings.GetColour(VchColourItem.GlClr) : (Color?)null;
            }
        }

        private static string RequestText(Row r) =>
            r.Data.Request == null ? "-" : r.Data.Request.Type + VchData.GetSequence(r.Callsign);

        private static Color? RequestColour(Row r, int i) =>
            r.Data.Request == null ? (Color?)null : VchSettings.GetColour(VchData.RequestColourItem(r.Data.Request.Type));

        private static Color? TimeColour(Row r, int i)
        {
            if (r.Data.Request == null)
            {
                return null;
            }

            double s = r.Data.Request.Age(DateTime.UtcNow).TotalSeconds;
            return s >= 300 ? Color.FromArgb(255, 0, 0) : s >= 120 ? Color.FromArgb(220, 220, 0) : Color.FromArgb(130, 130, 130);
        }

        private static Color? CallsignColour(Row r, int i) =>
            VchSettings.ResolveColour(r.Arrival ? VchColourItem.GlArrival : VchColourItem.GlDeparture, Colours.Identities.InteractiveText);

        // ---- Clicks -----------------------------------------------------------

        private void OnSequenceClick(Row r, int index)
        {
            List<string> order = new List<string>(shownOrder);
            VchMenus.ShowSequenceMenu(r.Callsign, index + 1, order.Count, pos =>
            {
                GroundSequence.MoveTo(r.Callsign, pos, order);
                RefreshList();
            });
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (closeRect.Contains(e.Location))
            {
                return;
            }

            if (fieldsRect.Contains(e.Location))
            {
                if (e.Button == MouseButtons.Left)
                {
                    BeginInvoke(new Action(() => VchMenus.ShowGroundListColumnsMenu(
                        columns.Select(c => c.Header).Where(h => h != FixedColumn))));
                }

                return;
            }

            if (airportsRect.Contains(e.Location))
            {
                if (e.Button == MouseButtons.Left)
                {
                    BeginInvoke(new Action(() => AirportSelectWindow.ShowWindow(new Point(Right + 8, Top))));
                }

                return;
            }

            if (titleRect.Contains(e.Location))
            {
                if (e.Button == MouseButtons.Left)
                {
                    dragging = true;
                    dragOffset = e.Location;
                    Capture = true;
                }
                else if (e.Button == MouseButtons.Right)
                {
                    VchMenus.ShowGroundListMenu(CloseList);
                }

                return;
            }

            foreach (KeyValuePair<Rectangle, Action<MouseButtons>> h in hotspots)
            {
                if (h.Key.Contains(e.Location))
                {
                    // Opened after the mouse-down is finished (capture released), and
                    // never while another click is still being handled.
                    Action<MouseButtons> action = h.Value;
                    MouseButtons button = e.Button;
                    VchDebug.Log("list click " + button + " at " + e.Location);
                    BeginInvoke(new Action(() =>
                    {
                        if (handlingClick)
                        {
                            VchDebug.Log("list click ignored: re-entered");
                            return;
                        }

                        handlingClick = true;
                        try
                        {
                            action(button);
                            VchDebug.Log("list click handled");
                        }
                        catch (Exception ex)
                        {
                            VchDebug.Log("list click error " + ex);
                            Errors.Add(new Exception("VCH: " + ex.Message, ex), "VCH");
                        }
                        finally
                        {
                            handlingClick = false;
                        }
                    }));
                    return;
                }
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (dragging)
            {
                Point p = Cursor.Position;
                Location = new Point(p.X - dragOffset.X, p.Y - dragOffset.Y);
                return;
            }

            Rectangle h = fieldsRect.Contains(e.Location) ? fieldsRect
                : airportsRect.Contains(e.Location) ? airportsRect
                : closeRect.Contains(e.Location) ? closeRect : Rectangle.Empty;
            if (h != hover)
            {
                hover = h;
                RefreshList();
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (hover != Rectangle.Empty)
            {
                hover = Rectangle.Empty;
                RefreshList();
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (dragging)
            {
                dragging = false;
                Capture = false;
                VchSettings.GroundListLocation = Location;
                return;
            }

            if (e.Button == MouseButtons.Left && closeRect.Contains(e.Location))
            {
                CloseList();
            }
        }

        // ---- Drawing ----------------------------------------------------------

        private void Render()
        {
            Font font = MMI.eurofont_xsml;
            Color text = VchSettings.ResolveColour(VchColourItem.GlText, Colours.Identities.InteractiveText);
            Color dim = VchSettings.ResolveColour(VchColourItem.GlHeader, Colours.Identities.NonInteractiveText);
            Color windowBg = VchSettings.ResolveColour(VchColourItem.GlBackground, Colours.Identities.WindowBackground);
            Color titleBg = VchSettings.ResolveColour(VchColourItem.GlTitleBar, Colours.Identities.WindowBackground);
            Color titleText = VchSettings.ResolveColour(VchColourItem.GlTitleText, Colours.Identities.InteractiveText);
            int bgAlpha = Math.Max(1, VchSettings.GroundListBackground * 255 / 100);

            float charW;
            int rowH;
            using (Bitmap probe = new Bitmap(1, 1))
            using (Graphics g = Graphics.FromImage(probe))
            {
                charW = g.MeasureString("0000000000", font, PointF.Empty, StringFormat.GenericTypographic).Width / 10f;
                rowH = (int)Math.Ceiling(font.GetHeight(g)) + 2;
            }

            Column[] shownColumns = columns
                .Where(c => c.Header == FixedColumn || !VchSettings.IsGroundListColumnHidden(c.Header))
                .ToArray();

            // Same frame as vatSys' BaseForm: 2px border, 25px title bar, square
            // buttons one pixel inside it, the title centred in the window font.
            Font titleFont = MMI.eurofont_winsml;
            Color border = Colours.GetColour(Colours.Identities.WindowBorder);
            Color buttonIcon = Colours.GetColour(Colours.Identities.InteractiveText);
            Color buttonHover = Colours.GetColour(Colours.Identities.WindowButtonDepressed);

            string[] airports = currentAirports;
            string airportText = airports.Length == 0 ? "" : airports.Length <= 3 ? string.Join(" ", airports) : airports.Length + " APT";
            string mode = VchSettings.GroundListAirportsAuto ? "AUTO" : "";
            string filterText = (mode + " " + airportText).Trim();
            string title = "VCH GND" + (filterText.Length > 0 ? "  " + filterText : "") + "  (" + rows.Count + ")";
            float titleTextW;
            using (Bitmap probe = new Bitmap(1, 1))
            using (Graphics g = Graphics.FromImage(probe))
            {
                titleTextW = g.MeasureString(title, titleFont).Width;
            }

            int[] x = new int[shownColumns.Length + 1];
            x[0] = BorderW + Pad;
            for (int i = 0; i < shownColumns.Length; i++)
            {
                x[i + 1] = x[i] + (int)Math.Ceiling((shownColumns[i].Width + 1) * charW);
            }

            int button = TitleBarH - 2;

            // Wide enough for the centred title clear of the F/airport and X buttons, even with few columns.
            int width = Math.Max(x[shownColumns.Length] + Pad + BorderW, 2 * BorderW + 4 * button + (int)Math.Ceiling(titleTextW) + 2 * Pad);
            int bodyRows = Math.Max(1, rows.Count);
            int bodyTop = BorderW + TitleBarH + BorderW;
            int height = bodyTop + rowH + bodyRows * rowH + Pad + BorderW;

            titleRect = new Rectangle(BorderW, BorderW, width - 2 * BorderW, TitleBarH);
            fieldsRect = new Rectangle(titleRect.Left, titleRect.Top + 1, button, button);
            airportsRect = new Rectangle(fieldsRect.Right, titleRect.Top + 1, button, button);
            closeRect = new Rectangle(titleRect.Right - button, titleRect.Top + 1, button, button);
            hotspots.Clear();

            using (Bitmap bmp = new Bitmap(width, height, PixelFormat.Format32bppArgb))
            {
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.TextRenderingHint = TextRenderingHint.SingleBitPerPixelGridFit;
                    g.Clear(Color.FromArgb(bgAlpha, windowBg));

                    // Border and the line under the title bar: always solid, like the vatSys frame.
                    using (SolidBrush borderBrush = new SolidBrush(border))
                    {
                        g.FillRectangle(borderBrush, 0, 0, width, BorderW);
                        g.FillRectangle(borderBrush, 0, height - BorderW, width, BorderW);
                        g.FillRectangle(borderBrush, 0, 0, BorderW, height);
                        g.FillRectangle(borderBrush, width - BorderW, 0, BorderW, height);
                        g.FillRectangle(borderBrush, 0, titleRect.Bottom, width, BorderW);
                    }

                    // Title bar: solid, so it can always be grabbed and seen.
                    using (SolidBrush titleBrush = new SolidBrush(titleBg))
                    {
                        g.FillRectangle(titleBrush, titleRect);
                    }

                    using (SolidBrush hoverBrush = new SolidBrush(buttonHover))
                    {
                        if (hover == fieldsRect)
                        {
                            g.FillRectangle(hoverBrush, fieldsRect);
                        }

                        if (hover == airportsRect)
                        {
                            g.FillRectangle(hoverBrush, airportsRect);
                        }

                        if (hover == closeRect)
                        {
                            g.FillRectangle(hoverBrush, closeRect);
                        }
                    }

                    using (SolidBrush iconBrush = new SolidBrush(buttonIcon))
                    using (SolidBrush titleBrush = new SolidBrush(titleText))
                    using (StringFormat centre = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
                    {
                        g.DrawString("F", titleFont, iconBrush, fieldsRect, centre);
                        g.DrawString(title, titleFont, titleBrush, titleRect, centre);
                    }

                    // Airport button: the chart aerodrome symbol, a ring with a runway through it.
                    using (Pen ring = new Pen(buttonIcon, 1.5f))
                    using (Pen runway = new Pen(buttonIcon, 2f))
                    {
                        SmoothingMode oldMode = g.SmoothingMode;
                        g.SmoothingMode = SmoothingMode.AntiAlias;
                        Rectangle a = Rectangle.Inflate(airportsRect, -6, -6);
                        g.DrawEllipse(ring, a);
                        g.DrawLine(runway, a.Left - 2, a.Bottom + 2, a.Right + 2, a.Top - 2);
                        g.SmoothingMode = oldMode;
                    }

                    using (Pen icon = new Pen(buttonIcon, 2f))
                    {
                        g.DrawLine(icon, closeRect.Left + 5, closeRect.Top + 5, closeRect.Right - 5, closeRect.Bottom - 5);
                        g.DrawLine(icon, closeRect.Right - 5, closeRect.Top + 5, closeRect.Left + 5, closeRect.Bottom - 5);
                    }

                    // Column headers.
                    int y = bodyTop;
                    for (int i = 0; i < shownColumns.Length; i++)
                    {
                        DrawText(g, shownColumns[i].Header, font, dim, x[i], y);
                    }

                    using (Pen line = new Pen(Color.FromArgb(160, dim)))
                    {
                        g.DrawLine(line, x[0], y + rowH - 1, width - BorderW - Pad, y + rowH - 1);
                    }

                    y += rowH;
                    if (rows.Count == 0)
                    {
                        DrawText(g, "No aircraft on the ground", font, dim, x[0], y);
                    }

                    for (int ri = 0; ri < rows.Count; ri++)
                    {
                        Row row = rows[ri];
                        int index = ri;
                        for (int ci = 0; ci < shownColumns.Length; ci++)
                        {
                            Column col = shownColumns[ci];
                            string s = col.Text(row, index) ?? "";
                            if (s.Length > col.Width)
                            {
                                s = s.Substring(0, col.Width);
                            }

                            // The "-" placeholder (no state / no request) sits in the middle of its column.
                            int tx = x[ci];
                            if (s == "-")
                            {
                                tx += (int)Math.Round((col.Width - 1) * charW / 2);
                            }

                            DrawText(g, s, font, col.Colour?.Invoke(row, index) ?? text, tx, y);
                            if (col.Click != null)
                            {
                                Column c = col;
                                hotspots.Add(new KeyValuePair<Rectangle, Action<MouseButtons>>(
                                    new Rectangle(x[ci], y, x[ci + 1] - x[ci], rowH),
                                    b => c.Click(row, index, b)));
                            }
                        }

                        y += rowH;
                    }
                }

                if (Size != bmp.Size)
                {
                    Size = bmp.Size;
                }

                Layered.Update(this, bmp);
            }
        }

        private static void DrawText(Graphics g, string s, Font font, Color colour, int x, int y)
        {
            using (SolidBrush b = new SolidBrush(colour))
            {
                g.DrawString(s, font, b, x, y, StringFormat.GenericTypographic);
            }
        }

        private sealed class Row
        {
            public string Callsign;

            public FlightContext Ctx;

            public FlightData Data;

            public bool Arrival;
        }

        private sealed class Column
        {
            public readonly string Header;

            public readonly int Width;

            public readonly Func<Row, int, string> Text;

            public readonly Func<Row, int, Color?> Colour;

            public readonly Action<Row, int, MouseButtons> Click;

            public Column(string header, int width, Func<Row, int, string> text, Func<Row, int, Color?> colour, Action<Row, int, MouseButtons> click)
            {
                Header = header;
                Width = width;
                Text = text;
                Colour = colour;
                Click = click;
            }
        }

        /// <summary>UpdateLayeredWindow with a 32-bit ARGB bitmap.</summary>
        private static class Layered
        {
            private const int ULW_ALPHA = 2;

            private const byte AC_SRC_OVER = 0;

            private const byte AC_SRC_ALPHA = 1;

            public static void Update(Form form, Bitmap bmp)
            {
                IntPtr screenDc = GetDC(IntPtr.Zero);
                IntPtr memDc = CreateCompatibleDC(screenDc);
                IntPtr hBitmap = IntPtr.Zero;
                IntPtr old = IntPtr.Zero;
                try
                {
                    hBitmap = bmp.GetHbitmap(Color.FromArgb(0));
                    old = SelectObject(memDc, hBitmap);
                    POINT dst = new POINT { X = form.Left, Y = form.Top };
                    SIZE size = new SIZE { CX = bmp.Width, CY = bmp.Height };
                    POINT src = new POINT();
                    BLENDFUNCTION blend = new BLENDFUNCTION
                    {
                        BlendOp = AC_SRC_OVER,
                        BlendFlags = 0,
                        SourceConstantAlpha = 255,
                        AlphaFormat = AC_SRC_ALPHA,
                    };
                    UpdateLayeredWindow(form.Handle, screenDc, ref dst, ref size, memDc, ref src, 0, ref blend, ULW_ALPHA);
                }
                finally
                {
                    ReleaseDC(IntPtr.Zero, screenDc);
                    if (hBitmap != IntPtr.Zero)
                    {
                        SelectObject(memDc, old);
                        DeleteObject(hBitmap);
                    }

                    DeleteDC(memDc);
                }
            }

            [StructLayout(LayoutKind.Sequential)]
            private struct POINT
            {
                public int X;

                public int Y;
            }

            [StructLayout(LayoutKind.Sequential)]
            private struct SIZE
            {
                public int CX;

                public int CY;
            }

            [StructLayout(LayoutKind.Sequential, Pack = 1)]
            private struct BLENDFUNCTION
            {
                public byte BlendOp;

                public byte BlendFlags;

                public byte SourceConstantAlpha;

                public byte AlphaFormat;
            }

            [DllImport("user32.dll", SetLastError = true)]
            private static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref POINT pptDst, ref SIZE psize, IntPtr hdcSrc, ref POINT pprSrc, int crKey, ref BLENDFUNCTION pblend, int dwFlags);

            [DllImport("user32.dll")]
            private static extern IntPtr GetDC(IntPtr hWnd);

            [DllImport("user32.dll")]
            private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

            [DllImport("gdi32.dll")]
            private static extern IntPtr CreateCompatibleDC(IntPtr hDC);

            [DllImport("gdi32.dll")]
            private static extern bool DeleteDC(IntPtr hdc);

            [DllImport("gdi32.dll")]
            private static extern IntPtr SelectObject(IntPtr hDC, IntPtr hObject);

            [DllImport("gdi32.dll")]
            private static extern bool DeleteObject(IntPtr hObject);
        }
    }

    /// <summary>Win32 calls for keeping the ground list above vatSys only.</summary>
    internal static class ZOrder
    {
        public delegate void WinEventProc(IntPtr hook, uint evt, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);

        private const uint EVENT_SYSTEM_FOREGROUND = 0x0003;
        private const uint WINEVENT_OUTOFCONTEXT = 0x0000;
        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOMOVE = 0x0002;
        private const uint SWP_NOACTIVATE = 0x0010;
        private const uint SWP_NOOWNERZORDER = 0x0200;

        private static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        private static readonly IntPtr HWND_NOTOPMOST = new IntPtr(-2);

        private static readonly uint OwnProcess = (uint)System.Diagnostics.Process.GetCurrentProcess().Id;

        public static bool IsOwnProcess(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero)
            {
                return false;
            }

            GetWindowThreadProcessId(hwnd, out uint pid);
            return pid == OwnProcess;
        }

        public static void SetTopMost(IntPtr hwnd, bool top) =>
            SetWindowPos(hwnd, top ? HWND_TOPMOST : HWND_NOTOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOOWNERZORDER);

        public static void PlaceBehind(IntPtr hwnd, IntPtr other) =>
            SetWindowPos(hwnd, other, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOOWNERZORDER);

        /// <summary>Called on the installing (GUI) thread whenever any window comes to the foreground.</summary>
        public static IntPtr HookForeground(WinEventProc proc) =>
            SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, proc, 0, 0, WINEVENT_OUTOFCONTEXT);

        public static void Unhook(IntPtr hook) => UnhookWinEvent(hook);

        [DllImport("user32.dll")]
        public static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

        [DllImport("user32.dll")]
        private static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr hmodWinEventProc, WinEventProc lpfnWinEventProc, uint idProcess, uint idThread, uint dwFlags);

        [DllImport("user32.dll")]
        private static extern bool UnhookWinEvent(IntPtr hWinEventHook);
    }
}
