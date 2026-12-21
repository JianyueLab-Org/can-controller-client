using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Reflection;
using System.Windows.Forms;
using vatsys;

namespace VCH
{
    /// <summary>
    /// Settings > VCH. Every ".vch" chat command of the original is a row here;
    /// changes apply and save immediately. Built from vatSys' own window frame
    /// and controls so it looks like any other vatSys window.
    /// </summary>
    internal sealed class SettingsWindow : BaseForm
    {
        private const int RowHeight = 28;

        private const int LabelWidth = 190;

        private const int ButtonWidth = 120;

        private const int ColumnWidth = 12 + LabelWidth + ButtonWidth + 12;

        private static readonly FieldInfo MainFormField = typeof(MMI).GetField("MainForm", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);

        private static SettingsWindow instance;

        /// <summary>vatSys' main window, the owner for VCH's own windows.</summary>
        internal static Form MainForm => MainFormField?.GetValue(null) as Form;

        private readonly List<Action> refreshers = new List<Action>();

        private SettingsWindow()
        {
            Name = "VCHSettings";
            Text = "VCH " + VchPlugin.Version;
            HasMinimizeButton = false;
            HasMaximizeButton = false;
            Resizeable = false;
            MiddleClickClose = true;
            HideOnClose = false;
            StartPosition = FormStartPosition.CenterParent;

            // ---- Left column: behaviour ----
            int x = 0;
            int y = 10;
            AddHeader("General", x, ref y);
            AddToggle("Blinking", x, ref y, () => VchSettings.Blink, v => VchSettings.Blink = v);

            AddHeader("Request menu options", x, ref y);
            foreach (char type in VchData.RequestTypes)
            {
                char t = type;
                AddToggle(VchData.RequestName(t), x, ref y, () => VchSettings.IsRequestOptionVisible(t), v => VchSettings.SetRequestOptionVisible(t, v));
            }

            AddHeader("Leading zero", x, ref y);
            foreach (char type in VchData.RequestTypes)
            {
                char t = type;
                AddLeadZero(VchData.RequestName(t), x, ref y, t);
            }

            AddHeader("CTL / CFT", x, ref y);
            AddNumber("CTL distance NM", x, ref y, () => VchSettings.CtlDistance, v => VchSettings.CtlDistance = v);
            AddNumber("CTL blink distance NM", x, ref y, () => VchSettings.CtlBlinkDistance, v => VchSettings.CtlBlinkDistance = v);
            AddNumber("CTL speed KT", x, ref y, () => VchSettings.CtlSpeed, v => VchSettings.CtlSpeed = v);
            AddToggle("CTL needs tracking", x, ref y, () => !VchSettings.CtlNoTrackingRequired, v => VchSettings.CtlNoTrackingRequired = !v);
            AddNumber("CFT distance NM", x, ref y, () => VchSettings.CftDistance, v => VchSettings.CftDistance = v);
            int leftBottom = y;

            // ---- Right column: texts and colours ----
            x = ColumnWidth;
            y = 10;
            AddHeader("Reminder", x, ref y);
            AddText("Reminder on text", x, ref y, () => VchSettings.ReminderOn, v => VchSettings.ReminderOn = v);
            AddText("Reminder off text", x, ref y, () => VchSettings.ReminderOff, v => VchSettings.ReminderOff = v);

            AddHeader("Colours", x, ref y);
            foreach (VchColourItem item in (VchColourItem[])Enum.GetValues(typeof(VchColourItem)))
            {
                if (!VchSettings.IsGroundListColour(item))
                {
                    AddColour(item, x, ref y);
                }
            }

            AddHeader("Data", x, ref y);
            GenericButton clear = AddButtonRow("All requests / flags", x, ref y);
            clear.Text = "Clear All";
            clear.Click += (s, e) =>
            {
                VchData.ResetAll();
                GroundSequence.Clear();
            };

            int rightBottom = y;

            // ---- Third column: ground list colours ----
            x = 2 * ColumnWidth;
            y = 10;
            AddHeader("Ground list colours", x, ref y);
            foreach (VchColourItem item in (VchColourItem[])Enum.GetValues(typeof(VchColourItem)))
            {
                if (VchSettings.IsGroundListColour(item))
                {
                    AddColour(item, x, ref y);
                }
            }

            y = Math.Max(Math.Max(y, leftBottom), rightBottom) + 8;
            GenericButton close = new GenericButton
            {
                Text = "Close",
                Size = new Size(ButtonWidth, RowHeight),
                Location = new Point(3 * ColumnWidth - 12 - ButtonWidth, y),
            };
            close.Click += (s, e) => Close();
            Controls.Add(close);
            ClientSize = new Size(3 * ColumnWidth, y + RowHeight + 10);

            VchSettings.Changed += OnSettingsChanged;
            RefreshAll();
        }

        public static void ShowSettings()
        {
            if (instance == null || instance.IsDisposed)
            {
                instance = new SettingsWindow();
            }

            Form main = MainForm;
            if (!instance.Visible && main != null && !main.IsDisposed)
            {
                instance.Owner = main;
            }

            instance.Show(main);
            instance.Activate();
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            VchSettings.Changed -= OnSettingsChanged;
            base.OnFormClosed(e);
        }

        private void OnSettingsChanged(object sender, EventArgs e)
        {
            if (IsDisposed)
            {
                return;
            }

            if (InvokeRequired)
            {
                BeginInvoke(new Action(RefreshAll));
            }
            else
            {
                RefreshAll();
            }
        }

        private void RefreshAll()
        {
            foreach (Action refresh in refreshers)
            {
                refresh();
            }
        }

        // ---- Row builders ---------------------------------------------------

        private void AddHeader(string text, int x, ref int y)
        {
            Controls.Add(new TextLabel
            {
                Text = text,
                TextAlign = ContentAlignment.MiddleLeft,
                Location = new Point(x + 12, y),
                Size = new Size(LabelWidth + ButtonWidth, 22),
                ForeColor = Colours.GetColour(Colours.Identities.NonInteractiveText),
            });
            y += 24;
        }

        private void AddCaption(string caption, int x, int y)
        {
            Controls.Add(new TextLabel
            {
                Text = caption,
                TextAlign = ContentAlignment.MiddleLeft,
                Location = new Point(x + 12, y),
                Size = new Size(LabelWidth, RowHeight),
            });
        }

        private GenericButton AddButtonRow(string caption, int x, ref int y)
        {
            AddCaption(caption, x, y);
            GenericButton button = new GenericButton
            {
                Location = new Point(x + 12 + LabelWidth, y),
                Size = new Size(ButtonWidth, RowHeight),
            };
            Controls.Add(button);
            y += RowHeight + 2;
            return button;
        }

        private void AddToggle(string caption, int x, ref int y, Func<bool> get, Action<bool> set)
        {
            GenericButton button = AddButtonRow(caption, x, ref y);
            button.Click += (s, e) => set(!get());
            refreshers.Add(() => SetToggle(button, get()));
        }

        private void AddLeadZero(string caption, int x, ref int y, char type)
        {
            GenericButton button = AddButtonRow(caption, x, ref y);
            button.Click += (s, e) =>
            {
                LeadZeroMode next = VchSettings.GetLeadZero(type) == LeadZeroMode.WhenTenOrMore ? LeadZeroMode.None : VchSettings.GetLeadZero(type) + 1;
                VchSettings.SetLeadZero(type, next);
            };
            refreshers.Add(() =>
            {
                switch (VchSettings.GetLeadZero(type))
                {
                    case LeadZeroMode.None: button.Text = "Never"; break;
                    case LeadZeroMode.Always: button.Text = "Always"; break;
                    default: button.Text = "From 10"; break;
                }
            });
        }

        private TextField AddField(string caption, int x, ref int y, int maxLength)
        {
            AddCaption(caption, x, y);
            TextField field = new TextField
            {
                MaxLength = maxLength,
                Font = MMI.eurofont_winsml,
                TextAlign = HorizontalAlignment.Center,
                AutoSize = false,
                Location = new Point(x + 12 + LabelWidth, y + 3),
                Size = new Size(ButtonWidth, RowHeight - 6),
            };
            Controls.Add(field);
            y += RowHeight + 2;
            return field;
        }

        private void AddNumber(string caption, int x, ref int y, Func<double> get, Action<double> set)
        {
            TextField field = AddField(caption, x, ref y, 6);
            void Apply(bool leaving)
            {
                bool valid = double.TryParse(field.Text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && v > 0 && v < 10000;
                if (valid && v != get())
                {
                    set(v);
                }

                field.ErrorMode(!valid && !leaving);
                if (valid || leaving)
                {
                    field.Text = get().ToString("0.##", CultureInfo.InvariantCulture);
                }
            }

            field.OnReturn += (s, e) => Apply(false);
            field.LostFocus += (s, e) => Apply(true);
            field.Escape += (s, e) => { field.ErrorMode(false); field.Text = get().ToString("0.##", CultureInfo.InvariantCulture); ActiveControl = null; };
            refreshers.Add(() =>
            {
                if (!field.Focused)
                {
                    field.Text = get().ToString("0.##", CultureInfo.InvariantCulture);
                }
            });
        }

        private void AddText(string caption, int x, ref int y, Func<string> get, Action<string> set)
        {
            TextField field = AddField(caption, x, ref y, VchSettings.MaxReminderLength);
            field.OnReturn += (s, e) => set(field.Text);
            field.LostFocus += (s, e) => { set(field.Text); field.Text = get(); };
            field.Escape += (s, e) => { field.Text = get(); ActiveControl = null; };
            refreshers.Add(() =>
            {
                if (!field.Focused)
                {
                    field.Text = get();
                }
            });
        }

        private void AddColour(VchColourItem item, int x, ref int y)
        {
            GenericButton button = AddButtonRow(VchSettings.ColourCaptions[item], x, ref y);
            button.Click += (s, e) => ShowColourMenu(item, button);
            refreshers.Add(() =>
            {
                Color? c = VchSettings.GetColour(item);
                button.Text = c.HasValue ? c.Value.R + "," + c.Value.G + "," + c.Value.B : "Profile";
                // Background colours are shown by their numbers only: as text they would vanish into the button.
                button.ForeColor = item == VchColourItem.GlBackground || item == VchColourItem.GlTitleBar
                    ? Colours.GetColour(Colours.Identities.InteractiveText)
                    : VchSettings.ResolveColour(item, Colours.Identities.InteractiveText);
                button.Invalidate();
            });
        }

        /// <summary>Original ".vch color": a colour, 001001001 (EuroScope default) or 002002002 (plugin default).</summary>
        private void ShowColourMenu(VchColourItem item, Control anchor)
        {
            ContextMenuStrip menu = new ContextMenuStrip { ShowImageMargin = false };
            // Not vatSys' MenuRenderer: it overflows the stack on plugin menus (see VchMenuRenderer).
            menu.Renderer = VchMenuRenderer.Instance;

            menu.Font = MMI.eurofont_winsml;
            menu.BackColor = Colours.GetColour(Colours.Identities.WindowBackground);
            menu.ForeColor = Colours.GetColour(Colours.Identities.InteractiveText);

            menu.Items.Add("Choose Colour...", null, (s, e) =>
            {
                using (ColorDialog dialog = new ColorDialog { FullOpen = true, Color = VchSettings.ResolveColour(item, Colours.Identities.InteractiveText) })
                {
                    if (dialog.ShowDialog(this) == DialogResult.OK)
                    {
                        VchSettings.SetColour(item, dialog.Color);
                    }
                }
            });
            menu.Items.Add("Profile Colour", null, (s, e) => VchSettings.SetColourVatSysDefault(item));
            menu.Items.Add("Plugin Default", null, (s, e) => VchSettings.ResetColour(item));
            menu.Closed += (s, e) => BeginInvoke(new Action(menu.Dispose));
            menu.Show(anchor, new Point(0, anchor.Height));
        }

        /// <summary>Same colours vatSys uses for a checked menu item.</summary>
        private static void SetToggle(GenericButton button, bool on)
        {
            button.Text = on ? "On" : "Off";
            button.BackColor = Colours.GetColour(on ? Colours.Identities.WindowButtonSelected : Colours.Identities.WindowBackground);
            button.ForeColor = Colours.GetColour(on ? Colours.Identities.WindowBackground : Colours.Identities.InteractiveText);
            button.Invalidate();
        }
    }
}
