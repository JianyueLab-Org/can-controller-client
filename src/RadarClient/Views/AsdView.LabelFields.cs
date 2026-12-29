using System.Globalization;
using System.Text.RegularExpressions;
using vatsys;
using vatsys.Plugin;
using Kind = vatsys.Labels.LabelItemTypes;

namespace RadarClient.Views;

public partial class AsdView
{
    private static (string Text, int Cells, CustomLabelItem? Plugin) LabelValue(Labels.LabelContainer.LabelItem item,
        Track track, FDP2.FDR? fdr, RDP.RadarTrack radar)
    {
        (string, int, CustomLabelItem?) Field(string? value, int cells)
        {
            string text = value ?? "";
            return (text.Length > cells ? text[..cells] : text, cells, null);
        }
        var pilot = radar.ActualAircraft;
        var tag = fdr == null ? track.GetQuickTag() : null;
        string squawk = pilot.TransponderCode < 0 ? "" : Convert.ToString(pilot.TransponderCode, 8).PadLeft(4, '0');
        string FL(int feet) => feet < 0 ? "" : (feet / 100).ToString("D3", CultureInfo.InvariantCulture);
        var cleared = fdr?.CFLUpper >= 0 ? fdr.CFLUpper : fdr?.CFLLower ?? tag?.CFL ?? -1;
        var altitude = radar.CorrectedAltitude >= 0 ? radar.CorrectedAltitude : fdr?.PRL ?? -1;
        static string Metric(int feet) => feet < 0 ? "" : Math.Round(feet * 0.003048).ToString("000", CultureInfo.InvariantCulture);
        static string GroundLevel(int feet)
        {
            int transition = MMI.PrimePosition?.TransitionAltitude ?? -1;
            if (transition <= 0) transition = 10000;
            return feet < 0 ? "" : feet <= transition ? feet.ToString("D5") : "FL" + (feet / 100).ToString("D3");
        }
        switch (item.type)
        {
            case Kind.UNKNOWN:
                var custom = Plugins.GetCustomLabelItem(item.unknownType, track, fdr, radar);
                if (custom != null) return (custom.Text ?? "", custom.Text?.Length ?? 0, custom);
                // 北京等配置包把公制字段交给地区插件；未安装时仍可使用已有的高度与速度数据。
                return item.unknownType switch
                {
                    "LABEL_ITEM_MCL_METRIC" => Field(Metric(altitude), 3),
                    "LABEL_ITEM_RFL_METRIC" => Field(Metric(fdr?.RFL ?? -1), 3),
                    "LABEL_ITEM_CFL_METRIC" => Field(cleared == 2 ? "VSA" : Metric(cleared), 3),
                    "LABEL_ITEM_GS_METRIC" => Field(Math.Round(radar.GroundSpeed * 1.852 / 10).ToString("00", CultureInfo.InvariantCulture), 2),
                    _ => Field("", 0)
                };
            case Kind.LABEL_ITEM_ACID:
                string acid = fdr != null ? (MMI.SSRAll ? squawk : fdr.Callsign) : tag != null ? tag.Callsign :
                    (radar.RadarTypes & (RDP.RadarTypes.ADSB | RDP.RadarTypes.SMR_ADSB)) != 0 ||
                    (!MMI.SSRAll && radar.RadarTypes.HasFlag(RDP.RadarTypes.SSR_ModeS)) ? pilot.Callsign : squawk;
                return Field(acid, acid.Length);
            case Kind.LABEL_ITEM_LEVEL: return Field(FL(altitude), 3);
            case Kind.LABEL_ITEM_VERTICALINDICATOR:
                return Field(radar.Coasting ? "" : radar.VerticalTrend switch
                { > 0 => "↑", < 0 => "↓", _ => ">" }, 1);
            case Kind.LABEL_ITEM_GROUNDSPEED:
                return Field(radar.GroundSpeed is < 0 or > 995 ? "++" :
                Math.Round(radar.GroundSpeed / 10).ToString("00", CultureInfo.InvariantCulture), 2);
            case Kind.LABEL_ITEM_CFL: return Field(cleared == 2 ? "VSA" : FL(cleared), 3);
            case Kind.LABEL_ITEM_CFL_LOWER: return Field(FL(fdr?.CFLLower ?? -1), 3);
            case Kind.LABEL_ITEM_CPROMPT: return Field(track.CPrompt ? "C" : "", 1);
            case Kind.LABEL_ITEM_RWY: return Field((radar.OnGround ? fdr?.DepartureRunway : fdr?.ArrivalRunway)?.Name, 3);
            case Kind.LABEL_ITEM_WAKETURBCAT: return Field(fdr?.AircraftWake, 1);
            case Kind.LABEL_ITEM_OPDATA: return Field(fdr?.LabelOpData ?? tag?.LabelData, 11);
            case Kind.LABEL_ITEM_ADES: return Field(fdr?.DesAirport, 4);
            case Kind.LABEL_ITEM_ADEP: return Field(fdr?.DepAirport, 4);
            case Kind.LABEL_ITEM_ATYPE: return Field(fdr?.AircraftType ?? pilot.AircraftType, 4);
            case Kind.LABEL_ITEM_FIELD18RMK: return Field(Regex.IsMatch(fdr?.Remarks ?? "", @"\bSTS/\w+\b") ? "*" : "", 1);
            case Kind.LABEL_ITEM_SSR_CODE: return Field(squawk, 4);
            case Kind.LABEL_ITEM_WXDEV_L: return Field(fdr?.OTDLeft > 0 ? $"L{fdr.OTDLeft}" : "", 4);
            case Kind.LABEL_ITEM_WXDEV_R: return Field(fdr?.OTDRight > 0 ? $"R{fdr.OTDRight}" : "", 4);
            case Kind.LABEL_ITEM_ADSBINDICATOR: return Field(radar.RadarTypes.HasFlag(RDP.RadarTypes.ADSB) ? "" : "N", 1);
            case Kind.LABEL_ITEM_ASMGCS_HEIGHT: return Field(GroundLevel(altitude), 5);
            case Kind.LABEL_ITEM_ASMGCS_CFL: return Field(GroundLevel(cleared), 5);
            case Kind.LABEL_ITEM_RADAR_SENSORS:
                var types = radar.RadarTypes;
                return Field(radar.Coasting ? "C" :
                    ((types & (RDP.RadarTypes.SMR | RDP.RadarTypes.PRI)) != 0 ? "A" : "") +
                    ((types & (RDP.RadarTypes.ADSB | RDP.RadarTypes.SMR_ADSB)) != 0 ? "B" : "") +
                    ((types & (RDP.RadarTypes.SSR_ModeC | RDP.RadarTypes.SSR_ModeS)) != 0 ? "R" : ""), 3);
            case Kind.LABEL_ITEM_FRULES: return Field(fdr?.FlightRules is "V" or "Z" or "Y" ? fdr.FlightRules : fdr?.CFLVisual == true ? "ᵛ" : "", 1);
            case Kind.LABEL_ITEM_NEXT_FIX:
            case Kind.LABEL_ITEM_NEXT_FIX_2:
                var fix = (item.type == Kind.LABEL_ITEM_NEXT_FIX ? fdr?.NextFixName : fdr?.NextPlusOneFixName) ?? "";
                return Field(fix.Length > 5 ? fix[..4] + "*" : fix, 5);
            case Kind.LABEL_ITEM_PBN_CAP:
            case Kind.LABEL_ITEM_CPDLC:
            case Kind.LABEL_ITEM_ASMGCS_MOVEMENT_CAT: return Field("", 1);
            case Kind.LABEL_ITEM_EMERG: return Field("", 3);
            case Kind.LABEL_ITEM_WARNING: return Field("", 4);
            case Kind.LABEL_ITEM_SID: return Field("", 7);
            default: return Field("", 0);
        }
    }
}
