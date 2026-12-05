using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using vatsys;

namespace VCH
{
    /// <summary>
    /// The popup menus opened from label items (original: OpenPopupList /
    /// OpenPopupEdit), drawn with vatSys' own menu renderer and font.
    /// </summary>
    internal static class VchMenus
    {
        private static ContextMenuStrip open;

        /// <summary>Original "Request menu" (TAG_FUNC_VCH_RMEN).</summary>
        public static void ShowRequestMenu(FlightContext ctx)
        {
            ContextMenuStrip menu = NewMenu("Request menu");
            FlightData f = VchData.Snapshot(ctx.Callsign);

            if (!VchData.IsAmendable(ctx.Fdr))
            {
                menu.Items.Add(new ToolStripMenuItem("Aircraft tracked by someone else!") { Enabled = false });
                Show(menu);
                return;
            }

            foreach (char type in VchData.RequestTypes)
            {
                if (!VchSettings.IsRequestOptionVisible(type))
                {
                    continue;
                }

                // Disabled once the aircraft is already there (original: "Aircraft already cleared!" etc).
                bool done = VchData.IsFulfilled(f, type);
                char t = type;
                ToolStripMenuItem item = new ToolStripMenuItem(VchData.RequestName(type))
                {
                    Enabled = !done,
                    Checked = f.Request?.Type == type,
                };
                item.Click += (s, e) => VchData.SetRequest(ctx.Callsign, t);
                menu.Items.Add(item);
            }

            ToolStripMenuItem none = new ToolStripMenuItem("No request") { Enabled = f.Request != null };
            none.Click += (s, e) => VchData.ClearRequest(ctx.Callsign);
            menu.Items.Add(none);

            if (f.Request != null)
            {
                AddQueueItems(menu, ctx.Callsign, f.Request.Type);
            }

            menu.Items.Add(new ToolStripSeparator());
            ToolStripMenuItem state = new ToolStripMenuItem("Ground state");
            AddStateItems(state.DropDownItems, ctx.Callsign, f);
            Style(state.DropDown);
            menu.Items.Add(state);

            Show(menu);
        }

        /// <summary>
        /// New in the vatSys port: sets VCH's clearance flag and ground state, which
        /// EuroScope provided itself.
        /// </summary>
        public static void ShowStateMenu(FlightContext ctx)
        {
            ContextMenuStrip menu = NewMenu("Ground state");
            AddStateItems(menu.Items, ctx.Callsign, VchData.Snapshot(ctx.Callsign));
            Show(menu);
        }

        private static void AddStateItems(ToolStripItemCollection items, string callsign, FlightData f)
        {
            VchDebug.Log("state menu for " + callsign + " state " + f.State + " clr " + f.Cleared);
            ToolStripMenuItem cleared = new ToolStripMenuItem("Cleared (CLR)") { Checked = f.Cleared };
            cleared.Click += (s, e) => VchData.SetCleared(callsign, !f.Cleared);
            items.Add(cleared);
            items.Add(new ToolStripSeparator());

            foreach (GroundState gs in (GroundState[])Enum.GetValues(typeof(GroundState)))
            {
                GroundState g = gs;
                string caption = g == GroundState.None ? "No state" : VchData.StateText(g) + "  " + VchData.RequestName(VchData.StateChar(g));
                ToolStripMenuItem item = new ToolStripMenuItem(caption) { Checked = f.State == g };
                item.Click += (s, e) =>
                {
                    VchData.SetState(callsign, g);

                    // Startup or later implies a clearance.
                    if (g != GroundState.None)
                    {
                        VchData.SetCleared(callsign, true);
                    }
                };
                items.Add(item);
            }

            items.Add(new ToolStripSeparator());
            ToolStripMenuItem reset = new ToolStripMenuItem("Reset all VCH data");
            reset.Click += (s, e) => VchData.Reset(callsign);
            items.Add(reset);
        }

        /// <summary>Original "Hold Short menu" with its "Enter Hold Short" edit box.</summary>
        public static void ShowHoldShortMenu(FlightContext ctx)
        {
            ContextMenuStrip menu = NewMenu("Hold Short menu");
            FlightData f = VchData.Snapshot(ctx.Callsign);

            ToolStripTextBox box = new ToolStripTextBox
            {
                MaxLength = 5,
                Text = f.HoldShort,
                CharacterCasing = CharacterCasing.Upper,
                AutoSize = false,
                Width = 90,
                BorderStyle = BorderStyle.FixedSingle,
                Font = MMI.eurofont_winsml,
                ToolTipText = "Enter Hold Short (max 5), Enter to set",
            };
            box.BackColor = Colours.GetColour(Colours.Identities.WindowBackground);
            box.ForeColor = Colours.GetColour(Colours.Identities.InteractiveText);
            box.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Enter)
                {
                    e.SuppressKeyPress = true;
                    VchData.SetHoldShort(ctx.Callsign, box.Text);
                    menu.Close();
                }
                else if (e.KeyCode == Keys.Escape)
                {
                    e.SuppressKeyPress = true;
                    menu.Close();
                }
            };
            menu.Items.Add(box);

            // The original planned "all taxiways of the current airport" here; vatSys
            // knows the runways, so those are offered as one-click entries.
            List<string> runways = RunwaysOf(ctx.Fdr?.DepAirport)
                .Concat(RunwaysOf(ctx.Fdr?.DesAirport))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(16)
                .ToList();
            if (runways.Count > 0)
            {
                menu.Items.Add(new ToolStripSeparator());
                foreach (string rwy in runways)
                {
                    string r = rwy;
                    ToolStripMenuItem item = new ToolStripMenuItem(r) { Checked = string.Equals(f.HoldShort, r, StringComparison.OrdinalIgnoreCase) };
                    item.Click += (s, e) => VchData.SetHoldShort(ctx.Callsign, r);
                    menu.Items.Add(item);
                }
            }

            menu.Items.Add(new ToolStripSeparator());
            ToolStripMenuItem none = new ToolStripMenuItem("No Hold Short") { Enabled = f.HoldShort.Length > 0 };
            none.Click += (s, e) => VchData.SetHoldShort(ctx.Callsign, "");
            menu.Items.Add(none);

            menu.Opened += (s, e) => box.Focus();
            Show(menu);
        }

        /// <summary>
        /// Request menu: the queue of this request type (C1, C2 ...). Type a number
        /// and press Enter to move the request to that place; the others move down one.
        /// </summary>
        private static void AddQueueItems(ContextMenuStrip menu, string callsign, char type)
        {
            int pos = VchData.QueuePosition(callsign, out int count);
            if (pos <= 0)
            {
                return;
            }

            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(new ToolStripLabel("Sequence " + type + pos + " of " + count + ", new place + Enter:")
            {
                ForeColor = Colours.GetColour(Colours.Identities.NonInteractiveText),
                Font = MMI.eurofont_winsml,
            });

            ToolStripTextBox box = NewTextBox(3, pos.ToString(), "Place 1-" + count + ", Enter to move");
            box.Enabled = count > 1;
            box.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Enter)
                {
                    e.SuppressKeyPress = true;
                    if (int.TryParse(box.Text.Trim(), out int p) && p > 0)
                    {
                        VchData.MoveRequest(callsign, p);
                    }

                    menu.Close();
                }
                else if (e.KeyCode == Keys.Escape)
                {
                    e.SuppressKeyPress = true;
                    menu.Close();
                }
                else if (!(e.KeyCode >= Keys.D0 && e.KeyCode <= Keys.D9) && !(e.KeyCode >= Keys.NumPad0 && e.KeyCode <= Keys.NumPad9)
                    && e.KeyCode != Keys.Back && e.KeyCode != Keys.Delete && e.KeyCode != Keys.Left && e.KeyCode != Keys.Right)
                {
                    e.SuppressKeyPress = true;
                }
            };
            box.Click += (s, e) => box.SelectAll();
            menu.Items.Add(box);

            ToolStripMenuItem first = new ToolStripMenuItem("Move to first (" + type + "1)") { Enabled = pos > 1 };
            first.Click += (s, e) => VchData.MoveRequest(callsign, 1);
            menu.Items.Add(first);
            ToolStripMenuItem up = new ToolStripMenuItem("Move up") { Enabled = pos > 1 };
            up.Click += (s, e) => VchData.MoveRequest(callsign, pos - 1);
            menu.Items.Add(up);
            ToolStripMenuItem down = new ToolStripMenuItem("Move down") { Enabled = pos < count };
            down.Click += (s, e) => VchData.MoveRequest(callsign, pos + 1);
            menu.Items.Add(down);
            ToolStripMenuItem last = new ToolStripMenuItem("Move to last (" + type + count + ")") { Enabled = pos < count };
            last.Click += (s, e) => VchData.MoveRequest(callsign, count);
            menu.Items.Add(last);
        }

        /// <summary>Ground list: type a number to move the aircraft to that place in the list.</summary>
        public static void ShowSequenceMenu(string callsign, int current, int count, Action<int> moveTo)
        {
            ContextMenuStrip menu = NewMenu(callsign + "  #" + current);
            ToolStripTextBox box = NewTextBox(3, current.ToString(), "Position 1-" + count + ", Enter to move");
            box.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Enter)
                {
                    e.SuppressKeyPress = true;
                    if (int.TryParse(box.Text.Trim(), out int pos) && pos > 0)
                    {
                        moveTo(pos);
                    }

                    menu.Close();
                }
                else if (e.KeyCode == Keys.Escape)
                {
                    e.SuppressKeyPress = true;
                    menu.Close();
                }
                else if (!(e.KeyCode >= Keys.D0 && e.KeyCode <= Keys.D9) && !(e.KeyCode >= Keys.NumPad0 && e.KeyCode <= Keys.NumPad9)
                    && e.KeyCode != Keys.Back && e.KeyCode != Keys.Delete && e.KeyCode != Keys.Left && e.KeyCode != Keys.Right)
                {
                    e.SuppressKeyPress = true;
                }
            };
            menu.Items.Add(box);
            menu.Items.Add(new ToolStripSeparator());

            ToolStripMenuItem top = new ToolStripMenuItem("Move to top") { Enabled = current > 1 };
            top.Click += (s, e) => moveTo(1);
            menu.Items.Add(top);
            ToolStripMenuItem up = new ToolStripMenuItem("Move up") { Enabled = current > 1 };
            up.Click += (s, e) => moveTo(current - 1);
            menu.Items.Add(up);
            ToolStripMenuItem down = new ToolStripMenuItem("Move down") { Enabled = current < count };
            down.Click += (s, e) => moveTo(current + 1);
            menu.Items.Add(down);
            ToolStripMenuItem bottom = new ToolStripMenuItem("Move to bottom") { Enabled = current < count };
            bottom.Click += (s, e) => moveTo(count);
            menu.Items.Add(bottom);

            menu.Opened += (s, e) =>
            {
                box.Focus();
                box.SelectAll();
            };
            Show(menu);
        }

        /// <summary>Ground list title bar: background, settings and close.</summary>
        public static void ShowGroundListMenu(Action close)
        {
            ContextMenuStrip menu = NewMenu("VCH ground list");

            ToolStripMenuItem background = new ToolStripMenuItem("Background");
            foreach (int pct in new[] { 0, 25, 50, 75, 100 })
            {
                int p = pct;
                ToolStripMenuItem item = new ToolStripMenuItem(p == 0 ? "Transparent" : p + "%") { Checked = VchSettings.GroundListBackground == p };
                item.Click += (s, e) => VchSettings.GroundListBackground = p;
                background.DropDownItems.Add(item);
            }

            Style(background.DropDown);
            menu.Items.Add(background);

            ToolStripMenuItem topMost = new ToolStripMenuItem("Always on top") { Checked = VchSettings.GroundListTopMost };
            topMost.Click += (s, e) => VchSettings.GroundListTopMost = !VchSettings.GroundListTopMost;
            menu.Items.Add(topMost);

            ToolStripMenuItem settings = new ToolStripMenuItem("Colours / VCH settings...");
            settings.Click += (s, e) => SettingsWindow.ShowSettings();
            menu.Items.Add(settings);

            menu.Items.Add(new ToolStripSeparator());
            ToolStripMenuItem hide = new ToolStripMenuItem("Close list");
            hide.Click += (s, e) => close();
            menu.Items.Add(hide);
            Show(menu);
        }

        /// <summary>
        /// The "F" button of the ground list: AUTO or manual airports (picked with the
        /// airport button next to it), and the columns to show. Stays open while
        /// ticking, so several things can be changed at once.
        /// </summary>
        public static void ShowGroundListColumnsMenu(IEnumerable<string> headers)
        {
            ContextMenuStrip menu = NewMenu("Airports");

            ToolStripMenuItem auto = new ToolStripMenuItem("AUTO") { Checked = VchSettings.GroundListAirportsAuto };
            ToolStripMenuItem manual = new ToolStripMenuItem("Manual") { Checked = !VchSettings.GroundListAirportsAuto };
            auto.Click += (s, e) =>
            {
                VchSettings.GroundListAirportsAuto = true;
                auto.Checked = true;
                manual.Checked = false;
            };
            manual.Click += (s, e) =>
            {
                VchSettings.GroundListAirportsAuto = false;
                auto.Checked = false;
                manual.Checked = true;
            };
            menu.Items.Add(auto);
            menu.Items.Add(manual);

            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(new ToolStripLabel("Columns")
            {
                ForeColor = Colours.GetColour(Colours.Identities.NonInteractiveText),
                Font = MMI.eurofont_winsml,
            });
            menu.Items.Add(new ToolStripSeparator());
            foreach (string header in headers)
            {
                string h = header;
                ToolStripMenuItem item = new ToolStripMenuItem(h) { Checked = !VchSettings.IsGroundListColumnHidden(h) };
                item.Click += (s, e) =>
                {
                    item.Checked = !item.Checked;
                    VchSettings.SetGroundListColumnHidden(h, !item.Checked);
                };
                menu.Items.Add(item);
            }

            menu.Closing += (s, e) =>
            {
                if (e.CloseReason == ToolStripDropDownCloseReason.ItemClicked)
                {
                    e.Cancel = true;
                }
            };

            Show(menu);
        }

        private static ToolStripTextBox NewTextBox(int maxLength, string text, string tip)
        {
            ToolStripTextBox box = new ToolStripTextBox
            {
                MaxLength = maxLength,
                Text = text,
                CharacterCasing = CharacterCasing.Upper,
                AutoSize = false,
                Width = 90,
                BorderStyle = BorderStyle.FixedSingle,
                Font = MMI.eurofont_winsml,
                ToolTipText = tip,
            };
            box.BackColor = Colours.GetColour(Colours.Identities.WindowBackground);
            box.ForeColor = Colours.GetColour(Colours.Identities.InteractiveText);
            return box;
        }

        private static IEnumerable<string> RunwaysOf(string icao)
        {
            Airspace2.Airport airport = VchData.FindAirport(icao);
            if (airport?.Runways == null)
            {
                return Enumerable.Empty<string>();
            }

            return airport.Runways.Where(r => !string.IsNullOrWhiteSpace(r?.Name)).Select(r => r.Name.Trim()).OrderBy(n => n, StringComparer.OrdinalIgnoreCase);
        }

        private static ContextMenuStrip NewMenu(string title)
        {
            ContextMenuStrip menu = new ContextMenuStrip { ShowImageMargin = false, ShowCheckMargin = true };
            Style(menu);
            menu.Items.Add(new ToolStripLabel(title)
            {
                ForeColor = Colours.GetColour(Colours.Identities.NonInteractiveText),
                Font = MMI.eurofont_winsml,
            });
            menu.Items.Add(new ToolStripSeparator());
            return menu;
        }

        private static void Style(ToolStripDropDown menu)
        {
            // Not vatSys' MenuRenderer: it overflows the stack on plugin menus (see VchMenuRenderer).
            menu.Renderer = VchMenuRenderer.Instance;

            menu.Font = MMI.eurofont_winsml;
            menu.BackColor = Colours.GetColour(Colours.Identities.WindowBackground);
            menu.ForeColor = Colours.GetColour(Colours.Identities.InteractiveText);
        }

        private static void Show(ContextMenuStrip menu)
        {
            if (open != null && !open.IsDisposed)
            {
                open.Close();
            }

            open = menu;

            // Disposed after it closes; deferred so the clicked item's handler runs first.
            menu.Closed += (s, e) =>
            {
                if (menu.IsHandleCreated && !menu.IsDisposed)
                {
                    menu.BeginInvoke(new Action(() => DisposeMenu(menu)));
                }
            };

            Point at = Cursor.Position;
            VchDebug.Log("menu show: " + (menu.Items.Count > 0 ? menu.Items[0].Text : "?"));
            menu.Show(at);
            VchDebug.Log("menu shown");
        }

        /// <summary>
        /// Puts the open menu back above the ground list after the list made itself
        /// topmost again (it does on every settings change, e.g. a column ticked).
        /// </summary>
        public static void BringOpenMenuToFront()
        {
            if (open != null && !open.IsDisposed && open.Visible && open.IsHandleCreated)
            {
                ZOrder.SetTopMost(open.Handle, true);
            }
        }

        private static void DisposeMenu(ContextMenuStrip menu)
        {
            if (ReferenceEquals(open, menu))
            {
                open = null;
            }

            if (!menu.IsDisposed)
            {
                menu.Dispose();
            }
        }
    }
}
