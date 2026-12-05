using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using vatsys;

namespace VCH
{
    /// <summary>
    /// Manual airport choice for the ground list, opened from its F menu: every
    /// airport with an aerodrome sector in the profile (the same list AUTO uses for
    /// APP / CTR), each with an Active toggle.
    /// <para>
    /// Owned by vatSys' main window, so it minimises with vatSys. It is kept above
    /// the ground list while vatSys is in front and drops behind another program
    /// together with vatSys (GroundListWindow.ApplyZOrder calls FollowList).
    /// </para>
    /// </summary>
    internal sealed class AirportSelectWindow : BaseForm
    {
        private const int RowHeight = 28;

        private const int LabelWidth = 60;

        private const int ButtonWidth = 70;

        private const int CellWidth = 12 + LabelWidth + ButtonWidth;

        private const int MaxRowsPerColumn = 15;

        private static AirportSelectWindow instance;

        private readonly List<Action> refreshers = new List<Action>();

        private AirportSelectWindow()
        {
            Name = "VCHAirports";
            Text = "VCH GND Airports";
            HasMinimizeButton = false;
            HasMaximizeButton = false;
            Resizeable = false;
            MiddleClickClose = true;
            HideOnClose = false;
            StartPosition = FormStartPosition.Manual;

            // Sector airports, plus any still active from before (so they can be unticked).
            List<string> airports = GroundListAirportFilter.SectorAirports()
                .Concat(VchSettings.GroundListAirports)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(a => a, StringComparer.OrdinalIgnoreCase)
                .ToList();

            int y = 10;
            Controls.Add(new TextLabel
            {
                Text = airports.Count == 0 ? "No aerodrome sectors in this profile" : "Tick the airports to show (none = all)",
                TextAlign = ContentAlignment.MiddleLeft,
                Location = new Point(12, y),
                Size = new Size(3 * CellWidth, 22),
                ForeColor = Colours.GetColour(Colours.Identities.NonInteractiveText),
            });
            y += 26;

            int columns = Math.Max(1, (airports.Count + MaxRowsPerColumn - 1) / MaxRowsPerColumn);
            int rowsPerColumn = Math.Max(1, (airports.Count + columns - 1) / columns);
            for (int i = 0; i < airports.Count; i++)
            {
                AddAirport(airports[i], (i / rowsPerColumn) * CellWidth, y + (i % rowsPerColumn) * (RowHeight + 2));
            }

            int bottom = y + rowsPerColumn * (RowHeight + 2) + 6;
            int width = Math.Max(2, columns) * CellWidth + 12;

            GenericButton none = new GenericButton
            {
                Text = "None",
                Size = new Size(ButtonWidth, RowHeight),
                Location = new Point(12, bottom),
            };
            none.Click += (s, e) => VchSettings.GroundListAirports = new string[0];
            Controls.Add(none);

            GenericButton close = new GenericButton
            {
                Text = "Close",
                Size = new Size(ButtonWidth, RowHeight),
                Location = new Point(width - 12 - ButtonWidth, bottom),
            };
            close.Click += (s, e) => Close();
            Controls.Add(close);
            ClientSize = new Size(width, bottom + RowHeight + 10);

            VchSettings.Changed += OnSettingsChanged;
            RefreshAll();
        }

        public static bool IsOpen => instance != null && !instance.IsDisposed && instance.Visible;

        /// <summary>Opens (or brings back) the window next to the given point, e.g. the ground list.</summary>
        public static void ShowWindow(Point near)
        {
            if (instance == null || instance.IsDisposed)
            {
                instance = new AirportSelectWindow();
                Rectangle area = Screen.FromPoint(near).WorkingArea;
                instance.Location = new Point(
                    Math.Max(area.Left, Math.Min(near.X, area.Right - instance.Width)),
                    Math.Max(area.Top, Math.Min(near.Y, area.Bottom - instance.Height)));
            }

            Form main = SettingsWindow.MainForm;
            if (main != null && !main.IsDisposed)
            {
                instance.Show(main);
            }
            else
            {
                instance.Show();
            }

            ZOrder.SetTopMost(instance.Handle, true);
            instance.Activate();
        }

        public static void CloseWindow()
        {
            if (IsOpen)
            {
                instance.Close();
            }
        }

        /// <summary>
        /// Called after the ground list set its own place: above it (and everything
        /// else) while vatSys is in front, otherwise just behind the program in front.
        /// </summary>
        public static void FollowList(bool vatSysActive, IntPtr foreground)
        {
            if (!IsOpen || !instance.IsHandleCreated)
            {
                return;
            }

            if (vatSysActive)
            {
                ZOrder.SetTopMost(instance.Handle, true);
            }
            else
            {
                ZOrder.SetTopMost(instance.Handle, false);
                if (foreground != IntPtr.Zero)
                {
                    ZOrder.PlaceBehind(instance.Handle, foreground);
                }
            }
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            VchSettings.Changed -= OnSettingsChanged;
            if (ReferenceEquals(instance, this))
            {
                instance = null;
            }

            base.OnFormClosed(e);
        }

        private void OnSettingsChanged(object sender, EventArgs e)
        {
            if (IsDisposed || !IsHandleCreated)
            {
                return;
            }

            BeginInvoke(new Action(RefreshAll));
        }

        private void RefreshAll()
        {
            if (IsDisposed)
            {
                return;
            }

            foreach (Action refresh in refreshers)
            {
                refresh();
            }
        }

        private void AddAirport(string icao, int x, int y)
        {
            Controls.Add(new TextLabel
            {
                Text = icao,
                TextAlign = ContentAlignment.MiddleLeft,
                Location = new Point(x + 12, y),
                Size = new Size(LabelWidth, RowHeight),
            });

            GenericButton active = new GenericButton
            {
                Text = "Active",
                Location = new Point(x + 12 + LabelWidth, y),
                Size = new Size(ButtonWidth, RowHeight),
            };
            active.Click += (s, e) =>
            {
                List<string> list = VchSettings.GroundListAirports.ToList();
                if (!list.Remove(icao))
                {
                    list.Add(icao);
                }

                // Ticking an airport here means manual mode.
                VchSettings.GroundListAirports = list.ToArray();
                VchSettings.GroundListAirportsAuto = false;
            };
            Controls.Add(active);

            refreshers.Add(() =>
            {
                bool on = VchSettings.GroundListAirports.Contains(icao, StringComparer.OrdinalIgnoreCase);
                active.BackColor = Colours.GetColour(on ? Colours.Identities.WindowButtonSelected : Colours.Identities.WindowBackground);
                active.ForeColor = Colours.GetColour(on ? Colours.Identities.WindowBackground : Colours.Identities.InteractiveText);
                active.Invalidate();
            });
        }
    }
}
