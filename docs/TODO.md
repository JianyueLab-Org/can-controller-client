# 未实现功能清单（逐项实现）

对照原版逐项核对，2026-12-03 建立，2026-12-29 重新核实。做完一项就把 ⬜ 改成 ✅ 并写一句验证方式。
顺序按依赖和对实际管制的影响排：先联网共享、管制必需，再显示工具，最后辅助窗口。

## 第一组：联网与标牌（管制必需）

| # | 功能 | vatSys 来源 | 状态 |
|---|---|---|---|
| 1 | 标牌数据同步 FSD：CFL（TA，高度块编码）、操作信息（SC）、全局操作信息（GD）、指配应答机（BC）、起降跑道（航路首尾 + $AM）；WhoHas / IH 给后上线的席位补数据；只有本席跟踪或无人跟踪才能改，收到非跟踪者的修改忽略；服务器拒绝时恢复原值 | `FDP2.SetCFL/SetLabelData/SetGlobalOps/SetASSR/SetArrivalRunway`、`Network.SendCFL/SendScratchpad/SendGlobalOps/SendASSR/SendWhoHas`、WhoHas 分支 | ✅ FsdCheck（模拟服务器 + 真实 can-fsd）、TrafficCheck |
| 2 | 飞行计划窗口：修改 / 新建计划（$AM 发 SERVER），RFL、航路、备降、备注等字段 | `FlightPlanWindow`、`Network.SendFlightPlanChange/SendNewFlightPlan` | ✅ MOD / CREATE / 系统键（SSR、操作信息、PRL、CFL、跑道）、联机查询（$CQ FP）；机型设备按 vatSys 拆分；FsdCheck、TrafficCheck。激活 / 起飞 / 关联 / 取消依赖未移植的 FDP2 状态机，留到后面 |
| 3 | 指配应答机：自动分配（SSRAssignment.xml）、飞行计划窗口 SSR 字段 | `SquawkAssignment`、`FDP2.SetASSR` | ✅ 规则匹配、排除组、占用检查同 vatSys；飞行计划窗口 SSR 留空 = 自动分配；进程单 ASSR 点击 → 自动分配菜单；顺带补了进程单全局 / 本地操作信息（显示与就地输入）和 ATD 项。TrafficCheck |
| 4 | 管制员消息 / 私聊（ChatWindow、呼号输入框）、系统消息 | `ChatWindow`、`MainForm.pmCallsignTextField_OnReturn` | ✅ 三种聊天窗口（系统 / 管制员 @49999 / 私聊），未读数、私聊列表（中键删除）、发送 → 呼号与在线管制员；分流照 vatSys。TrafficCheck + 截图 |
| 5 | 广播（BroadcastWindow）、请求监督员（RequestHelpWindow） | `Network.SendBroadcast/SendSupervisorMessage` | ✅ 广播须监督员等级；请求监督员发 Wallop（*S），空内容同 vatSys |
| 6 | 移交相关按键：抑制（Inhibit）、快速查看（QuickLook）、UPR | `ASDControlDX` 按键分支 | 🟡 抑制（Shift+小键盘+）：同 vatSys MMI.Inhibit，移交出先撤回、本席管辖先释放、清 CFL、转非管辖、进程单移出，工具 → 抑制列表点击解除，本席接管或收到移交时自动解除，只在本席（`src/RadarCore/Inhibit.cs`）；快速标记按抑制键去掉；快速查看（F3）：选中航迹切换 IQL，否则切换全部 = 工具 → 快速查看全部。TrafficCheck。⬜ UPR 依赖未移植的 FDP2 航路预测 |
| 7 | 查找呼号 / 航路点（菜单输入框 + Find 键，`PaintFoundLocation`） | `MainForm.findTextField`、`ASDControlDX.ShowFoundItem` | ✅ 工具 → 查找 / F4：在线管制员、航迹、航路点、机场，居中并标记 10 秒（`AsdView.Find`）。离屏截图 |
| 8 | 航路显示 / 隐藏 / 改航（Route、HideRoutes、Reroute 键） | `ASDControlDX.PaintRoutes` | ✅ 显示 / 隐藏航路；改航（Reroute 键 / 呼号菜单“在雷达上改航”）：点起点、经过的点、接回的航路点，写回航路并同步 FSD（`RouteParser.Reroute`）。TrafficCheck、离屏模拟点击；未联机实测 |
| 9 | 列表 → 隐藏未知航班 | `hideUnknownFlights` | ⬜ 原版只作用于进场管理的列表，随第 31 项 |

## 第二组：雷达显示工具

| # | 功能 | vatSys 来源 | 状态 |
|---|---|---|---|
| 10 | 短期航路探测 SRP（时间 / 距离 / 默认 / 复位、SRP 键） | `ASDControlDX` SRP | ✅ 工具 → 航路探测（时间 / 距离 / 默认显示 / 恢复），小键盘 * 开关选中的一架，呼号菜单可单独设。按当前地速匀速推算，没有爬升和风。TrafficCheck、离屏截图 |
| 11 | 方位距离线 BRL（菜单与 BRL 键） | `PaintBRLs` | ✅ `AsdView.Brl.cs` |
| 12 | 冲突区域 LATC、最接近点 TOP | `PaintLATCs`、`PaintTOPs` | ✅ 工具菜单 / F2、F1：选中一架再点另一架，中键删除，每 5 秒重算；距离取配置包 Misc.xml 的 LATCValues；推算方法同第 10 项（`ConflictArea`、`ClosestApproach`）。TrafficCheck、离屏模拟点击 |
| 13 | 文本区、经纬度点（添加 / 全部删除） | `PaintTextAreas`、`PaintLatLonPoints` | ✅ 工具菜单 / F9、F10、Shift+F10；只在本次运行有效。经纬度点有离屏截图，文本区未单独测试 |
| 14 | 罗盘、比例尺开关与位置保存 | `PaintCompassRose`、`Settings.ScaleMarkerPosition` | ✅ 工具 → 罗盘、比例尺，位置存 client-settings.json。离屏截图 |
| 15 | 管制员列表（ATC List，可移动） | `PaintATCList` | ✅ 工具 → 雷达上的管制员列表；第二雷达和“过滤非管制员”在显示设置里。未联机实测 |
| 16 | 可见中心：手动设置（VisCenterWindow）、显示 | `PaintVisRange` | ✅ `VisCenterWindow`、地图 → 可见范围圈 |
| 17 | 限制区（RestrictedAreas.xml、RestrictedAreaWindow、动态限制区地图） | `RestrictedAreas`、`DisplayMaps.UpdateDynamicRMaps` | 🟡 读取、按时段显示（提前 15 分钟）、工具 → 限制区 修改（只在本次运行有效）。TrafficCheck、PluginUiCheck。⬜ DAIW 告警（没有移植告警系统） |
| 18 | 高度过滤 / SSR 过滤、禁用过滤、抑制列表、FPASD | `FiltersMenuControl` | 🟡 工具 → 标牌过滤（高度、两组应答机编码；紧急应答机不过滤，重启不保留），禁用过滤 = 快速查看全部，抑制列表。TrafficCheck、PluginUiCheck。⬜ FPASD（显示没有雷达的计划航迹）依赖未移植的 FDP2 航路预测 |
| 19 | 显示设置：亮度 7 项、字号、引线长度 | `DisplaySettingsWindow` | ✅ 设置 → 显示。PluginUiCheck、离屏截图 |
| 20 | 闪烁（移交、告警，600 ms） | `FlashShareTimer` | 🟡 移交闪烁 ✅；⬜ 告警闪烁（没有移植告警系统） |
| 21 | 地形高度 | `DEM`、`PaintTerrainHeights` | ✅ 工具 → 地形高度：第一次打开时从配置包 DEM.xml 的地址下载到数据目录 dem\（`Terrain`）。TrafficCheck；上海配置包实际下载并截图 |

## 第三组：设置与辅助窗口

| # | 功能 | vatSys 来源 | 状态 |
|---|---|---|---|
| 22 | 设置持久化（席位、亮度、字号、SRP / 矢量 / 历史点、窗口位置…） | `Properties.Settings` | ✅ 席位、亮度、字号、引线、航路探测、矢量、历史点、扩展 / 共享标牌、罗盘等开关、各窗口位置（`DisplayState`）。标牌过滤、快速查看全部、SSR 呼号故意不保存。PluginUiCheck（显示设置存取） |
| 23 | 风分量计算 | `CrosswindCalculatorWindow` | ✅ 工具 → 风分量计算。PluginUiCheck |
| 24 | 快速标记（QuickTagWindow） | `QuickTag` | ✅ 点没有计划的航迹呼号 → 快速标记；收到计划、航迹消失或按抑制键后去掉（`QuickTags.cs`）。TrafficCheck、离屏截图 |
| 25 | 发送“联系我”、请求休息 | `Network.SendContactMe` | ✅ F6 / 呼号菜单“请机组联系我”（私聊本席主频率，每架每分钟一次）；消息 → 请求休息（$CQ BY / HI）。FsdCheck（请求休息）；“联系我”未联机实测 |
| 26 | SELCAL | `SELCALWindow`、`Network.SendSELCAL` | ✅ 消息 → SELCAL / 呼号菜单：在发射频率上发文字，按备注 SEL/ 查呼号；不发音调（语音引擎没有接口）。编码检查 TrafficCheck；未联机实测 |
| 27 | 通播编辑器 / 请求（ATIS）、AIS 请求与显示（METAR） | `ATISEditorWindow`、`METWindow`、`MET` | 🟡 信息 → AIS 请求：METAR、在线席位的 ATIS。FsdCheck（ATIS 报文）。⬜ 通播编辑器（另有 can-atis 项目）、配置包 MET.xml 里的 TAF / NOTAM 网址 |
| 28 | 预计（ESTWindow）与 EST 报文 | `Network.SendEST` | ⬜ 服务器会转发 EST 报文；各点预计时间依赖未移植的 FDP2 航路预测 |
| 29 | 踢出（KillWindow，监督员）、调试窗口 | `Network.SendKillRequest` | 🟡 呼号菜单“踢出…”，只有监督员可见，必须写原因，服务器也检查等级。FsdCheck（报文），未在真实服务器上试。⬜ 调试窗口 |
| 30 | 浏览器窗口（配置包网页） | `BrowserWindow` | ✅ 信息 → 网页：配置包 MET.xml 的 Browsers，用系统浏览器打开（不做内置浏览器窗口）。未单独测试 |
| 31 | 进场列表 / 进场管理（AMAN） | `SequenceWindow`、SequenceLadder | ⬜ 依赖未移植的 FDP2 航路预测和排序 |
| 32 | GRIB 高空风 | `GRIB` | ⬜ 数据来自第三方私人服务器，没有可用的数据源 |
| 33 | CPDLC | `CPDLC`、`MessageEditorWindow` | ⬜ 服务器协议里没有 CPDLC 的说明；没有功能的 CPDLC 菜单项已去掉 |
| 34 | 音频设置、语音 / 内话（AFV） | `AudioSettingsWindow`、`AFV` | ✅ 经 can-audio 引擎；真实服务器上的联调未做 |

## 清单外（用户追加）

| 项 | 状态 |
|---|---|
| 放行页面（窗口 → 放行；航班菜单“放行…”）：`src/RadarCore/Clearance.cs` + `Views/Windows/ClearanceWindow.cs` | ✅ 逻辑类似 VATPRC CLR 插件但全部自写（**不读、不用该插件及其数据文件**，许可禁止）。离场程序取 NavData `sids.txt`，起始高度按机场 / 跑道在页面里设（默认 900 米），检查跑道、SID 与首点、公制高度层与东西向、应答机；放行写航路首段（DEP/RWY SID）、SSR、CFL 并同步 FSD。“已放行”只在本席。指令用模板（`clearance.json` 的 "*" 项，页面“模板…”编辑，`[ ]` 可选段）。无翼展检查（没有可用数据源）。默认指令按用户给的格式：“…可以按计划航路放行去{目的地}，跑道…，…离场，起始高度修正海压…m，修正海压…，离地后联系…，应答机…”，英文同构。QNH 联机时向服务器要 METAR（`$AX…:SERVER:METAR:机场` → `$AR`），可手填；离地后联系的席位按机场设置（选扇区自动填英文名与频率，中文名手填） |
| VSCS 加频率：配置包扇区、在线管制员，找不到的席位可自定义频率（118–136.975） | ✅ 连上 FSD 即可加（原来要 AFV，从未可用）；语音仍未接，频率只用于文字和主频率 |
| 标牌归属：后上线时由 WhoHas 的 IH 回答得知他席已接管的航班（vatSys IHaveTargetReceived），不再显示为无人跟踪而可修改 | ✅ TrafficCheck、FsdCheck |
| 只能移交给在线的管制席：移交列表只列在线席位，`Traffic.CoordinateAsync` 也拒绝不在线的对象（离线模拟同样） | ✅ TrafficCheck |
| 放行航路用 Navigraph / vatSys 写法：开头 “SID/跑道”（无程序时 “机场/跑道”）再接航路；指令按用户给的中英文原文（SID 读作 出口点-编号，如 AVBOX-9X） | ✅ TrafficCheck |
| 进程单按 vatSys StripPanelDX：分栏颜色（边框用前景色）、字段颜色（有自己 Colours 时 State/Default = 进程单文字色，否则呼号 / CFL / 指示箭头用状态色）、外框 2 像素（选中为状态色）、箭头图形、CFL 块显示 BLK、跑道 / 程序起飞前离场起飞后进场、管制扇区显示名称；点击区域补上 Strip_SIDSTAR（选 SID / STAR）、Strip_Controller（左键移交、右键扇区）、Strip_SIDSTAR_Expand / CFL_Expand / Point_Expand、Label_NewCFL_Toggle、Strip_Delete 先确认 | ✅ 截图；⬜ Strip_State / ATD / Point / ETO / MPR 依赖未移植的 FDP2 |
| 进程单大小：50%–300%、间距、随窗口宽度变化、Ctrl + 滚轮，各窗口位置和大小记住；几何、字体、按下反白、松开执行、点击区域、呼号中键弹出展开同 vatSys StripPanelDX | ✅ 离屏渲染 + 模拟点击 |
| 应答机与指配编码不符：进程单呼号上方加一行“应答机应为 xxxx（现 yyyy）” | ✅ |
| 进程单选进场程序与跑道：`FDP2.SetSID/SetSTAR/SetArrivalRunway/SetDepartureRunway`，航路首尾 “程序/跑道”，换跑道时保留仍适用的程序或按进出场点自动选；STAR 来自 NavData stars.txt | ✅ TrafficCheck |
| 修改计划全部同步 FSD：`FDP2.ModifyRoute`（须权限，$AM，被拒恢复）、`FDP2.TryCreateFDR`（同完整 $AM） | ✅；PRL、绕飞、SAR、本地操作信息仍只在本席（vatSys 同样不发） |
| 移交后闪烁可抑制：移交出被接受后的 PostJurisdiction 按 vatSys 20 秒结束（原来一直闪），点一下标牌即确认不再闪，工具 → 移交后闪烁 可整体关闭（存 client-settings.json） | ✅ TrafficCheck |
| CRC 音效：`Sounds.cs`（winmm，异步，同一声音 400 ms 内只响一次），收到频率文字 / 管制员频道 / 私聊 / 广播 / 移交请求 / 移交被接受 / 错误 / 紧急应答机时响；设置 → 常规与音频 里开关。wav 不进 git，用 `tools/import-crc-sounds.ps1` 从本机 CRC 复制到 `src/RadarClient/wav` | ✅ 手动听 |
| CRC 同款工具窗口（`CrcToolWindow`：布局和操作照 CRC，外观已统一为客户端主题——Window.vatsys + 公共 TitleBar、主题令牌颜色，可调大小）：消息（Ctrl+M，`MessagesWindow` + `MessageCenter`，主页 + 私聊页、按类型着色、命令行、已选航空器框、Tab / Ctrl+Tab / Ctrl+W / Esc）、管制员列表（Ctrl+L，按设施分组可折叠、双击私聊）、语音开关（Ctrl+I，卡片 TX/RX/SPKR/XC/XCA/删除，添加次要频率对话框）。原 ChatWindow 与停靠消息区已删 | ✅ 截图；语音未接，SPKR / XC / XCA 只保存选择，“扩展主频率”不可用 |
| 消息菜单未读只亮对应项（原来子项继承父菜单前景色全亮） | ✅ |
| VSCS 从顶部频率点开；VSCS 菜单列去掉“文字”按钮 | ✅ |
| 雷达滚轮以鼠标位置为中心缩放 | ✅ 手动 |
| 服务器列表从 `https://api.ceruleanavi.net/api/v1/servers` 取（`Extensions/ServerDirectory.cs`，失败用内置 CAN / CAN备用 / Sweatbox），连接时用服务器给的端口 | ✅ |
| 左上角连线后显示登录呼号，未连线显示席位名 | ✅ |
| 快捷短语（alias，格式同 CRC `%LOCALAPPDATA%\CRC\Aliases\*.txt`）：程序目录 `Aliases\Alias.txt`（自带默认，`Alias.example.txt` 是格式说明），启动时读，`.reloadaliases` 重读；`$1…`参数、嵌套、展开成命令，$变量 / $函数见 `src/RadarClient/Aliases.cs` | ✅ 截图（.cm / .zsq 展开） |
| VCH（地面请求 / 待命点 / CTL / CFT / 提醒 / 地面状态 / 地面列表）：用户的 vatSys 插件 VCH 1.0.6 源码放在 `plugins/VCH`（GPL v3），按兼容层编译成 `CanVCH.dll` 放到 `Plugins\VCH\`（仅 Windows），数据存 CAN 数据目录 `VCH\`；原版 VCH 仍按冲突跳过 | ✅ 加载、菜单、地面列表截图；标牌项要在配置包 Labels.xml 里加 VCH_* |
| 密码只在本次运行的内存里，重启要重新登录；连接窗口没有账号密码（重新登录…）；旧版存的密码自动删除 | ✅ 离屏测试（数据目录各文件不含密码） |
| 常规设置（照 CRC，无账号密码）：FSD / 语音服务器、确认、提示音、消息窗口键和字号、音频、PTT | ✅ 离屏测试 |
| 添加次要频率的设施与顶栏“席位”菜单同一套分组（`PositionGroups`） | ✅ 离屏测试 |
| 机场天气（右键拖动位置，字号在常规设置）：连线后显示可见范围内机场的风和修压（`RangeWeather`），工具 → 机场天气 开关 | ✅ TrafficCheck、离屏截图；真实服务器未试 |
| 日本扇区“扩展扇区”（can-sector OnlineSectors，`extend=on`） | ✅ 离屏测试（模拟连线）；真实服务器未试 |
| 顶栏菜单整理：只列能用的功能，未实现的项做好后再放进菜单；重复入口合并 | ✅ 离屏截图 + 模拟点击、PluginUiCheck |
| 进程单颜色和风格统一为客户端主题（`StripTheme`） | ✅ 离屏截图（模拟航班：选中、指向、按下、展开） |
| 航路显示带离场 / 进场程序（`RouteParser`、`CanClearance.ProcedurePoints`）；标牌按状态分层，本席管辖在最上面 | ✅ 程序：TrafficCheck；标牌分层未单独测试 |
| 按键设置支持鼠标键（雷达命令、PTT） | ✅ PluginUiCheck（录入、雷达命令）；鼠标 PTT 未实测 |
| 航路显示标 TC / BOD / TD（`RouteProfile`）；进程单窗口四边可拖、随宽度伸展 | ✅ TrafficCheck、离屏截图 |
| 升降箭头和 TC / BOD / TD 不再抖动（`VerticalFilter`）；航路显示画 ILS 进近（`ApproachPath`）和各点过点时间 | ✅ TrafficCheck、离屏截图 |
| 地面显示缩放不设限；消息窗口呼号跟随选中的航班；放行窗口呼号搜索 | ✅ 离屏模拟操作 |
| 观察员（OBS）限制：不能接管 / 移交、改标牌和计划、放行、发射、频率文字、内话拨号 | ✅ FsdCheck |
| 地面窗口：四字码跳转机场、最近机场记忆（`GroundAirportBox`） | ✅ 离屏模拟输入 |
| 进程单航空公司无线电呼号（中英文，`Callsigns\` 可自定义） | ✅ 离屏截图 |
| 呼号菜单“直飞”：前方航路点列表，改航后同步 FSD（`RouteParser.DirectOptions`） | ✅ TrafficCheck（航路改写）、离屏点击；未联机实测 |
| 放行页面的机场只列本席管制范围内的，随管辖扇区变化更新 | ✅ TrafficCheck、离屏打开窗口 |
| 登录向 CAN 账号服务器验证；“管理配置包…”从服务器安装 / 更新 / 卸载（`SectorPackages`） | ✅ PluginUiCheck、线上 API 实测（正确密码登录未测） |
| 客户端检查更新：ID `can-sector` 要在 can-api 登记 | ⬜ 等 can-api 合并部署 |
| 多开：几个进程经 localhost 共用一条 FSD 连接（`CanFsdLocal`） | ✅ FsdCheck（两个进程、假服务器）；真实服务器和完整界面双开未试 |
| 机场天气单独删除 / 按 ICAO 添加、右键单击移动 | ✅ PluginUiCheck 模拟输入、离屏截图 |
| 界面中文 / 英文切换（`Lang.cs`、`Lang/en.txt`）：登录窗口按钮或 设置 → 常规，立即生效；can-sector 的扇区插件、配置包内容和中文放行指令不翻译 | ✅ LangCheck、离屏检查（48 个窗口） |
