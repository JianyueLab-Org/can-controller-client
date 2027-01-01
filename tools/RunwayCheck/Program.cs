using System.Runtime.CompilerServices;
using RunwayConfig;
using static RunwayConfig.Core;

static void Check(bool ok, [CallerArgumentExpression(nameof(ok))] string what = "", [CallerLineNumber] int line = 0)
{
    if (!ok) throw new Exception($"第 {line} 行：{what}");
}
static Airport Make(string icao, params (string Name, double Bearing)[] ends) => new(icao, ends.Select(e => new RunwayEnd(e.Name, e.Bearing)).ToList());
static bool Is(Airport a, string dep, string arr) => a.List(true) == dep && a.List(false) == arr;
static Wind Tail(double speed) => new(true, Dir: 360, Speed: speed); // 对 18 跑道是正顺风
static DateTime Day(int day, int hour, int minute = 0) => new DateTime(2026, 12, 1).AddDays(day - 1).AddHours(hour).AddMinutes(minute);

// 风组
var w = ParseWind("ZSPD 270400Z 34006MPS 310V010 9999 FEW030 05/M02 Q1028 NOSIG");
Check(w is { Valid: true, Variable: false, Dir: 340, Speed: 6, Gust: 0 });
Check(ParseWind("ZSSS 270400Z 34008G14MPS CAVOK") is { Speed: 8, Gust: 14 });
Check(Math.Abs(ParseWind("ZSPD 270400Z 34010KT 9999").Speed - 5.144) < 0.001);
Check(ParseWind("ZSPD 270400Z VRB01MPS 9999") is { Valid: true, Variable: true });
Check(ParseWind("ZSPD 270400Z 00000MPS 9999") is { Valid: true, Variable: false, Speed: 0 });
Check(!ParseWind("ZSPD 270400Z /////MPS 9999 TEMPO 34010MPS").Valid && !ParseWind("").Valid);

// 报文时间
Check(!IsStale("ZSPD 270900Z", Day(27, 9, 50)) && !IsStale("ZSPD 270900Z", Day(27, 12)) && IsStale("ZSPD 270900Z", Day(27, 12, 1)));
Check(IsStale("ZSQZ 161200Z", Day(27, 9, 50)) && IsStale("ZSPD 26004MPS", Day(27, 9, 50)));
Check(!IsStale("ZSPD 272330Z", Day(28, 0, 10)) && !IsStale("ZSPD 312330Z", Day(32, 0, 10)));

// 由入口坐标建跑道：真航向、排序、去掉重复，缺对头入口时用跑道号
var built = Build("ZSPD", [("35R", 31.12692, 121.79894), ("17L", 31.16122, 121.78599), ("17L", 0, 0), ("11", 31, 121), ("H1", 31, 121)]);
Check(string.Join(" ", built.Ends.Select(e => e.Name)) == "11 17L 35R" && built.Ends[0].Bearing == 110);
Check(Math.Abs(built.Ends[1].Bearing - 162) < 1 && Math.Abs(built.Ends[2].Bearing - 342) < 1);
Check(Build("ZSAM", [("36", 1, 0), ("18", 2, 0)]).Ends is [{ Name: "18", Bearing: 180 }, { Name: "36", Bearing: 0 }]);

// 固定分工与混合起降
var pd = Make("ZSPD", ("16L", 162), ("16R", 162), ("17L", 162), ("17R", 162), ("34L", 342), ("34R", 342), ("35L", 342), ("35R", 342));
Airport south = ConfigFor(pd, 0, NoWind), north = ConfigFor(pd, 1, NoWind);
Check(Is(south, "16R 17L", "16L 17R") && Is(north, "34L 35R", "34R 35L"));
Check(Is(ConfigFor(Make("ZSSS", ("18L", 177), ("18R", 177), ("36L", 357), ("36R", 357)), 1, NoWind), "36L", "36R"));
Check(Is(ConfigFor(Make("ZSHC", ("06", 63), ("07", 63), ("24", 243), ("25", 243)), 1, NoWind), "24 25", "24 25"));
var aa = Make("ZBAA", ("01", 353), ("18L", 173), ("18R", 173), ("19", 173), ("36L", 353), ("36R", 353));
Check(Is(HeadingConfig(aa, true, NoWind), "36L 36R", "01 36L") && Is(HeadingConfig(aa, false, NoWind), "18L 18R", "18R 19"));
var gg = Make("ZGGG", ("01L", 13), ("01R", 13), ("02L", 13), ("02R", 13), ("03", 13), ("19L", 193), ("19R", 193), ("20L", 193), ("20R", 193), ("21", 193));
Check(Is(ConfigFor(gg, 0, NoWind), "01R 02L 03", "01L 02R 03") && Is(ConfigFor(gg, 1, NoWind), "19L 20R 21", "19R 20L 21"));

// 没设跑道：选逆风方向，静风选小号，没有风向就不推荐
Check(Advise(pd, ParseWind("34006MPS")).Direction == 1 && Advise(pd, ParseWind("16006MPS")).Direction == 0);
Check(Advise(pd, ParseWind("00000MPS")).Direction == 0 && Advise(pd, ParseWind("VRB02MPS")).Direction == -1 && Advise(pd, NoWind).Direction == -1);
Check(Recommend(pd, NoWind) == null && Is(Recommend(pd, ParseWind("34006MPS"))!, "34L 35R", "34R 35L") && Recommend(north, ParseWind("34006MPS")) == null);

// 顺风上限
Airport am = ConfigFor(Make("ZSAM", ("18", 180), ("36", 360)), 0, NoWind), nj = am with { Icao = "ZSNJ" };
Check(Advise(am, Tail(3)) is { Status: Status.Ok, Direction: 0 } && Advise(am, Tail(3.1)) is { Status: Status.Over, Direction: 1 });
Check(Advise(am, Tail(5)).Status == Status.Over && Advise(am, Tail(5.1)).Status == Status.Exceeded && Math.Abs(Advise(am, Tail(4)).Tailwind - 4) < 1e-9);
Check(Advise(nj, Tail(3.5)).Status == Status.Ok && Advise(nj, Tail(3.6)).Status == Status.Over);
Check(Advise(am, NoWind) is { Status: Status.Unknown, Direction: 0 });
Check(TailwindLimit("ZHCC") == 2.5 && TailwindLimit("ZGHA") == 3 && TailwindLimit("ZBAA") == 3.5 && TailwindLimit("ZSPD") == 3);

// 两个方向都在用；换向的判断
var both = am with { Ends = [am.Ends[0], am.Ends[1] with { Arr = true }] };
Check(Advise(both, Tail(6)) is { Status: Status.Exceeded, Direction: 1 } && Advise(both, Tail(2)).Direction == -1);
Check(!IsReversal(pd, south) && IsReversal(south, north) && !IsReversal(south, pd) && IsReversal(am, both) && !IsReversal(both, am));

// 天府 11：自身顺风和侧风合适时加入起飞，加减它不算换向
var tf = Make("ZUTF", ("01", 20), ("02", 20), ("11", 110), ("19", 200), ("20", 200), ("29", 290));
Wind east = ParseWind("11004MPS"), west = ParseWind("29004MPS");
var open = ConfigFor(tf, 0, east);
Check(Is(open, "01 02 11", "01 02") && Is(ConfigFor(tf, 0, west), "01 02", "01 02"));
Check(ConfigFor(tf, 0, ParseWind("02010MPS")).List(true) == "01 02 11" && ConfigFor(tf, 0, ParseWind("02011MPS")).List(true) == "01 02");
Check(ConfigFor(tf, 0, ParseWind("VRB02MPS")).List(true) == "01 02 11" && ConfigFor(tf, 0, NoWind).List(true) == "01 02" && SameConfig(ConfigFor(open, 0, NoWind), open));
Check(Advise(open, west) is { Status: Status.Over, Direction: 0 });
Check(!IsReversal(ConfigFor(tf, 0, west), open) && IsReversal(open, ConfigFor(tf, 1, east)));
var only11 = tf with { Ends = tf.Ends.Select(e => e.Name == "11" ? e with { Dep = true } : e).ToList() };
Check(IsActive(only11) && !IsActive(tf) && ActiveDirections(only11).Count == 0 && Advise(only11, east).Direction == 0);

// 东西向
var hk = Make("ZJHK", ("09", 90), ("10", 90), ("27", 270), ("28", 270));
Check(IsEastWest(hk) && !IsEastWest(tf) && !IsEastWest(Make("ZLXY", ("05L", 48), ("23R", 228))));
Check(Is(HeadingConfig(hk, true, NoWind), "10", "09") && Is(HeadingConfig(hk, false, NoWind), "28", "27"));
Check(IsMainland("ZBAA") && IsMainland("ZJHK") && !IsMainland("ZKPY") && !IsMainland("ZMCK") && !IsMainland("VHHH") && !IsMainland(""));

// TAF
var tafs = SplitTafs("TAF ZSPD 280302Z 2806/2912 20004MPS 8000 SCT030 TX10/2806Z TN01/2822Z \n  BECMG 2817/2818 07004MPS\n"
    + "TAF AMD ZWWW 280808Z 2806/2912 36002MPS 0700 FZFG \n  TEMPO 2811/2820 18009MPS\nTAF KJFK 280302Z 2806/2912 20004KT\n");
Check(tafs.Count == 2);
int Dir(string taf, DateTime at) => ParseTafWind(taf, at) is { Valid: true } t ? t.Dir : -1;
var spd = tafs["ZSPD"];
Check(Dir(spd, Day(27, 23, 59)) == -1 && Dir(spd, Day(28, 3)) == 200 && Dir(spd, Day(28, 6)) == 200 && Dir(spd, Day(28, 17, 59)) == 200);
Check(Dir(spd, Day(28, 18)) == 70 && Dir(spd, Day(29, 11, 59)) == 70 && Dir(spd, Day(29, 12)) == -1 && Dir(spd, Day(10, 12)) == -1);
Check(Dir("", Day(28, 12)) == -1 && Dir(tafs["ZWWW"], Day(28, 12)) == 360);
Check(ParseTafWind("310500Z 3106/0112 VRB02MPS", Day(31, 7)).Variable);
const string fm = "310500Z 3106/0124 01005KT FM010230 19010KT PROB30 TEMPO 0103/0106 09020G30KT";
Check(Dir(fm, Day(32, 2, 29)) == 10 && Dir(fm, Day(32, 4)) == 190 && Dir(fm, Day(32, 23, 59)) == 190 && Dir(fm, Day(33, 0)) == -1);

// 着陆跑道的程序图
string[] maps = ["IAP · 18L ILS Y", "IAP · 18L ILS Z", "IAP · 18R ILS", "IAP · 36L ILS X", "STAR CONV · SASAN7 18L 18R", "STAR CONV · ESBAG.SASAN7",
    "STAR CONV · SASAN8 36L 36R", "STAR CONV · ESBAG.SASAN8", "SID RNAV · ABC 18L"];
var conventional = maps.Where(n => n.StartsWith("STAR")).ToHashSet();
string Shown(params string[] runways) => string.Join("|", ArrivalMaps(maps, conventional, runways).Order(StringComparer.Ordinal));
Check(Shown("18L") == "IAP · 18L ILS Z|STAR CONV · ESBAG.SASAN7|STAR CONV · SASAN7 18L 18R");
Check(Shown("18R") == "IAP · 18R ILS|STAR CONV · ESBAG.SASAN7|STAR CONV · SASAN7 18L 18R");
Check(Shown("36L") == "STAR CONV · ESBAG.SASAN8|STAR CONV · SASAN8 36L 36R" && Shown() == "");
maps = [.. maps, "STAR CONV · AND6 36L 36R"]; // 有 RNAV 时不显示传统的和它的过渡段（不看图名写的 CONV），不影响别的跑道
Check(Shown("36L") == "STAR CONV · AND6 36L 36R" && Shown("18L").Contains("STAR CONV · SASAN7"));
const string rnavName = "STAR RNAV · X 34L", convName = "STAR CONV · X 34L";
Check(!IsConventional(convName, ["SASAN/SS202", "SS202/JTN", "JTN/PD408", "PD408/PD401"]) && IsConventional(rnavName, ["SASAN/EKIMU", "EKIMU/JTN", "JTN/PDL"]));
Check(IsConventional(rnavName, ["AND/D202X"]) && IsConventional(rnavName, ["LANDA/TAN32", "TAN32/GUBLO"]) && !IsConventional(convName, ["MATNU/PD228", "PD215/MP1"]));
Check(IsConventional(convName, ["MATNU/PD228", "BEKOK/HSH"]) && !IsConventional(rnavName, ["SASAN/SS420", "SS420/EKIMU"]) && IsConventional(convName, ["SASAN/SS420", "SS420/EKIMU"])); // 两可的看图名

// 延长线：两条相距 0.2 海里的南北向平行跑道，每端一条长线加两条刻度；远端向邻近跑道偏也不会认错
(string, double, double, double)[] ends = [("36L", 30, 120, 0), ("36R", 30, 120.004, 0), ("18R", 30.05, 120, 180), ("18L", 30.05, 120.004, 180)];
((double, double), (double, double))[] finals = [((29.99, 120), (29.83, 120.004)), ((29.9, 119.99), (29.9, 120.01)), ((29.83, 119.99), (29.83, 120.01)),
    ((29.83, 120.004), (29.99, 120.004)), ((29.9, 119.99), (29.9, 120.01)), ((30.06, 120), (30.22, 120)), ((30.1, 119.99), (30.1, 120.01)), ((30.06, 120.1), (30.22, 120.1))];
string Final(params string[] runways) => string.Join(",", FinalLines(finals, ends, runways).Order());
Check(Final("36L") == "0,1,2" && Final("36R") == "3,4" && Final("18R") == "5,6" && Final("18L") == "" && Final("36L", "18R") == "0,1,2,5,6" && Final() == "");

Console.WriteLine("跑道推荐规则检查通过。");
