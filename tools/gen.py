"""把 vatSys 各窗口 InitializeComponent 里的 WinForms 布局转换成 Avalonia AXAML（绝对坐标，与原窗口一致）。"""
import os, sys
sys.path.insert(0, os.path.dirname(__file__))
from extract import parse, SRC

OUT = os.path.join(os.path.dirname(__file__), "..", "src", "RadarClient", "Views", "Windows")
os.makedirs(OUT, exist_ok=True)

T = {
    # 窗口标题
    "ASD: Free": "ASD：自由", "Ground": "地面", "ATIS Editor": "通播编辑器", "ATIS": "通播",
    "vatSys: Virtual Air Traffic System": "关于", "Audio Settings": "音频设置", "Broadcast Message": "广播消息",
    " Window": "浏览器", "ChatWindow": "管制员消息", "Connect to VATSIM": "连接到网络", "Wind Calculator": "风分量计算",
    "Current Messages": "当前消息", "Display Settings": "显示设置", "Set Initial Estimate": "设置初始预计",
    "Error Window": "错误", "Flight Plan Window": "飞行计划", "GRIB Window": "GRIB 高空风",
    "GenericConfirmationWindow": "确认", "Handoff": "移交", "AIS": "AIS 显示", "Keyboard Settings": "键盘设置",
    "Kill ": "踢出", "AIS Request": "AIS 请求", "CPDLC Editor": "CPDLC 编辑器", "Select a Profile": "选择配置包",
    "Quick Tag": "快速标记", "Supervisor Help": "请求监督员", "Restricted Area Setup": "限制区设置", "SELCAL": "SELCAL",
    "Sector Configuration Window": "扇区配置", "SequenceWindow": "进场列表", "Strip Setup": "进程单设置",
    "StripWindow": "进程单", "VSCS": "VSCS 内话", "Visibility Centers": "可见中心", "debugWindow": "调试",
    # 文字
    "(None)": "（无）", "2nd ASD ATC List": "第二 ASD 管制员列表", "<<>>": "<<>>", "<kill reason>": "<踢出原因>",
    "ATC List": "管制员列表", "Accept": "接收", "Activate": "激活", "Add LatLon": "添加经纬度", "Add": "添加",
    "Additional Audio Devices": "附加音频设备", "Advanced": "高级", "Air-Ground Volume Adjustment": "地空通话音量",
    "Aircraft Type": "机型", "Airport": "机场", "Alert Tone Volume": "告警音音量", "Alpha": "字母", "Alt Map": "次要地图",
    "Alternate": "备降", "Announced": "已通报", "Apply": "应用", "Areas": "区域", "Available Sectors": "可用扇区",
    "Beacon": "信标", "Bearing Range": "方位距离", "Brightness": "亮度", "Broadcast": "广播", "Browse": "浏览",
    "Build:": "构建：", "Callsign": "呼号", "Cancel": "取消", "Clear LatLons": "清除经纬度", "Closest Apch": "最接近点",
    "Comms": "通信", "Compass Rose": "罗盘", "Conflict Area": "冲突区域", "Connect": "连接", "Contact Me": "联系我",
    "Controlled Sectors": "管辖扇区", "Controller Info": "管制员信息", "Controlling Sector": "管辖扇区", "Couple": "关联",
    "Create": "创建", "Cross": "侧风", "DAIW": "DAIW", "Default": "默认", "Defaults": "恢复默认",
    "Define ADEP": "定义起飞机场", "Define ADES": "定义目的机场", "Define BEACON": "定义信标", "Depart": "起飞",
    "Departure": "起飞机场", "Destination": "目的机场", "Display": "显示", "EET": "EET", "ETD": "ETD", "ATD": "ATD",
    "Edit": "编辑", "Emulation": "模拟", "End": "结束", "Enter": "确认", "Equipment": "设备", "Escape": "退出",
    "Filter Non-ATC": "过滤非管制员", "Find": "查找", "Flight Rules": "飞行规则", "Freetext": "自由文本", "Freq": "频率",
    "GRIB": "GRIB", "Graphics": "图形", "Ground-Ground Volume Adjustment": "地地通话音量", "Handover-In": "移交-移入",
    "Handover-Out": "移交-移出", "Head/Tail": "顶风/顺风", "Hide Routes": "隐藏航路", "ICAO": "ICAO", "Infill": "填充",
    "Inhibit": "抑制", "Input Volume Adjustment": "输入音量", "Input": "输入", "Juris / Ann": "管辖 / 通报",
    "Jurisdiction": "管辖", "Kill": "踢出", "Label Data": "标牌数据", "Label Font Size": "标牌字号",
    "Last Transmit:": "最后发话：", "Leader Length": "引线长度", "Level": "高度", "Listen": "试听",
    "Load METAR": "载入 METAR", "Load": "载入", "Lower Level": "下限高度", "Main Audio Devices": "主音频设备",
    "Map Font Size": "地图字号", "Map Line": "地图线型", "Map": "地图", "Medium": "中", "Message To SUP:": "给监督员：",
    "Mic Mute": "麦克风静音", "Modify": "修改", "Navigraph:": "Navigraph：", "Next": "下一个", "No METAR": "无 METAR",
    "No": "否", "Non-Juris Label": "非管辖标牌", "Non-Juris Track": "非管辖航迹", "None": "无", "Normal": "正常",
    "Offcenter": "偏心", "Okay": "确定", "Other": "其他", "Output": "输出", "POINT": "POINT", "PRL": "PRL", "CFL": "CFL",
    "RFL": "RFL", "TAS": "TAS", "Pan Down": "下移", "Pan Left": "左移", "Pan Right": "右移", "Pan Up": "上移",
    "Password": "密码", "Plugins:": "插件：", "Position": "席位", "Preactive": "预激活", "Prev": "上一个",
    "Profile:": "配置包：", "Push To Mute": "按键静音", "Push To Talk 1": "按键通话 1", "Push To Talk 2": "按键通话 2",
    "Push To Talk 3": "按键通话 3", "Push To Talk 4": "按键通话 4", "Quick Look": "快速查看", "Quick Text": "快速文本",
    "Range Dec": "范围减小", "Range Inc": "范围增大", "Range": "范围", "Rate": "语速", "Rating": "等级",
    "Real Name": "姓名", "Realistic HF": "真实 HF", "Recenter": "回到中心", "Refresh": "刷新", "Request": "请求",
    "Reroute": "改航", "Reset": "重置", "Restore": "恢复", "Restricted": "限制区", "Route": "航路",
    "Runway Heading": "跑道方向", "Runway": "跑道", "SID/STAR": "SID/STAR", "SRP": "SRP", "SSR Code": "应答机编码",
    "Save": "保存", "Scale Marker": "比例尺", "Selected Pilot:": "选中的飞行员：", "Send": "发送", "Server": "服务器",
    "Speaker?": "扬声器？", "Start": "开始", "State": "状态", "Store": "存储", "Temp": "温度", "Text Area": "文本区",
    "Time": "时间", "Tool": "工具", "Tools": "工具", "Tracks": "航迹", "True": "是", "Type": "类型", "UPR": "UPR",
    "Unknown": "未知", "Upper Level": "上限高度", "VATSIM ID": "网络 ID", "VATSIM METAR": "VATSIM METAR",
    "VHFEmulation2": "VHF 模拟 2", "VSCS Tone Volume": "VSCS 提示音音量", "Version:": "版本：", "Voice": "语音",
    "Wind Calc": "风计算", "Wind Direction": "风向", "Wind Strength": "风速", "Wind": "风", "Yes": "是",
    "Your Position:": "你的席位：", "TIME_CHECK": "TIME_CHECK", "acid": "呼号",
    # 运行时才填的占位文字
    "label0": "字段", "textLabel1": "—", "textLabel2": "—", "textLabel3": "—", "textLabel5": "—", "textLabel7": "—",
    "textLabel20": "", "dropDownBox1": "", "genericButton1": "--:--", "inputLevelMeter1": "", "insetPanel1": "",
    "mainMenu": "", "menuStrip1": "", "scrollBar1": "",
}
MENU = {
    "positionsToolStripMenuItem": "席位", "mapsToolStripMenuItem": "地图", "toolsToolStripMenuItem": "工具",
    "backToolStripMenuItem": "<", "forwardToolStripMenuItem": ">", "refreshToolStripMenuItem": "⟳",
    "displayToolStripMenuItem": "记录", "clearToolStripMenuItem": "清除", "saveToolStripMenuItem": "保存",
    "filterPositionsToolStripMenuItem": "过滤席位",
}
PLACEHOLDER = {"StripPanelDX": "进程单区域", "SequenceLadderDX": "进场序列", "VSCSControlDX": "VSCS 内话面板"}
missing = set()


def tr(s):
    s = s.strip('"')
    if s in T:
        return T[s]
    if s.strip() in ("", "-", "/", "0", "1", "2", "3", "4", "A"):
        return s
    missing.add(s)
    return s


def esc(s):
    return s.replace("&", "&amp;").replace("<", "&lt;").replace(">", "&gt;").replace('"', "&quot;")


def pos(c):
    p = c["props"]
    x, y = map(int, p.get("Location", "0,0").split(","))
    w, h = map(int, p.get("Size", "0,0").split(","))
    a = f'Canvas.Left="{x}" Canvas.Top="{y}"'
    if p.get("Visible") == "false":
        a += ' IsVisible="False"'
    return a, w, h


def text_align(c):
    anchor = c["props"].get("Anchor", "")
    if "Right" in anchor and "Left" not in anchor:
        return "Right"
    if anchor.endswith("None"):
        return "Center"
    if "Center" in c["props"].get("TextAlign", ""):
        return "Center"
    return "Left"


def flag(cond, attr):
    return f" {attr}" if cond else ""


def emit(c, ctrls, ind, out):
    t, p, sp = c["type"], c["props"], "  " * ind
    a, w, h = pos(c)
    if t not in ("TableLayoutPanel", "FlowLayoutPanel", "Panel", "InsetPanel", "MenuStrip", "ASDControlDX"):
        a = f'Name="{c["name"]}" ' + a
    text = tr(p["Text"]) if "Text" in p else ""
    kids = [ctrls[k] for k in c["children"] if k in ctrls]
    ro = flag(p.get("ReadOnly") == "true", 'IsReadOnly="True"')
    checked = flag(p.get("Checked") == "true", 'IsChecked="True"')
    if t in ("TableLayoutPanel", "FlowLayoutPanel", "Panel"):
        out.append(f'{sp}<Canvas {a} Width="{w}" Height="{h}">')
        for k in kids:
            emit(k, ctrls, ind + 1, out)
        out.append(f"{sp}</Canvas>")
    elif t == "InsetPanel":
        out.append(f'{sp}<Border Classes="inset" {a} Width="{w}" Height="{h}">')
        out.append(f"{sp}  <Canvas>")
        for k in kids:
            emit(k, ctrls, ind + 2, out)
        out.append(f"{sp}  </Canvas>")
        out.append(f"{sp}</Border>")
    elif t == "TextLabel":
        out.append(f'{sp}<TextBlock Classes="wlabel" {a} Width="{max(w, 1)}" Height="{h}" Text="{esc(text)}" TextAlignment="{text_align(c)}" />')
    elif t == "TextField":
        multi = ' AcceptsReturn="True" TextWrapping="Wrap" VerticalContentAlignment="Top"' if p.get("Multiline") == "true" else ""
        out.append(f'{sp}<TextBox Classes="wfield" {a} Width="{w}" Height="{h}" Text="{esc(text)}"{multi}{ro} />')
    elif t in ("GenericButton", "Button"):
        out.append(f'{sp}<Button Classes="wbutton" {a} Width="{w}" Height="{h}" Content="{esc(text)}" />')
    elif t == "ToggleButton":
        if w <= 20 and h <= 20:  # vatSys 的小方块开关就是复选框
            out.append(f'{sp}<CheckBox Classes="wcheck" {a}{checked} />')
        else:
            out.append(f'{sp}<ToggleButton Classes="wbutton" {a} Width="{w}" Height="{h}" Content="{esc(text)}"{checked} />')
    elif t in ("DropDownBox", "ComboField"):
        editable = flag(t == "ComboField", 'IsEditable="True"')
        out.append(f'{sp}<ComboBox Classes="wcombo" {a} Width="{w}" Height="{min(h, 28)}" PlaceholderText="{esc(text)}"{editable} />')
    elif t == "Slider":
        out.append(f'{sp}<Slider {a} Width="{w}" Height="{h}" Minimum="{p.get("Minimum", "0")}" Maximum="{p.get("Maximum", "10")}" Value="{p.get("Value", "0").rstrip("f")}" />')
    elif t == "ScrollBar":
        ori = "Vertical" if h >= w else "Horizontal"
        out.append(f'{sp}<ScrollBar {a} Width="{w}" Height="{h}" Orientation="{ori}" AllowAutoHide="False" Maximum="0" ViewportSize="1" />')
    elif t in ("ChatBox", "RichTextBox", "RadioMessagesBox", "InfoDisplayBox"):
        out.append(f'{sp}<TextBox Classes="wtext" {a} Width="{w}" Height="{h}" IsReadOnly="True" AcceptsReturn="True" TextWrapping="Wrap" VerticalContentAlignment="Top" />')
    elif t in ("NoBarListBox", "ListView"):
        out.append(f'{sp}<ListBox Classes="wlist" {a} Width="{w}" Height="{h}" />')
    elif t == "TreeViewEx":
        out.append(f'{sp}<TreeView {a} Width="{w}" Height="{h}" />')
    elif t == "ASDControlDX":
        out.append(f'{sp}<views:AsdView Name="Asd" {a} Width="{w}" Height="{h}" />')
    elif t in PLACEHOLDER:
        out.append(f'{sp}<Border Classes="dxArea" {a} Width="{w}" Height="{h}"><TextBlock Text="{PLACEHOLDER[t]}" /></Border>')
    elif t == "InputLevelMeter":
        out.append(f'{sp}<ProgressBar {a} Width="{w}" Height="{h}" Minimum="0" Maximum="1" Value="0" />')
    elif t == "MenuStrip":
        out.append(f'{sp}<Border Classes="menubar" {a} Width="{w}" Height="{h}">')
        radar_menu = {"mapsToolStripMenuItem", "toolsToolStripMenuItem"} <= set(p.get("Items", []))
        menu_name = ' Name="RadarMenu"' if radar_menu else ''
        out.append(f"{sp}  <Menu{menu_name}>")
        for it in p.get("Items", []):
            item_name = {"mapsToolStripMenuItem": "RadarMapsMenu", "toolsToolStripMenuItem": "RadarToolsMenu"}.get(it) if radar_menu else None
            named = f' Name="{item_name}"' if item_name else ''
            out.append(f'{sp}    <MenuItem{named} Header="{esc(MENU.get(it, it))}" />')
        out.append(f"{sp}  </Menu>")
        out.append(f"{sp}</Border>")
    else:
        out.append(f"{sp}<!-- 未转换：{t} {c['name']} -->")


names = []
for f in sorted(f for f in os.listdir(SRC) if f.endswith("Window.cs")):
    root, ctrls = parse(os.path.join(SRC, f))
    cls = f[:-3]
    cls = cls[0].upper() + cls[1:]
    names.append(cls)
    if cls in ("ConnectWindow", "StripWindow", "StripSetupWindow", "VSCSWindow", "AudioSettingsWindow"):  # 已手写的交互界面（VSCSWindow 已改为手写的 LandlineWindow）
        continue
    cw, ch = map(int, root["props"]["ClientSize"].split(","))
    title = tr(root["props"].get("Text", cls))
    body = []
    for k in root["children"]:
        if k in ctrls:
            emit(ctrls[k], ctrls, 3, body)
    xaml = f'''<Window xmlns="https://github.com/avaloniaui"
        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
        xmlns:views="using:RadarClient.Views"
        x:Class="RadarClient.Views.Windows.{cls}"
        Classes="vatsys"
        Title="{esc(title)}">
  <!-- 由 tools/gen.py 从 vatSys {f} 的 InitializeComponent 生成：客户区 {cw}×{ch}，控件位置与原窗口一致。 -->
  <DockPanel>
    <views:TitleBar DockPanel.Dock="Top" Title="{esc(title)}" />
    <Canvas Width="{cw}" Height="{ch}">
{chr(10).join(body)}
    </Canvas>
  </DockPanel>
</Window>
'''
    with open(os.path.join(OUT, cls + ".axaml"), "w", encoding="utf-8") as fh:
        fh.write(xaml)
    cs = os.path.join(OUT, cls + ".axaml.cs")
    if os.path.exists(cs):  # 代码文件可能已手工补充逻辑，不覆盖
        continue
    with open(cs, "w", encoding="utf-8") as fh:
        fh.write(f'''using Avalonia.Controls;

namespace RadarClient.Views.Windows;

/// <summary>仿 vatSys {cls}（只有界面，尚未接入功能）。</summary>
public partial class {cls} : Window
{{
    public {cls}() => InitializeComponent();
}}
''')
print("windows:", len(names))
print(" ".join(names))
print("untranslated:", sorted(missing))
