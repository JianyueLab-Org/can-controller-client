using System;
using System.ComponentModel.Composition;
using System.Drawing;
using System.Windows.Forms;
using vatsys;
using vatsys.Plugin;

namespace VCH
{
    /// <summary>
    /// VCH - Virtual Controller Helper, ported from the EuroScope plugin by Jan Fries
    /// (https://github.com/DrFreas/VCH). vatSys loads it through MEF from
    /// &lt;profile&gt;\Plugins or &lt;vatSys&gt;\bin\Plugins.
    /// </summary>
    [Export(typeof(IPlugin))]
    public sealed class VchPlugin : ILabelPlugin, IStripPlugin
    {
        /// <summary>From the assembly, so a CI build with -p:Version=x.y.z shows its own number.</summary>
        public static readonly string Version = typeof(VchPlugin).Assembly.GetName().Version.ToString(3);

        private const string ActiveInstanceKey = "VCH.ActiveInstance";

        private readonly bool active;

        public string Name => "VCH";

        public VchPlugin()
        {
            // The DLL may sit in both <profile>\Plugins and <vatSys>\bin\Plugins. Two
            // different builds would load as two plugins; only the first one works.
            if (AppDomain.CurrentDomain.GetData(ActiveInstanceKey) != null)
            {
                return;
            }

            AppDomain.CurrentDomain.SetData(ActiveInstanceKey, typeof(VchPlugin).Assembly.Location);
            active = true;

            VchDebug.Log("VCH " + Version + " loaded from " + typeof(VchPlugin).Assembly.Location);
            VchSettings.Load();
            VchStore.Start();

            if (System.Threading.SynchronizationContext.Current is WindowsFormsSynchronizationContext)
            {
                AddMenu();
            }
            else
            {
                MMI.InvokeOnGUI(AddMenu);
            }
        }

        private static void AddMenu()
        {
            // Main window: Settings > VCH (replaces the ".vch ..." chat commands).
            ToolStripMenuItem settings = new ToolStripMenuItem("VCH");
            settings.Click += (s, e) => SettingsWindow.ShowSettings();
            MMI.AddCustomMenuItem(new CustomToolStripMenuItem(
                CustomToolStripMenuItemWindowType.Main, CustomToolStripMenuItemCategory.Settings, settings));

            // Windows > VCH Ground List, in the main window and in ASMGCS windows.
            foreach (CustomToolStripMenuItemWindowType window in new[] { CustomToolStripMenuItemWindowType.Main, CustomToolStripMenuItemWindowType.ASMGCS })
            {
                ToolStripMenuItem list = new ToolStripMenuItem("VCH Ground List");
                list.Click += (s, e) => GroundListWindow.Toggle();
                MMI.AddCustomMenuItem(new CustomToolStripMenuItem(window, CustomToolStripMenuItemCategory.Windows, list));
            }

            // Reopen the list if it was open last time, once the main window is up.
            if (VchSettings.GroundListVisible)
            {
                Timer reopen = new Timer { Interval = 3000 };
                reopen.Tick += (s, e) =>
                {
                    reopen.Stop();
                    reopen.Dispose();
                    try
                    {
                        GroundListWindow.Open();
                    }
                    catch (Exception ex)
                    {
                        Errors.Add(new Exception("VCH ground list: " + ex.Message, ex), "VCH");
                    }
                };
                reopen.Start();
            }
        }

        public void OnFDRUpdate(FDP2.FDR updated)
        {
        }

        /// <summary>Keeps requests alive and runs the automatic clean-up even while no label is drawn.</summary>
        public void OnRadarTrackUpdate(RDP.RadarTrack updated)
        {
            if (!active || updated == null)
            {
                return;
            }

            FlightContext? ctx = FlightContext.From(null, null, updated);
            if (ctx.HasValue)
            {
                VchData.Process(ctx.Value);
            }
        }

        public CustomLabelItem GetCustomLabelItem(string itemType, Track track, FDP2.FDR flightDataRecord, RDP.RadarTrack radarTrack)
        {
            if (!active || !VchItemTypes.IsVch(itemType))
            {
                return null;
            }

            FlightContext? ctx = FlightContext.From(track, flightDataRecord, radarTrack);
            if (!ctx.HasValue)
            {
                return null;
            }

            VchData.Process(ctx.Value);
            VchItem? item = VchItemBuilder.Build(itemType, ctx.Value);
            if (!item.HasValue)
            {
                return null;
            }

            CustomLabelItem label = new CustomLabelItem
            {
                Type = itemType,
                Text = item.Value.Text,
                ForeColourIdentity = Colours.Identities.Default,
                BackColourIdentity = Colours.Identities.Default,
                BorderColourIdentity = Colours.Identities.Default,
                OnMouseClick = ClickHandler(itemType),
            };
            if (item.Value.Colour.HasValue)
            {
                label.ForeColourIdentity = Colours.Identities.Custom;
                label.CustomForeColour = ToCustom(item.Value.Colour.Value);
            }

            return label;
        }

        /// <summary>
        /// Strip items are display only: vatSys does not pass strip clicks on custom
        /// items to plugins.
        /// </summary>
        public CustomStripItem GetCustomStripItem(string itemType, Track track, FDP2.FDR flightDataRecord, RDP.RadarTrack radarTrack)
        {
            if (!active || !VchItemTypes.IsVch(itemType))
            {
                return null;
            }

            FlightContext? ctx = FlightContext.From(track, flightDataRecord, radarTrack);
            if (!ctx.HasValue)
            {
                return null;
            }

            VchItem? item = VchItemBuilder.Build(itemType, ctx.Value);
            if (!item.HasValue)
            {
                return null;
            }

            CustomStripItem strip = new CustomStripItem
            {
                Type = itemType,
                Text = item.Value.Text,
                ForeColourIdentity = Colours.Identities.Default,
                BackColourIdentity = Colours.Identities.Default,
                BorderColourIdentity = Colours.Identities.Default,
            };
            if (item.Value.Colour.HasValue)
            {
                strip.ForeColourIdentity = Colours.Identities.Custom;
                strip.CustomForeColour = ToCustom(item.Value.Colour.Value);
            }

            return strip;
        }

        public CustomColour SelectASDTrackColour(Track track) => null;

        public CustomColour SelectGroundTrackColour(Track track) => null;

        private static CustomColour ToCustom(Color c) => new CustomColour(c.R, c.G, c.B);

        // ---- Clicks (original OnFunctionCall) --------------------------------

        private static readonly Action<CustomLabelItemMouseClickEventArgs> RequestClick = e => OnClick(e, VchMenus.ShowRequestMenu, VchMenus.ShowStateMenu);

        private static readonly Action<CustomLabelItemMouseClickEventArgs> HoldShortClick = e => OnClick(e, VchMenus.ShowHoldShortMenu, null);

        private static readonly Action<CustomLabelItemMouseClickEventArgs> CtlClick = e => OnClick(e, ctx => VchData.ToggleClearedToLand(ctx.Callsign), null);

        private static readonly Action<CustomLabelItemMouseClickEventArgs> ReminderClick = e => OnClick(e, ctx => VchData.ToggleReminder(ctx.Callsign), null);

        private static readonly Action<CustomLabelItemMouseClickEventArgs> StateClick = e => OnClick(e, VchMenus.ShowStateMenu, VchMenus.ShowStateMenu);

        private static Action<CustomLabelItemMouseClickEventArgs> ClickHandler(string itemType)
        {
            switch (itemType.ToUpperInvariant())
            {
                case VchItemTypes.Request:
                case VchItemTypes.RequestShort:
                case VchItemTypes.RequestTime:
                    return RequestClick;
                case VchItemTypes.HoldShort:
                    return HoldShortClick;
                case VchItemTypes.ClearedToLand:
                case VchItemTypes.ClearedToLandActive:
                    return CtlClick;
                case VchItemTypes.Reminder:
                case VchItemTypes.ReminderActive:
                    return ReminderClick;
                case VchItemTypes.State:
                    return StateClick;
                default:
                    return null;
            }
        }

        /// <summary>
        /// Only buttons the label definition leaves unassigned come to VCH, so a
        /// button set to e.g. Label_Move in Labels.xml keeps its vatSys function.
        /// </summary>
        private static void OnClick(CustomLabelItemMouseClickEventArgs e, Action<FlightContext> left, Action<FlightContext> right)
        {
            if (e.ClickspotType != MMI.ClickspotTypes.Label_Custom_Item)
            {
                return;
            }

            Action<FlightContext> action = e.Button == CustomLabelItemMouseButton.Left ? left
                : e.Button == CustomLabelItemMouseButton.Right ? right
                : null;
            if (action == null)
            {
                return;
            }

            FlightContext? ctx = FlightContext.From(e.Track, null, null);
            if (!ctx.HasValue)
            {
                return;
            }

            e.Handled = true;
            try
            {
                action(ctx.Value);
            }
            catch (Exception ex)
            {
                Errors.Add(new Exception("VCH: " + ex.Message, ex), "VCH");
            }
        }
    }
}
