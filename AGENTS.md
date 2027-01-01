# CAN 雷达管制客户端 — 智能体交接文档

给接手本仓库的智能体（包括以后的 Claude 会话）用。先读完“用户已确认的要求”和“下一步”，再动代码。
用户用中文交流，界面文字全部中文。最后更新：2026-12-02（CAN FSD、两套插件、航班、标牌和进程单）。

### 接手续读

以下为本轮更新，后文的历史待办如有出入以此处为准。

- **多开共用一条 FSD（2027-01-01，用户要求；只共享 FSD）**：`src/RadarCore/CanFsdLocal.cs`。连上服务器的进程是主进程，在 127.0.0.1 随机端口共享，端口和一次性令牌在数据目录 `local-fsd`（主进程一直占用，退出即删；不含密码）。其他进程载入配置包后每秒检查并自动加入（`CanFsd.IsLinked`），先收当前状态再收事件，操作交给主进程执行；主动断开的那次不再自动加入，连接窗口的“加入本机连接”可再加入，登录窗口也有这个按钮（不用密码）。主进程断开则全部离线，不接替。可见中心、范围、频率、管制员信息以主进程为准；语音、内话只在主进程；PRL、绕飞、SAR、抑制等本来不上网的数据各进程独立。新加 FSD 操作时：公开方法开头加 `Forward(…)`，在 `ExecuteAsync` 里登记；服务器不回显的修改还要触发 `own…` 转给其他进程。设置文件共用，后保存的覆盖先保存的；日志第二个进程起为 error_log-2.txt。检查：FsdCheck 的 `LocalCheck`（真的另起进程）。
- **没有飞行计划（$ER 8）不再提示（2027-01-01，用户要求）**：手动查询由飞行计划窗口自己报。
- **机场天气增删（2027-01-01，用户要求）**：鼠标移到一行上，左键点行尾 × 删除该机场；列表下面的 + 输入 ICAO 添加（不限范围，没有天气显示 --），删掉的也这样加回；存 `WeatherAdded` / `WeatherHidden`。移动：右键单击拿起、再按右键放下、中键取消，按住右键拖动仍可用。检查：`CAN_WEATHER_CHECK=<配置包目录>` 运行 PluginUiCheck。
- **去 vatSys 命名（2026-12-21，用户要求）**：文件夹、项目文件、脚本、环境变量和界面文字不再用 vatSys 的名字，代码可以保留。`src/vatSys` → `src/RadarCore`（RadarCore.csproj），`src/VATSYSControls` → `src/LegacyControls`（LegacyControls.csproj），`tools/import-vatsys-files.ps1` → `tools/import-legacy-files.ps1`，环境变量 `CAN_VATSYS_FILES` → `CAN_DATA_FILES`、`CAN_VATSYS_INSTALL` → `CAN_LEGACY_INSTALL`（旧名不再认）。**程序集名 `vatSys.dll` / `VATSYSControls.dll`、命名空间 `vatsys`、样式类 `Window.vatsys`、Navigraph 格式 `vatsys_v1` 不能改**（插件按程序集名绑定，格式是 Navigraph 的接口值）。新加的界面文字用“原版”等说法，不写 vatSys。VCH 里两个颜色标签改成了 Profile / Profile Colour（只改了本仓库）。下文旧路径按此对应。
- **未实现功能以 `docs/TODO.md` 为准**（用户要求逐项实现，做完一项更新状态）。第 9 节是旧记录。
- **仓库已从 SHA-256 转成 SHA-1**（2026-12-03，GitHub 仓库重建）。CI 改回 `actions/checkout`。本地编译若报 SourceLink 错误，加 `-p:EnableSourceLink=false`。
- **标牌数据同步 FSD**（`src/RadarCore/LabelSharing.cs`、`CanFsdLabels.cs`），照 vatSys Network：CFL → `$CQ…:TA`（高度块 = (下限<<32)+上限，等于 RFL 时 0）、操作信息 → SC、全局操作信息 → GD、应答机 → BC、起降跑道写在航路首尾后 `$AM` 发 SERVER；新计划发 WH，持有者用 `#PC…CCP:IH/SC/BC/TA/GD` 回答。`FDR.HavePermission` = 本席跟踪或无人跟踪（联机还须非观察员）；收到非跟踪者的修改忽略；联机修改经 ping 夹住等服务器确认，被拒绝恢复原值。PRL、绕飞、SAR、目视标志与 vatSys 一样只在本席。测试：`tools/FsdCheck`（`check-can-server.ps1` 要用 pwsh 运行）、`tools/TrafficCheck`。

- **2026-12-06（CRC 窗口、快捷短语、VCH）**：消息 / 管制员列表 / 语音开关改为 CRC 同款工具窗口（Ctrl+M / L / I，`Views/Windows/CrcToolWindow.cs`、`MessageCenter.cs`、`MessagesWindow.cs`、`ControllerListWindow.cs`、`VoiceSwitchWindow.cs`），参考 `G:\vNAS-for-CAN\CRC-source-code`（只读）。外观与其他子窗口统一（Window.vatsys + TitleBar，颜色取主题令牌，见 `CrcToolWindow` 的静态画刷；语音开关按钮用主题按钮的 .on / .tx / .rx），不再用 CRC 的黑底配色。快捷短语 `src/RadarClient/Aliases.cs`，读程序目录 `Aliases\Alias.txt`（CRC 格式）。CRC 音效 `Sounds.cs`，wav 用 `tools/import-crc-sounds.ps1` 导入，不进 git。服务器列表走 API（`ServerDirectory.cs`）。PostJurisdiction 20 秒结束（vatSys），可关闭移交后闪烁。地面请求等逻辑用用户自己的 VCH（`plugins/VCH`，源码来自 `G:\vatSys\VCH`，GPL v3），编译进 `Plugins\VCH\CanVCH.dll`；改 VCH 时两边同步。测试时 ATOP 插件每次启动会在默认浏览器开一个 localhost:8180 页面。
- **本轮追加（详见 `docs/TODO.md` 末尾“清单外”）**：放行页面（机场只列本席管制范围内的，`CanClearance.InControlArea`，用户 2026-12-22 要求，范围外航班菜单也没有“放行…”；自写，不碰 VATPRCPlugin 的任何文件，指令为可编辑模板）；VSCS 可自定义频率；IH 设他席归属；移交只对在线席位（列表也只列在线的）；`ModifyRoute` / `TryCreateFDR` 走 FSD。子窗口用代码建（无 NameScope）时 `OpenWindow` 不能用 `FindControl`，已改为 `NameScope.GetNameScope(window)?.Find`。

- **CAN 扇区与插件（2026-12-15）**：扇区配置包和扇区插件都在 `../can-sector`（插件源码 `plugins/`，构建脚本 `tools/build-plugins.ps1` 编译后放进各配置包的 `CanPlugins\`）。客户端在载入配置包后从 `<配置包>\CanPlugins` 加载原生插件（`MainWindow.LoadPlugins`）。扇区插件用到的客户端钩子：`AsdView.LabelTypeFilter`、`AsdView.ExtraRotation` / `PositionLoaded`、`MainWindow.ChildWindowName`；主窗口地图勾选同步是递归的。
- **日本扇区固定 FT / KTS（2026-12-22，用户要求）**：can-sector `Profiles/RJJJ/Units.txt` 写 `level=ft`、`speed=kt`、`fixed=on`，LevelTools 不提供任何单位切换；客户端放行窗口按 `CanClearance.UseFeet`（读同一文件的 `level=ft`）改用英尺、FL 高度层（东单西双）和英尺指令，起始高度与指令模板另存（`InitialClimbFeet`、`"*ft"`），不影响中国各区的米。
- **启动先登录（2026-12-15，密码规则 2026-12-22 用户要求改）**：`App` 依次打开 `LoginWindow`（CID / 密码）、`ProfileSetupWindow`（仿 CRC NewProfileDialog，选配置包），然后才是主窗口。**密码只在本次运行的内存里**（`CanAccount.Password`）：不写文件、不进凭据库、不进命令行；FSD 和语音都用它，程序关闭或重启（切换配置、导航数据更新后重启也算）就要重新登录。连接窗口没有账号密码框，只显示 CID 和“重新登录…”（换账号或密码输错时用）。旧版本存进系统凭据库的密码在登录窗口打开时删掉（`ConnectPreferences.ForgetOldPassword`）；`CredentialStore` 现在只存 Navigraph 令牌。`Account.Privacy.Protect` 登记 CID、密码、姓名、呼号，error_log.txt 写入前 `Privacy.Sanitize` 脱敏；connection.json、error_log.txt 用 `PrivateFiles` 写；登录、连接、常规设置窗口对 CAN 插件不可见。`CAN_SKIP_LOGIN=1` 供测试跳过。设置 → 切换配置…在线时先确认、断开再重启。“管理配置包…”（`ProfileManageWindow`，仿 CRC Manage Installed ARTCCs）只在登录后可用。登录和配置包管理已接 API（见下条）。
- **常规设置（2026-12-22，照 CRC General Settings）**：设置 → 常规…，`GeneralSettingsWindow`：姓名、FSD 服务器、语音服务器和 IP 版本（像 can-pilot 一样分开选，列表来自 `ServerDirectory`）、自动连接语音、各种确认、提示音、消息窗口的键和字号、音频设备与 PTT1 / 2。没有账号密码。音频部分是 `AudioSettingsPanel`，与音频设置窗口共用。CRC 的 Discord、数字键盘反转、显示页保存提示、音频 API、无线电音效没有做。
- **机场天气（原名左上角天气，2026-12-22，用户要求）**：按住右键拖动文字移位置（`WeatherX/Y`），字号和位置复位在 设置 → 常规与音频（`WeatherFontSize`）：`src/RadarCore/RangeWeather.cs` + `AsdView.PaintWeather`。连线后显示可见范围圈内机场的 “ZSPD 09005MPS Q1018”，按报文原样只留风和修压；机场取配置包 Airspace.xml 的 SystemRunways，有席位的在前、再按远近，最多 40 个；每 10 秒请求一个（can-fsd 每连接每分钟限 8 次），10 分钟更新一次；只有手动请求（`RequestMetar` 的 force）才提示没有天气，can-fsd 的 `$ER 9` 机场字段为空、机场在说明里。只有主窗口显示，开关：工具 → 机场天气（`ShowRangeWeather`）。比例尺默认位置右移到 240，给它让位。`CanClearance.RequestMetar(string, bool)` 扇区插件在用，签名不要改。
- **顶栏菜单整理（2026-12-22，用户要求删掉没意义的、合并重复的）**：顺序为 席位 / 地图 / 窗口 / 工具 / 消息 / 设置 / 信息，**只列能用的功能**；没做的（限制区、显示设置、GRIB、进场列表、AMAN、通播、SRP、FPASD、过滤、快速标记、LATC / TOP、SELCAL、文本区、查找、AIS 等）不放菜单项，做好后再加。连接、扇区、可见中心并入“席位”（点顶部席位 / 呼号也打开它）；自动 / 手动可见中心都在可见中心窗口里，范围圈开关是 地图 → 可见范围圈；声音和音频设置只在 设置 → 常规与音频；Navigraph 只有一项，操作在窗口里；“禁用过滤”改名“快速查看全部”；恢复隐藏的进程单在 窗口 → 进程单；错误窗口在 信息 → 错误。勾选项点了不收起菜单，快捷键按键盘设置显示。扇区插件依赖菜单的 Name、设置里的“检查更新”文字和 MapsMenu 前三个固定项，不要随意改。第 9.1 节和下文的旧菜单路径以此为准。
- **观察员限制（2026-12-22，用户要求）**：`Network.IsObserver`（登录席位类型 0；`_OBS` 呼号在 `CanFsd.ConnectAsync` 里强制为 0）。发包层 `ConnectedController()` 拦接管 / 移交 / 标牌 / 改计划，`SendTextAsync` 拦频率文字，发射频率固定 199.998；界面层 `Traffic.CanCoordinate`、`HasPermission`、`SubmitFlightPlanAsync`、`VSCSFrequency.Transmit`、`Audio.Call`。新加会发管制报文的功能要用 `ConnectedController()`。观察员仍可收听、私聊、发管制员频道、呼叫监督员、用本地工具。检查在 FsdCheck。
- **地面窗口机场输入框（2026-12-22，用户要求，做法同用户自己的 better-ground-window）**：`Views/GroundAirportBox.cs`，菜单栏左端四字码 + ▾ 最近机场（`ClientSettings.GroundAirports`）。跳转走 `RadarWindowMenus` 的 `Select`。该插件的无限缩放、Top-Down 等没有移植；can-sector 的 DisplaySwitch 主窗口地面显示没有这个框。
- **进程单无线电呼号（2026-12-22，用户要求）**：`Telephony.cs` 提供 `STRIPCALLSIGN_TELEPHONY`（“AIR CHINA/国航”），先于插件。数据在程序目录 `Callsigns\`：`ICAO_Airlines.txt` 随程序发布（源码位置 `src/RadarClient/Callsigns/`，UTF-8；用户 2026-12-22 同意公开），`Custom.txt` 是用户自己的（`代码=英文/中文`，不要随程序发布，免得覆盖），存盘自动重读。入口 设置 → 进程单…。can-sector 的 StripCallsign 插件因此不再需要。
- **席位分组**：`Views/PositionGroups.cs` 是顶栏“席位”菜单和“添加次要频率”的设施列表共用的（用户要求两处逻辑一样）。Landline 的耦合键写 XC（用户要求带英语）。
- **扩展扇区（2026-12-22，用户要求，只给日本扇区）**：can-sector 的 OnlineSectors 插件，窗口 → 扩展扇区；配置包目录 `OnlineSectors.txt` 写 `extend=on` 才有。说明见该插件 README。
- **登录与配置包接 API（2026-12-25，用户要求）**：登录走 `POST /api/v1/public/auth`（`CanAccount.SignInAsync`；不用 `/auth/signin`，那是网页会话）。明确拒绝（密码错、账号停用、限流）才拦，服务器连不上照样进入，密码由 FSD 验证（`CanAccount.Verified` 为 false）；成功的回包带密码原文，不要记日志。配置包：`Extensions/SectorPackages.cs`，接口 ID `can-sector-data`，一个 zip 含全部配置包，装到 `Files\Profiles`，记录在 `Files\can-sector.json`（更新时删旧版独有的文件、保留用户加的；卸载的不再装回）。检查在 PluginUiCheck；设 `CAN_LIVE_API=<截图目录>` 时改为对线上 API 实测。
- **检查更新（can-api 要登记 `can-sector` 后才有结果，之前返回 404）**：`Extensions/UpdateChecker.cs`，客户端 ID `can-sector`（已发布的版本都用它，不能改）。`GET https://api.ceruleanavi.net/api/v1/clients/latest?client=can-sector&version=<本地版本>` → `update.latest`（是否更新由本地比较）、`apps["can-sector"].download / sha256 / size`（回包可包在 data 里）；download 缺省时用 `GET /api/v1/clients/download/can-sector?v=<版本>`。只走 HTTPS，没有 sha256 不下载，下载到程序目录 `Updates\` 并校验大小与 SHA-256，不自动替换程序。启动时后台查一次（有新版才弹 `UpdateWindow`），设置 → 检查更新手动查。本地版本取 InformationalVersion（如 0.1.0-beta.12），比较时正式版高于同号 beta。
- **Navigraph 导航数据（2026-12-21，等客户端 ID）**：照 vatSys `NavigraphOIDC`，`Account/Navigraph.cs` + `Views/Windows/NavigraphWindow`，菜单 设置 → Navigraph（关联 / 取消关联、检查导航数据更新）。配置包载入后用刷新令牌静默登录并检查，有新周期问“下载并重启？”。与 vatSys 不同：登录用设备码 + PKCE（`identity.api.navigraph.com/connect/deviceauthorization`、`/token`），不用 vatsys:// 协议；数据走 `api.navigraph.com/v1/navdata/packages?format=vatsys_v1`；每个文件按 hash 校验 SHA-256，先下到 `NavData.download` 再整体替换 NavData（旧目录里包中没有的文件保留）；刷新令牌存系统凭据库（`CredentialStore.Navigraph`，CredentialStore 已改为按 Slot 存多个条目）。**客户端 ID / 密钥留空**（`Navigraph.DefaultClientId / DefaultClientSecret`），用户向 Navigraph 申请后再填；也可用 `-p:NavigraphClientId=` 或环境变量 `CAN_NAVIGRAPH_CLIENT_ID / SECRET`。不能借用 vatSys 的 client id。尚未用真实账号测过。
- **语音与内话（2026-12-21，用户要求）**：照 JianyueLab-Org/can-audio 接入。Python 语音引擎只在 can-audio 维护（controller/bridge.py，JSON Lines，协议见那边 controller/README.md），本仓库不放 Python：从源码运行时找同级或仓库里的 `can-audio/`（`tools/sync-voice.ps1`，可用 `CAN_AUDIO_DIR` / `CAN_PYTHON`），发行包是 `tools/build-voice.ps1` 打包的 `Voice/can-voice.exe`（CI 从 can-audio main 打包）。客户端部分在 `src/RadarClient/Voice/`：`VoiceBridge`（进程）、`VoiceEngine`（FSD 上线后用同一 CID / 密码连 audio 服务器，密码只在内存；VSCSFrequency 的 RX/TX/XC 编成 sync，观察员不能发；rx/tx/line 事件经 RadarCore `VoiceHost` 写回 VSCS 数据；每 15 秒读 data.ceruleanavi.net 做呼号 → CID 和距离静音）、`PttInput`（PTT1/2 地空、通话中发内话，PTT3/4 内话；Windows 低级键盘钩子全局生效）、`VoiceSettings`（voice.json）。内话是 can-audio 新增的 `line` 命令 / 事件（Mumble 私聊信令 + 会话 VoiceTarget），线路表 = 在线正式管制席位（`VoiceHost.RefreshLines`），IA 冷线振铃、OVR 热线自动接通。**VSCS 改名为 Landline**（`Views/LandlineView.cs`、`Views/Windows/LandlineWindow`，界面文字汉化（TX / RX 保留原名，用户要求），2026-12-22 起照用户给的 FAA TRACON / 塔台触摸屏实物照片：黑底、深蓝方键、橙字、选中亮下沿绿条 / 告警红条；左频率行，中拨号盘，右直通键，最右功能键 IA / CA / OVR / REL 等；拨号号码 = 对方主频率（121.750 拨 121750，可只拨开头）或 CAN ID；用户要求不再用 vatSys 样式）。**Landline 与语音开关互相替代**：语音开关是简易面板（只有频率，不接内话：来电自动拒接、PTT3/4 不发），Landline 是高级面板（地空频率 + 内话）；打开一个就关掉另一个，选择存在 client-settings.json 的 `AdvancedVoicePanel`，启动、Ctrl+I、点顶部频率都开选中的那个（`MainWindow.VoicePanelName`）。插件 API 的 `VSCSFrequency` / `Audio.VSCS*` 等名字不能改。音频设置窗口重写（设备、音量、降噪、麦克风校准）。改协议要两个仓库一起改。检查：`tools/VoiceCheck`；can-audio 的 `controller/test_landline.py`。未做：按频率走扬声器（引擎只有一路输出）、真实服务器上的联调。
- **航路显示的 TC / BOD / TD（2026-12-22，用户要求，移植自用户自己的 lpxlpx7/my-vatsys-sector LevelTools）**：`src/RadarCore/RouteProfile.cs`，在 `AsdView.PaintRoutes` 画圈和文字。TC / BOD 按当前升降率和地速到许可高度（没有就 RFL）；TD = 目的地前 (巡航高度 − 标高，千英尺) × 3 + 10 海里。单位按配置包 `CanClearance.UseFeet`，不跟随 LevelTools 插件里手动切换的单位。
- **进程单颜色和风格用客户端主题（2026-12-22，用户要求，取代下一条和第 5 节里“样式同原版”的部分）**：`StripTheme.cs` 只取主题令牌，不用配置包的进程单颜色；布局、字段、点击动作仍来自 Strips.xml。圆角细边框卡片、左侧状态色条（管辖绿、移交黄、已通报青、其余灰）、等宽字体 13 / 16 px、次要字段灰字、可点字段指向时变亮、按下和选中用强调色。布局或插件写的颜色标识按含义换成主题色，插件给的 RGB 和航迹颜色照用。
- **进程单（2026-12-22，用户要求大小可调、风格和点击区域与 vatSys 统一）**：`StripLayoutTemplate` 用原版 100% 像素（Terminus 16/18 px 粗体，字宽 8/10、行高 14/16、行内边距 4,2,4,2），`StripCard` 整体缩放。点击照 StripPanelDX：只有写了点击动作的字段、插件字段和箭头能点，按下反白、松开执行，拖到空白处取消，空白处没有反应；呼号中键在原位弹出展开的进程单；斜放 40 像素，记在 `StripBoard`。航路点从最近飞过的点列起（`RouteParser`），ETOP / ETA 按地速推算；FDRState 用原版缩写（CONT / COOR / HND / UCTL / PREA）。窗口四边可拖；变宽时进程单伸展（先显示展开才有的航路点，再加宽备注 / 操作信息，`StripLayoutTemplate.Get(extended, width)`），变高多显示几张；`OpenWindow` 给 CanResize 的窗口自动补 `ResizeGrips`。大小 50%–300%、间距、文字随窗口宽度缩放、各窗口位置存 client-settings.json（`Strip*`），入口：设置 → 进程单…，或窗口里 Ctrl + 滚轮。Strip_State / ATD / Point / ETO / MPR 按下有反白但没有动作（等 FDP2）。
- **提交说明和仓库文件里不要写本机的 vatSys 源码路径**（用户要求）。
- **启动后默认打开 CRC 三个工具窗口**（消息、管制员列表、语音面板，配置包加载完后），以及“全部进程单”（2026-12-22 用户要求）。管制员列表每行都显示频率：已开频为发射频率（多个时提示全列），未开频显示灰色 199.998，观察员也显示。
- **Landline / 语音开关**（旧记录：VSCS 曾只管内话，2026-12-21 起改为 Landline 高级面板，见上）：添加次要频率对话框两边共用（含“自定义”名称 + 频率）。语音开关去掉了“扩展主频率”。键盘设置录入中按 Esc 去除该键。
- **航路显示、可见中心、拉线（`Views/AsdView.Overlays.cs`、`AsdView.Brl.cs`）**：航路 = Route 键（小键盘 -）/ 呼号菜单“显示航路”，HideRoutes（Shift+小键盘 -）全隐藏；`RouteParser`（`src/RadarCore/RouteParser.cs`）自己解析 FDR.Route（航路按前后点截取，FDP2 未移植），雷达上带离场 / 进场程序的航路点（用户 2026-12-22 要求；`Points(fdr, procedures: true)`，坐标取 sids.txt / stars.txt 的 `CanClearance.ProcedurePoints`，进近 apps.txt 不画；进程单不带），从飞机画到未飞过的点并标预计时间。可见中心 = `vatSys/VisibilityCenters.cs`（最多 4 个，自动模式固定在席位默认中心、不随平移跑——用户要求），`VisCenterWindow` 手动加 / 删 / 在雷达上点放；主中心随 `%` 发，次要中心在服务器 CAPS 带 SECPOS=1 时发 `'` 包（`CanFsd.UpdateSecondaryCenters`）；范围圈未连线时用 connection.json 的范围。拉线 = vatSys BRL（改名“拉线”）：BRL 键（退格）/ 工具 → 拉线，信息框距离、磁航向（反向）、挂航迹时的时间，左键点框重拉、中键删，工具 → 清除拉线。`GraphicRTE`、`MMI.VisCenters` 已从 Generated.cs 移到手写代码。
- **数据全部在程序目录，不读 vatSys 的目录**（用户要求）：`Files\Profiles`、`Files\NavData`、`Files\Default*.xml`（原 ProgramData\Sawbe.com\vatSys）、`Plugins\`（原 vatSys bin\Plugins，不再查注册表）、`wav\`。从已装 vatSys 复制一次：`tools/import-legacy-files.ps1 -Target <程序目录>`。`CAN_DATA_FILES` 仍可指到别处（测试用）。第 3 节的 vatSys 数据目录现在只作参考来源。
- **默认没有模拟航班**：`Traffic.SimulationEnabled`，环境变量 `CAN_SIMULATED_TRAFFIC=1` 打开；TrafficCheck 自己打开。
- **标牌 / 进程单的点击照 vatSys**（`Views/TagMenus.cs`，旧的 TrackMenu 已删）：呼号 → AircraftContextMenu（飞行计划、CPDLC、SELCAL、移交、接受）；移交 → `HandoffWindow`（扇区按钮、无、其他、分页）；CFL → CFLMenu 列表（VISUAL、BLK、快速高度）；PRL → LevelMenu（同 vatSys，只对未关联航迹的计划）；绕飞 → DiversionMenu；SAR → TimeMenu；跑道 → 跑道菜单；操作信息（自由文本）→ 就地输入框，空时不画占位符（用户要求），呼号菜单有“自由文本…”，布局里没有这一项的标牌（地面、缩略）有内容时加一行，没有权限时说明原因。小键盘 + 打开移交窗口，回车 = MMI.AcceptJurisdiction（接管 / 接受 / 撤回）。状态转换仍走 Traffic（EuroScope 阶段）；vatSys 菜单里没有“拒绝”，标牌上不再提供。单个 CFL 存在 `CFLUpper`（同 vatSys）。呼号菜单的“直飞”（2026-12-22，用户要求）：已通报 / 管辖且有权限、在空中时列出前方航路点（含进场程序的点），选中后航路改成“已飞部分 + 当前位置 DCT 该点 + 后面的部分”，走 `FDP2.ModifyRoute` 同步 FSD（`RouteParser.DirectOptions`）；离场程序没飞完就直飞时去掉程序只留跑道。改航 / 激活 / 起飞 / 结束 依赖未移植的 FDP2，暂未放入。
- **顶部席位 / 频率照 vatSys**：席位显示未连线时是席位名、连线后是登录呼号（用户 2026-12-06 要求），连线时反色（`Vm.Online`）；频率固定显示本席主频率（`Network.StationFrequency`：连线按登录呼号，未连线按席位），不随发射选择变化，查不到就是 199.998，不拿别的频率代替（用户 2026-12-22 要求）。**上线不自动开收发**（用户要求）：`Network.FindStation` 把台站频率放进 VSCS 但不点发射，登录频率也是 199.998。
- 第二 ASD / 地面窗口有自己的席位、地图菜单（`Views/Windows/RadarWindowMenus.cs`，同 vatSys ASDWindow / ASMGCSWindow，标题 “ASD: / Ground: 名称”）。
- **按键**：`src/RadarClient/KeyCommands.cs`，名称和默认值同 vatSys Properties.Keys / InputMaps，用户修改存 `keys.json`；AsdView 按它分派。主窗口 / 第二 ASD / 地面窗口用 `AsdView.AttachWindowKeys` 把窗口里没人处理的按键交给雷达（焦点在输入框、菜单时除外），不必先点雷达；雷达和键盘设置窗口关闭输入法，中文输入法下的 ImeProcessed 用 `KeyBinding.EffectiveKey` 按物理键位还原。按键设置窗口（设置 → 按键，类名仍是 KeyboardSettingsWindow）：左键点按钮后按键盘键或鼠标键录入（可带修饰键，单独 Shift / Ctrl 松开时录入；语音按键还可用单独 Alt / Win；不带修饰键的鼠标左、右键不可用），未录入时中键清除，鼠标命令只在雷达上按下时生效（`AsdView.RunCommand`）且优先于雷达原有鼠标操作，摇杆未做，冲突报错，恢复默认要确认（GenericConfirmationWindow 已实现）。PTT1–4 接语音（见“语音与内话”），鼠标键的 PTT 在 Windows 上由 `PttInput` 轮询，不在前台也有效；MicMuteToggle / PushToMute 只保存。
- 已接功能的小窗口：FlightPlanWindow（呼号回车载入，本地没有时 `$CQ…:SERVER:FP` 查询；STS、接受 / 移交；修改 / 新建以完整 `$AM` 发服务器，确认后才改本地，`FDP2.SubmitFlightPlanAsync`；系统键改 SSR / 操作信息 / PRL / CFL / 跑道；激活、起飞、关联、取消未做）、ProfileSelectWindow、GenericConfirmationWindow、KeyboardSettingsWindow。其余仍只有界面（`grep -l 只有界面 Views/Windows/*.cs`）。
- **不用 VATPRCPlugin**（用户要求；其许可禁止反编译和衍生作品，不要反编译或照抄它）。公制高度层由自写的 CAN 插件提供：`plugins/CANPlugin`（ICanPlugin，只适配 CAN 客户端，不兼容原版 vatSys；界面用客户端样式）。它通过 `vatsys.Plugin.Plugins.RegisterHost` 提供 `LABEL_ITEM_CFL/RFL/MCL/GS_METRIC`，标牌 / 进程单公制 CFL 左键打开 S / FT 双制式菜单（位置取 `Views/LabelClick`）。客户端编译后由 `RadarClient.csproj` 的 `BuildCanPlugins` 编译并放到输出 / 发布目录的 `CanPlugins/CANPlugin`。用户要求只做基础功能。
- **CI / 发布**：`.github/workflows/build.yml`。main 推送或 PR：Windows 编译 + win-x64 单文件发布、Linux 编译检查；main 推送通过后自动发布预发布 `v<VersionPrefix>-beta.<运行编号>`（`Directory.Build.props` 的 VersionPrefix，目前 0.1.0）；推 `v*` 标签发布正式版。压缩包顶层文件夹为 `can-radar`，内含空的 `Files/Profiles`、`Files/NavData`（用户放配置包和导航数据；用 ZipFile 打包，Compress-Archive 会丢空文件夹）。`publish/`、`out/`、`dist/` 不进 git。仓库 github.com/JianyueLab-Org/can-controller-client（公开）。Windows 发布前从 can-audio main 打包语音引擎到 `Voice/`。
- 连接窗口服务器只显示名称（CAN、CAN备用、Sweatbox 208.68.182.70）。子窗口标题栏整条可拖动。程序与窗口图标是 ceruleanavi.net 标志（`Assets/logo.png`、`logo.ico`）。
- 插件兼容新增：SharpDX.Direct2D1（VATPRC、RDF 构造时引用）、System.Speech（ATISPlugin）、`Profile.shortName` 私有字段（CPDLCPlugin 反射读）、`Network.Me` 未连线时非空（ATOP、PACOTS）、`MET.Instance` / `RestrictedAreas.Instance` 有实例（ATISPlugin）、允许 BinaryFormatter 读插件自带资源（OzStrips 窗口）。13 个配置包逐个加载核对过：插件全部能构造；剩下的是用 Harmony 补丁 vatSys 内部类型（ASDControlDX 等，VATPRC / RDF / LiveArea）的功能，属结构性限制。

- 用户最后确认：**接管 / 移交的动作和状态转换按 EuroScope，飞机标牌的外观与操作按 vatSys**。当前配置包的标签、航迹符号和进程单样式分别取自 Labels.xml、Tracks.xml 和 Strips.xml。主 ASD、第二 ASD 与地面显示复用 AsdView。
- 未连线时 Traffic 驱动本地模拟航班。连接页配置 CAN 主备服务器（端口 6809），可取消、断开及调整在线可见范围和管制员信息。FSD 处理席位位置、文字、飞行计划和航迹。语音和内话经 can-audio 引擎（见上“语音与内话”）。离线移交由模拟对席应答，在线协调等待 can-fsd 处理。
- vatSys 插件在 CAN 私有缓存中加载，已知会抢端口或修改原版共享状态的插件会跳过。请在「信息 → 插件」核对实际来源和原因。不要在 vatSys 数据目录创建或删除插件转换副本。
- CAN 插件安装在程序旁的 CanPlugins，支持独立 Python 进程和进程内 .NET 插件，接口说明见 src/RadarClient/CanPlugins/README.md 与 docs/CAN_PYTHON_UI_API.md。
- 联调与回归入口在 tools/FsdCheck、TrafficCheck、LegacyPluginCheck、PythonPluginCheck、PluginUiCheck。可用 CAN_CLIENT_DATA 和 CAN_DATA_FILES 指定隔离的设置目录和 vatSys 数据来源。

---

## 1. 项目是什么

CAN（中文模拟飞行连飞网络）的**雷达管制员客户端**，Avalonia 12.1 + .NET 10，64 位。

- **外观**照 [JianyueLab-Org/can-client-ui](https://github.com/JianyueLab-Org/can-client-ui)：深色、扁平、紧凑、无系统标题栏；主题文件（`Styles/Theme/*`、`TitleBar`）是从它复制的，改通用外观时以它为准。
- **布局与逻辑**照 vatSys：顶部一条菜单栏 + 全屏雷达（ASD），子窗口仿 vatSys 各窗口。
- **雷达地图显示**按 vatSys 源码逻辑移植（投影、地图、颜色、扇区都读 vatSys 配置包）。
- **vatSys 插件**通过同名兼容层加载（Windows 版本）。
- 标牌、航迹符号和进程单按 **vatSys**，接管、移交按 **EuroScope**。

git 仓库，远端 origin = JianyueLab-Org/can-controller-client（私有），分支 main。

## 2. 构建、运行、发布

```bash
dotnet build                                  # CanRadar.slnx，应 0 警告 0 错误（Windows 上同时编 net10.0 与 net10.0-windows 的类库）
dotnet run --project src/RadarClient          # Windows 上自动用 net10.0-windows
dotnet build src/RadarClient -r linux-x64     # 检查 Linux 目标能编译（不加载 vatSys 插件）
dotnet build src/RadarClient -r osx-arm64     # 检查 macOS（Apple 芯片）目标能编译
dotnet publish src/RadarClient -c Release -r win-x64 --self-contained \
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none -o publish/win-x64
```

- 目标框架由 `Directory.Build.props` 决定：`AppTargetFramework` = Windows（无 `-r` 时看本机，或 `-r win-*`）用 `net10.0-windows`，否则 `net10.0`；
  被引用的类库（`vatSys`、`System.Web.Extensions`）拿不到 `-r`，所以在 Windows 主机上多目标 `net10.0;net10.0-windows`。
- 发布产物：主目录里 `RadarClient.exe` + `Plugins\` + `wav\`（仿 vatSys 程序目录结构，见 4.6）。
- `publish/win-x64` 是 2026-12-03 的版本（数据在程序目录 Files，已用 import 脚本复制；自包含发布含 WPF 程序集，CPDLCPlugin 需要）。用户可能正从这个目录运行程序，发布前先确认没有占用，不要结束用户的进程；发布后删掉多出来的 `*.pdb`。

## 3. 本机参考资料（全部只读，绝对不要修改）

| 路径 | 内容 |
|---|---|
| `G:\vatSys\source-code\vatSys\vatsys\` | vatSys 反编译源码（ILSpy，可编译）。移植时以它为准 |
| `G:\vatSys\source-code\VATSYSControls\` | vatSys 控件库源码（已复制进 `src/LegacyControls`） |
| `G:\vatSys\source-code\RossCarlson.Vatsim.Network\` | vatSys 用的 FSD 网络库源码（尚未接入，见第 9 节） |
| `G:\vatSys\vatSys\` | vatSys 安装目录：`bin\`（exe、依赖 DLL、`bin\Plugins`）、`wav\`（提示音） |
| `%USERPROFILE%\Documents\vatSys Files\` | vatSys 数据：`Profiles\<配置包>\`（Maps、Airspace.xml、Positions.xml、Sectors.xml、Volumes.xml、Colours.xml、Strips.xml、Plugins…）、`NavData\` |
| `C:\ProgramData\Sawbe.com\vatSys\` | `DefaultColours.xml`、`DefaultStrips.xml`、`DefaultTracks.xml` 等 |
| `G:\vatSys\drag-and-zoom-main\` | vatSys 插件 Drag and Zoom 源码，雷达鼠标操作照它（平移键 = 右键） |
| `G:\EuroScope\source-code\` | EuroScope 3.2.9 逆向工程（多为 Ghidra/REA 伪代码），航迹/TAG/移交逻辑来源。入口文档 `docs/ES_RECONSTRUCTION_HANDOFF.md`、`docs/ES_UI_AND_OPERATIONS.md`、`docs/RADAR_FEATURE_STATUS.md`，函数在 `decompiled/EuroScope/functions/0x地址.c`，可用 `index.html` 搜索 |

用户说过 vatSys 的代码“可以直接用相同代码”。

## 4. 架构

### 4.1 项目

| 项目 | 作用 |
|---|---|
| `src/RadarClient` | 主程序（Avalonia）。`Views/AsdView.cs` 雷达显示，`Views/VscsView.cs` VSCS 面板，`Views/MainWindow*` 菜单栏 + 雷达，`Views/Windows/*` 仿 vatSys 子窗口，`Views/PluginMenus.cs` 插件菜单桥接 |
| `src/RadarCore` | **vatSys 兼容层**，程序集名 `vatSys`、命名空间 `vatsys`、版本 9.0.0.0（高于任何 vatSys，插件引用都能绑定）。既是主程序的数据层，也是插件看到的“vatSys.exe” |
| `src/LegacyControls` | vatSys 控件库原样复制（仅 Windows），有插件引用它 |
| `src/System.Web.Extensions` | .NET Framework `JavaScriptSerializer` 的替代实现（Newtonsoft.Json），插件用它读写 JSON |
| `tools/StubGen` | 按插件实际引用生成兼容层缺失成员 / 检查引用是否都能解析（见 6.2） |
| `tools/gen.py` + `tools/extract.py` | 从 vatSys 各窗口 `InitializeComponent` 生成 `Views/Windows/*.axaml`（见 6.1） |
| `tools/snap-windows.ps1` | 截取进程所有顶层窗口，用于验证界面 |

### 4.2 vatSys 兼容层（`src/RadarCore`）

形状与 vatSys 原 API 相同（**全局静态**）：`Airspace2`、`DisplayMaps.Maps`、`SectorsVolumes`、`LogicalPositions.Positions`、`Colours.GetColour`、`MMI`、`Errors`、`Profile`、`Helpers`、`Conversions`、`Coordinate`。

- **真实实现（手写，按 vatSys 源码移植）**：`Coordinate`、`Conversions`、`Airspace2`（NavData + Airspace.xml，不含 SID/STAR）、`Colours`（含 `GetColourDX`）、`DisplayMaps`（地图 XML 全部元素、动态填充）、`SectorsVolumes`、`LogicalPositions`、`Errors`、`Helpers`/`Profile`（加载顺序同 vatSys）、`MMI` 的席位/管辖扇区/动态填充/重绘/插件菜单/字体部分、`Plugin/*`（接口、自定义项、加载器）、`WinForms.cs`（BaseForm、GenericButton、TextField、TextLabel、ComboField）。
- **`Seeds.cs`**：手写代码要引用、但功能未实现的类型的空声明（`FDP2.FDR`、`RDP.RadarTrack`、`Track`、`BorderFlags`）。航班 / 航迹逻辑以后从这里长出来。
- **`Generated.cs`**：StubGen 生成的空实现（约 400 个成员：FDP2、RDP、Network、Audio、AFV、ATIS、MET、VSCS…）。**不要手改**；要实现某成员，就写进手写文件（类型都是 `partial`），删掉 Generated.cs 重新生成（见 6.2）。整个文件包在 `#if WINDOWS` 里。
- **宿主接口**（主程序设置）：`MMI.HostInvoke`（GUI 线程执行）、`MMI.HostRedrawRequested`、`MMI.HostPluginMenuItemsChanged`。
- 一次运行只加载一个配置包（`Profile.Load` 只能调一次）；**切换配置包会重启程序**，与 vatSys 的 Change Profile 一致（`MainWindowViewModel.SelectProfileAsync`）。上次配置包记在 `%AppData%\CanRadarClient\last-profile.txt`。

### 4.3 雷达显示（`Views/AsdView.cs`）

移植自 vatSys `ASDControlDX` 的地图部分：立体投影、`SetZoom`/`CalculateZoom`/`CalculateRange`、`PaintMap`（填充 / 5 种线型 / 跑道延长线刻度 / 14 种符号 / 标注避让）、比例尺、动态填充；`IsGround` 时按地面显示规则（Ground 类地图、地面背景色、范围 0.1~30）。颜色全部来自配置包，**不用界面主题色**。

操作（用户要求，按 Drag and Zoom 平移键 = 右键的设置）：右键拖动平移并停在松开处；右键单击照常（原生框选缩放已禁用并删除）；滚轮 范围 ×0.8 / ×1.25；中键拖动 = vatSys 原生临时平移（松开回原处，期间 Ins 保留）；键盘同 vatSys（方向键、PgUp 偏心、PgDn/End 范围、Home 默认、Ins/Del/Shift+Del 存储恢复）。

比例尺（左上角十字，vatSys Scale_Marker）：右键单击（未拖动）或中键点它拿起 → 跟随鼠标（动态工具色 + 外框，限制在画面内）→ 再按右键放下、中键取消。逻辑照 vatSys `ASDControlDX` 的 `scaleMoving`；与右键平移的配合照 Drag and Zoom（交互功能进行中，右键直接交给它完成，不触发平移）。位置尚未保存（vatSys 存在 `Settings.ScaleMarkerPosition`）。

### 4.4 子窗口（`Views/Windows`）

36 个窗口由 `tools/gen.py` 从 vatSys 源码生成：尺寸、控件位置与原窗口一致，文字中文。只有界面，绝大多数没有功能。已接功能：`AboutWindow`、`SectorsWindow`（与 vatSys SectorsWindow 逻辑一致）、`ErrorWindow`（列出 `Errors.Current`）、`ASDWindow`（第二 ASD，真实地图）、`ASMGCSWindow`（地面显示）、`VSCSWindow`（见 4.7）。需要宿主的窗口实现 `IHostWindow.Load(MainWindow)`。窗口每种只开一个（`MainWindow.OpenWindow`）。菜单项的 `Tag` 是窗口类名。

### 4.5 插件加载（`src/RadarCore/Plugin/Plugins.cs`）

流程同 vatSys：扫描 `配置包\Plugins` 与 `主目录\Plugins`（含子目录）的 `*.dll` → 加载 → MEF 找 `vatsys.Plugin.IPlugin`。在 GUI 线程调用（插件构造函数会建 WinForms 控件），由 `MainWindow.LoadPlugins` 在配置包加载完后调用。与 vatSys 的不同：

1. **x86 插件**：LegacyPluginStore 在 CAN 私有目录镜像相邻资源和依赖，只对私有纯 IL 副本处理“仅 32 位”标记。导入范围含当前配置包、程序旁 Plugins 及 Windows 注册的 vatSys 安装。便携安装可用 CAN_LEGACY_INSTALL 指定。
2. **依赖**从插件目录解析（同样做 x86 转换）；Newtonsoft.Json、SharpDX.Mathematics 由主程序 / 兼容层自带。
3. **每个 DLL 单独组合**，一个插件构造失败不影响其他（vatSys 会全部丢失）。
4. 加载失败、插件异常都进 `Errors`；界面线程与 WinForms 的未处理异常也被接住记入，不让程序退出。

插件菜单（`Views/PluginMenus.cs`）：主窗口、第二 ASD 和地面窗口均将 WinForms ToolStripItem 转成对应分类的 Avalonia 菜单项。支持点击、动态子菜单、勾选和显示状态同步；窗口关闭时释放订阅。

本机 14 个配置包及两个全局目录的插件元数据已核对。程序自带原版 RossCarlson.Vatsim.Network 2.4.1.0。已知固定端口或改写原版目录的插件在构造前跳过，运行时可在「信息 → 插件」查看逐项结果。需要 Harmony 补丁或未移植的 vatSys 子系统时仍可能缺功能。

### 4.6 主目录结构

`Helpers.GetProgramFolder()` = exe 所在目录（vatSys 是 bin 的上一级）。`Plugins\`（vatSys `bin\Plugins`）、`wav\`（vatSys `程序目录\wav`，README 列了 vatSys 用的提示音文件名；声音尚未实现，文件没有复制）。csproj 把这两个目录复制到输出 / 发布目录且不打进单文件。

### 4.7 VSCS（`Views/VscsView.cs`、`Views/Windows/VSCSWindow.axaml.cs`、`src/RadarCore/VSCS.cs`）

- **逻辑**移植自 vatSys `VSCSControlDX`（原为 Direct2D 自绘）与 `VSCSWindow`：频率按钮（按列排，超出高度换列）→ 菜单列（设置 / 协调 / 文字 / 合并）→ 页面（设置、协调热线冷线、监听、直接文字、频率配置、加 / 改 / 删频率）；按钮 80×60、间距 3；按下显示下凹、松开执行、只响应左键；线路呼入呼出 500 ms 闪烁；页面横向滚动（底部滚动条，滚轮步长 40；面板下方 28 像素始终留给滚动条）；“设备”打开音频设置窗口；窗口可调大小，最小 610×318。
- **外观**按用户要求用 can-client-ui 主题（扁平圆角、主题令牌 `Brush.Tx`/`Brush.Rx`/`Brush.Line.*`/`Brush.Warning`/`Brush.Accent.Subtle`），**不用** vatSys 配置包的 VSCS 灰色凸起按钮配色。
- **数据**：兼容层手写了 `VSCSFrequency`、`VSCSLine`、`VSCSLineStates/Types`、`Audio` 的 VSCS 状态（频率 / 线路列表、扬声器、静音、合并、发射，及事件、`Call/Answer/HangUp/LoadFrequency/RemoveFrequency`），插件看到的也是它们。
- **不连接任何服务器**（用户要求）：`AFV.IsConnected`、`Mumble`、`Network.ValidATC/IsRealATC` 都是未连接，所以频率、线路为空，“添加频率 / 监听 ATIS / 合并 / 发射 / 发送文字”不可用，与 vatSys 未连线时一致。接入语音 / 网络后在 `VSCS.cs` 里填数据并改这些状态即可。

### 4.8 错误

`vatsys.Errors`（同源同内容只记一次）。加载完有错误时自动打开错误窗口（同 vatSys）。同时写 `%AppData%\CanRadarClient\error_log.txt`（每次启动重写，含异常链），排查插件问题先看它。

## 5. 用户已确认的要求（不要回退）

- 外观照 can-client-ui（深色、扁平、紧凑、无系统标题栏、字号 12 / 控件高 26、不用 Fluent / Material / 渐变）；布局照 vatSys。
- **雷达地图、颜色、投影等显示逻辑按 vatSys 源码**，可以直接用 vatSys 的代码；雷达用配置包颜色（vatSys 灰背景），不套界面主题。
- **64 位**：Windows / Linux 为 x64，macOS 为 ARM64（Apple 芯片，用户 2026-12-06 确认只有 Mac 需要 ARM）。PlatformTarget 由 `Directory.Build.props` 的 `AppPlatformTarget` 按 `-r` 决定（`*-arm64` 为 ARM64），类库为 AnyCPU。
- 雷达鼠标操作按 **Drag and Zoom 插件、右键拖动**的默认设置（4.3）。
- 插件、提示音默认放在主目录，结构类似 vatSys 原版（4.6）。
- **兼容 vatSys 插件**（用户选择做兼容层，接受仅 Windows 支持）。
- **接管和移交按 EuroScope 的动作与阶段**。**标牌使用 vatSys 的样式和操作，进程单按 vatSys**。离线使用本地模拟航班，联机使用 CAN FSD 会话，移交结果同步到标牌与进程单。
- 切换配置包重启程序（同 vatSys）。
- **语音面板二选一**（2026-12-21 用户要求）：语音开关（简易，仅频率）或 Landline（原 VSCS，高级，频率 + 内话，仿 FAA TRACON 语音交换触摸屏，中文）。语音与内话经 can-audio 引擎连接 CAN 语音服务器。

## 6. 工具与验证

### 6.1 重新生成子窗口界面

```bash
python tools/gen.py      # 读 G:\vatSys\source-code\vatSys\vatsys\*Window.cs，写 src/RadarClient/Views/Windows/*.axaml
```

只覆盖 `.axaml`；`.axaml.cs` 已存在则不覆盖（手写逻辑安全）。翻译表在 `gen.py` 的 `T`，未翻译的字符串会打印出来。生成的控件带 vatSys 原字段名（`Name="pluginsLabel"` 等），代码里直接用。

### 6.2 StubGen（兼容层缺失成员）

```bash
# 检查：所有插件引用的 vatSys 成员是否都能解析（退出码 0 = 全部可解析）
cd tools/StubGen
dotnet run -- ../../src/RadarCore/bin/Debug/net10.0-windows/vatSys.dll - G:/vatSys/source-code/vatSys/vatsys "<插件目录>" G:/vatSys/vatSys/bin/Plugins
# 重新生成：先删 src/RadarCore/Generated.cs，编译 vatSys，再把 "-" 换成 ../../src/RadarCore/Generated.cs，然后再编译
```

插件目录例：`%USERPROFILE%\Documents\vatSys Files\Profiles\ZBPE FIR Beijing\Plugins`。签名依赖外部程序集（目前只剩 `Network.Facility` / `NetworkATC.Facility`，类型在 RossCarlson.Vatsim.Network）的成员会被跳过并列出。新插件引用了新成员时重新跑一遍。

### 6.3 界面验证

没有自动化测试。改界面后编译到**单独目录**运行再截图（用户可能正在运行自己的实例，不要关它）：

```powershell
dotnet build src\RadarClient -o $env:TEMP\radar-test
$p = Start-Process $env:TEMP\radar-test\RadarClient.exe -PassThru; Start-Sleep 40   # 配置包加载约 10~30 秒
powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools\snap-windows.ps1 -procId $p.Id -dir <输出目录>
```

截图脚本要用 Windows PowerShell 5.1（`powershell.exe`），PowerShell 7 里 `System.Drawing` 的 Add-Type 会失败。要自动打开某些窗口，可以临时在 `MainWindow.OnVmPropertyChanged` 末尾按环境变量调用 `OpenWindow(名字)`，测完删掉。

## 7. 踩过的坑

- **Bash 工具里的 heredoc / 内联 Python 会吞反斜杠**（`\v` 变成控制字符，曾把 `..\vatSys\vatSys.csproj` 写坏），含 `'`、`$` 的长 heredoc 还会报 “unexpected EOF”。路径用正斜杠；复杂脚本先用 Write 工具写成文件再运行。
- MainWindow 里 `Position` 与 `Window.Position` 冲突：用 `using VPosition = vatsys.LogicalPositions.Position;`。
- `System.Drawing.Color`（兼容层）与 `Avalonia.Media.Color`（界面）同名，AsdView 里用 `C(Colours.Identities.X)` / `ToAvalonia` 转。
- 兼容层的手写类型都要是 `partial`（StubGen 往里补成员）；WinForms 自定义属性会触发 WFO1000，已在 csproj 关掉。
- 插件的 `ToolStripMenuItem` 子菜单常在 `DropDownOpening` 里动态填充，必须先触发再读 `DropDownItems`。
- Avalonia 的 `Panel.Render` 是密封的：要在面板上自绘，放一个最底层的子控件来画（见 `VscsView.Surface`）。
- **在 `Render` 里调用 `InvalidateArrange` / `InvalidateMeasure` 会让程序直接退出**（不进未处理异常处理），要 `Dispatcher.UIThread.Post` 出去。
- 没有 `Background` 的 Panel 收不到鼠标事件，自绘面板要设 `Brushes.Transparent`。
- **同时运行两个实例会崩溃**：RemoteVSCS 插件启动时监听固定端口（7673/7674 等），第二个实例里的同一插件绑定失败，在线程池 `async void` 里抛出，进程直接终止（无法捕获）。vatSys 与本程序同时开、且都装了这个插件时，后开的那个同样会崩（已观察到 vatSys.exe 因此退出）。测试时要么先关掉用户的实例（不要擅自关），要么临时跳过插件加载。
- 测试打开子窗口时配置包加载要 30~40 秒，截图前等够时间，否则窗口还没打开。
- MEF 组合时任一插件构造函数抛异常，`ComposeParts` 整体失败 → 已改为逐 DLL 组合。
- `CompositionException` 的真正原因在 `RootCauses` 的最内层 InnerException。
- vatSys 地图解析失败的点会被当成 (0,0) 照样连线；本移植改为跳过并记错误（有意的差异）。
- 北京配置包加载后有大量 “无效航路段”（`ALL_RTES_PTS.xml` 的 `点.航路.点` 写法）错误，尚未确认 vatSys 是否也报（见 9）。
- can-client-ui 仓库 CLAUDE.md 里记的 Avalonia 12 坑同样适用（`PlaceholderText` 不是 `Watermark`、一个 Style 选择器里不能混类型设 FontFamily、跨 ResourceInclude 的 StaticResource 不可靠、按钮 / 标签文字里的下划线会被当成快捷键等）。

---

## 8. 早期实施方案及源码索引（标牌方案已更新，当前要求见第 5 节）

**目标**：在 vatSys 标牌上执行接管、移交或修改高度时，进程单同步更新。下面保留早期调研的函数地址，以便继续核对 EuroScope 的协调逻辑。

建议顺序：

1. **本地模拟航班**（数据源，以后可换成网络）
   - 放在兼容层，填 `Seeds.cs` 里的 `FDP2.FDR`（飞行计划：呼号、机型、起降、航路、RFL/CFL、应答机…）、`RDP.RadarTrack`（位置、高度、地速、航向、历史点）、`Track`（关联二者，带显示状态）。字段名和含义对照 vatSys 源码 `FDP2.cs`、`RDP.cs`、`Track.cs`，让插件看到的也是真数据。
   - 航班沿配置包航路（`Airspace2.GetAirway`）或航路点飞，按性能爬升 / 下降 / 加减速；周期更新（vatSys 雷达约 1~5 秒），更新时调用 `Plugins.OnRadarTrackUpdate` / `OnUpdateFDR`。
   - 生成位置：当前席位的显示范围内若干架，起降机场取配置包机场。
2. **航迹与标牌（EuroScope 逻辑）**
   - 在 `G:\EuroScope\source-code` 里追：TAG 描述 `0x5c1040`（字段：Callsign、Altitude、Handoff target ID、Tracking controller ID、Scratch pad、Assigned speed/rate/heading…）、TAG 编辑器 `0x5c7800`（字段左右键功能）、移交 / 接管菜单 `0x4d36c0`（assume/refuse/transfer/manual transfer/release）、`0x475c00`（拒绝条件——**按用户要求不实现归属判定，只取显示部分**）、弹出列表 `0x4cb690`/`0x4c8fb0`/`0x4ca0e0`。RTTI 线索：`CTagScreenElement`、`CScreenElement`、`CEsPopupList`。
   - 它的文档明确说 TAG 逻辑**尚未重建**，需要从伪代码恢复：目标符号、历史点、leader、TAG 行列与字段、折叠 / 展开、拖动、各状态（未关联 / 已关联 / 本席 / 待移交 / 选中）的颜色。
   - 绘制接进 `AsdView`（地图之后画航迹层），颜色若 ES 与 vatSys 冲突先问用户。
   - 标牌点击 / 右键 → 弹出菜单（按 ES 的弹出列表行为）→ 改 Track 的显示状态（如“移交中”闪烁、接收后变色）。
3. **进程单（vatSys 逻辑）**
   - 对照 vatSys `Strip.cs`、`StripLayout*.cs`、`StripPanelDX.cs`、`StripWindow.cs`、`StripState.cs`、`StripColours.cs`、`StripItem*.cs`；布局读配置包 `Strips.xml`（缺省 `C:\ProgramData\Sawbe.com\vatSys\DefaultStrips.xml`）。
   - 实现到现有 `Views/Windows/StripWindow`（当前只是占位区）与 `StripSetupWindow`；按状态（预激活 / 已通报 / 管辖 / 移交入 / 移交出 / 后管辖）分区。
   - 动作（接收、移交、改 CFL 等）只改 Track/Strip 的状态，让进程单在分区间移动、颜色变化，同步标牌。
4. 第二 ASD / 地面窗口复用航迹层；插件的 `ILabelPlugin` / `IStripPlugin`（自定义标牌 / 进程单项、航迹颜色）接进绘制（`Plugins.GetCustomLabelItem` 等已就绪）。

---

## 9. 未完成清单

### 9.1 vatSys 功能对照（逐项核对 2026-12-02）

来源：vatSys `MainForm.cs`（菜单处理函数）、`Properties/Keys.cs`（按键绑定）、`Properties/Settings.cs`（用户设置）、`MMI.cs`（全局显示开关）、`ASDControlDX.cs`（Paint* 与 Clickspot）。状态：✅ 已实现 / 🟡 部分 / ⬜ 未做（菜单项或窗口只有界面）。

**顶部菜单栏**

| 功能 | vatSys 位置 | 状态 |
|---|---|---|
| UTC 时钟 | `clockToolStripMenuItem` | ✅ 显示；⬜ 点击（vatSys 是计时器 / 时间菜单 `TimeMenu`） |
| 席位显示 | `positionToolStripDisplay` | ✅ |
| 主频率 | `freqToolStripMenuItem` | 🟡 固定 199.998，未接网络 / VSCS |
| 范围输入框 | `rangeTextField_OnReturn` | ✅ |
| 状态文字（OFC/CEN/STO/RST/DEF） | `StatusLabelText` | ✅ |
| 无系统标题栏、拖动、最小化 / 最大化 / 关闭 | — | ✅（vatSys 用系统标题栏，这是用户要求的外观） |

**设置菜单**

| 功能 | vatSys 位置 | 状态 |
|---|---|---|
| 连接… | `connectToolStripMenuItem_Click` → ConnectWindow | ⬜ 界面有，无网络 |
| 席位（分组子菜单） | `positionItem_Click` → `SetPosition` | ✅ 切换显示、地图、管辖扇区、动态填充；⬜ 打开席位的 ATIS 窗口 / 进场列表、进程单窗口布局、过渡高度、手动可见中心 |
| 扇区… | SectorsWindow | ✅ |
| 限制区… | RestrictedAreaWindow | ⬜（RestrictedAreas.xml 未读，`UpdateDynamicRMaps` 目前清空） |
| 可见中心：自动 / 手动… / 显示 | `automatic/manual/showVisCenters` | ⬜（依赖网络；`PaintVisRange` 未做） |
| 显示… | DisplaySettingsWindow | ⬜ 亮度、字号、引线长度、比例尺 / 罗盘 / ATC 列表开关都未接 |
| 音频… / 键盘… | AudioSettingsWindow / KeyboardSettingsWindow | ⬜（按键目前写死为 vatSys 默认值，不能改） |
| 列表 → 隐藏未知航班 | `hideUnknownFlights` | ⬜ |
| 进程单 → 设置… / 恢复隐藏 | StripSetupWindow / `restoreHiddenStrips` | ⬜（见第 8 节） |
| GRIB 高空风：查看 / 全局禁用 | GRIBWindow / `disableGRIB` | ⬜（GRIB.cs 未移植） |
| Navigraph 账号 / 检查更新 | `loginToolStripMenuItem` 等 | 🟡 已实现（设置 → Navigraph），等 Navigraph 客户端 ID；检查更新走 CAN 接口 |
| 切换配置 | `changeProfileToolStripMenuItem_Click` | ✅（子菜单 + 重启）；⬜ ProfileSelectWindow 未接，未下载在线空配置包 |

**窗口菜单**

| 功能 | vatSys 位置 | 状态 |
|---|---|---|
| 进场列表（新建 / 已开列表） | SequenceWindow / `ArrListItem_Click` | ⬜（SequenceLadder 未移植） |
| 进场管理（AMAN） | `aMANToolStripMenuItem_Click` | ⬜ |
| 地面（ASMGCS） | ASMGCSWindow | 🟡 地图显示 ✅；⬜ 地面航迹、窗口内菜单（席位 / 地图 / 工具） |
| 空中（第二 ASD） | ASDWindow | 🟡 地图显示 ✅；⬜ 窗口内菜单、独立操作状态 |
| 通播：编辑器 / 请求 / 已开 ATIS | ATISEditorWindow / ATISWindow / `atisItem_Click` | ⬜ |
| 飞行计划 | FlightPlanWindow | ⬜ |
| 进程单（状态 / 管辖 / 通报 / 预激活 / 移交入 / 移交出 / 信标 1~5） | `stripSetupToolStripMenuItem` 子项 | ⬜（本程序只有一个“进程单”菜单项，子项未做） |
| 浏览器窗口（配置包里的网页） | `browserItem_Click` → BrowserWindow | ⬜ |
| VSCS | VSCSWindow / VSCSControlDX | ✅ 界面与按钮逻辑（can-client-ui 风格）；⬜ 语音 / 内话 / 网络（未连接服务器，频率与线路为空，见 4.7）、按键 Quicktext 打开文字页。入口在 窗口 → 语音（与语音开关、音频设置在一起） |

**地图菜单**

| 功能 | vatSys 位置 | 状态 |
|---|---|---|
| 按文件夹列出地图、勾选显示 | `mapItem_Click` | ✅ |
| 动态填充 | `dynamicInfillToolStripMenuItem_Click` | ✅ |
| 地形高度 | `terrainHeightsToolStripMenuItem_Click`、`PaintTerrainHeights`、DEM.cs | ⬜ |
| 地图菜单点选后不收起 | `MapsDropDown_Closing` | ✅（StaysOpenOnClick） |

**工具菜单**（全部依赖航迹的项目要等第 8 节）

| 功能 | vatSys 位置 | 状态 |
|---|---|---|
| 速度矢量 关 / 1~15 分钟 | `velocityMenuItem_Click`、`MMI.VelocityVectors` | ⬜ |
| 短期航路探测 时间 / 距离 / 默认开 / 复位 | `timeMenuItem_Click` / `distanceMenuItem_Click` / `srpdefault…`、按键 SRP | ⬜ |
| 历史轨迹 关 / 1~9 | `historyMenuItem_Click`、`MMI.HistoryDots` | ⬜ |
| FPASD / 扩展标牌 / 共享标牌 / SSR 呼号 / 禁用过滤 | `fPASD…` / `extended…` / `sharedLabels…` / `showSSR…` / `showFiltered…` | ⬜ |
| 过滤（高度上下限、SSR 码过滤） | `FiltersMenuControl`、`lowerLevelToolStripMenuItem_Click` | ⬜ |
| 抑制列表 | `Inhibited_List_Click` | ⬜ |
| 快速标记 添加 / 删除 | QuickTagWindow、`add/removeToolStripMenuItem_Click` | ⬜ |
| 方位距离线（BRL） | `brlToolStripMenuItem_Click`、`PaintBRLs`、按键 BRL | ⬜ |
| 冲突区域（LATC）/ 最接近点（TOP） | `latc…` / `top…`、`PaintLATCs` / `PaintTOPs`、按键 LATC / TOP | ⬜ |
| 禁用 GRIB 风 | `disableGRIBWindsToolStripMenuItem_Click` | ⬜ |
| SELCAL / 发送“联系我” / 请求休息 | SELCALWindow / `contactMe…` / `requestBreak…` | ⬜（依赖网络） |
| 显示可见中心 | `showVisCenters…` | ⬜ |
| 添加文本区 | `textAreaToolStripMenuItem_Click`、`PaintTextAreas`、按键 TextArea | ⬜ |
| 监督员模式 | `supervisorModeToolStripMenuItem_Click` | ⬜ |

**消息 / 信息菜单**

| 功能 | vatSys 位置 | 状态 |
|---|---|---|
| 系统消息 / 管制员消息（已开私聊列表） / 私聊呼号输入 | `system…` / `controller…` / `AtcItem_Click` / `pmCallsignTextField_OnReturn` | ⬜ |
| 广播… / 请求监督员… / 发送（CPDLC） | BroadcastWindow / RequestHelpWindow / MessageEditorWindow | ⬜ |
| 关于 | AboutWindow | ✅ |
| 查找（呼号 / 航路点，`ShowFoundItem` + `PaintFoundLocation`） | `findTextField`、按键 Find | ⬜ |
| AIS 请求… / AIS 显示 | METWindow / InfoDisplayWindow | ⬜（MET.cs 未移植） |
| DEBUG 菜单 | `dEBUGToolStripMenuItem_Click` → DebugWindow | 🟡 窗口在“窗口 → 其他”里，无内容 |

**雷达画面（ASDControlDX）**

| 功能 | vatSys 位置 | 状态 |
|---|---|---|
| 投影、缩放、范围、平移、旋转、地图绘制 | `ConvertLLToScreen`、`SetZoom`、`PaintMaps` | ✅ |
| 比例尺显示与移动 | `PaintScaleMarker`、`scaleMoving` | ✅；⬜ 位置保存、`MMI.ScaleMarker` 开关 |
| 罗盘 | `PaintCompassRose`、`MMI.CompassRose` | ⬜ |
| 管制员列表（ATC List，可移动） | `PaintATCList`、`atcListMoving` | ⬜（依赖网络） |
| 经纬度点（添加 / 删除全部） | `PaintLatLonPoints`、按键 AddLatLong / DeleteAllLatLong | ⬜ |
| 航迹、标牌、引线、标牌移动、航路显示、改航 | `PaintASDTracks` / `PaintASDLabel` / `PaintRoutes`、按键 Route / Reroute / HideRoutes / QuickLook | ⬜（第 8 节） |
| 标牌各可点区域（Clickspot：ACID 菜单、CFL、PRL、跑道、SID/STAR、CPDLC、SAR…） | `MMI.ClickspotTypes`、`ASD_MouseDown` | ⬜ |
| 接收 / 移交 / 抑制 / UPR 按键 | 按键 Accept / Handoff / Inhibit / UPR | ⬜ |
| 快速文本、GRIB 按键 | 按键 Quicktext / Grib | ⬜ |
| 鼠标指针形状（vatSys 自带 main / interactive 光标） | `Resources.main` / `interactive` | 🟡 用系统十字光标代替 |
| 闪烁（移交、告警） | `FlashShareTimer` 600 ms | ⬜ |

**其他子系统（vatSys 源码里有、尚未移植）**

告警（`Alerts`、`CAParams` 冲突告警、`CLAMParams`、`DAIWParams`、`MSAWParams`、`RAMParams`、`MPRParams`）、`CPDLC`、`DEM` 地形、`DefaultJurisdiction`、`FDP2` 飞行数据、`GRIB`、`Labels.xml` 标牌定义、`MET`、`Network`/`NetworkATC`/`NetworkPilot`、`Performance` 性能、`QuickTag`、`RDP` 雷达数据（含 `Radars.xml`）、`RestrictedAreas`、`SquawkAssignment`/`SSRAssignment.xml`、`Strip*`/`Strips.xml`、`TimeOfPassing`/`LATC`/`BRL`、`ATIS`/`AFV`/`Audio`/`VSCS`/`Mumble`。

**设置持久化**：vatSys `Settings`（席位、呼号 / 姓名 / ID / 密码、亮度 7 项、字号、引线长度、比例尺位置、SRP / 速度矢量 / 历史点、ATC 列表、音量、设备、窗口位置 `BaseFormPlacementsJSON`、`LoadLastDataset` 等）都未保存；本程序只记了上次的配置包。

### 9.2 其他未完成


**雷达显示**
- 航迹、标牌、历史点、速度矢量、短期航路探测、方位距离线、冲突区域、最接近点（工具菜单项目前都是空的）。
- 罗盘（Compass Rose）、可见中心显示、地形高度、ATC 列表、文本区、经纬度点。
- 亮度调节（`DisplaySettingsWindow` 的滑条）未接入 `Colours`。
- 限制区（RestrictedAreas.xml、`DisplayMaps.UpdateDynamicRMaps` 目前清空）。
- `MMI.MainASDCentre` 没有随雷达中心更新。
- 席位选择：vatSys 记住上次席位，现在总是第一个 ASD 席位；未连线时的可见中心、过渡高度等席位字段未使用。
- `LogicalPositions` 的 CFL 节点（`QuickLevel` / `Level`）解析是按猜测写的，未对照 vatSys 源码第 295 行之后核实。
- 北京配置包大量 “无效航路段” 错误，未核实是数据问题、`Airspace2` 航路合并差异还是 vatSys 也报。

**子窗口**：36 个都有界面，功能基本未接（飞行计划、连接、ATIS、通播编辑器、音频 / 键盘 / 显示设置、限制区、进程单、进场列表、VSCS、CPDLC、METAR/AIS、移交、SELCAL…）。`ProfileSelectWindow` 未接（目前用 设置→切换配置 子菜单）。

**网络 / 语音**：VSCS 面板已做，但不连服务器（见 4.7）；没有 FSD 连接（可考虑直接用 `G:\vatSys\source-code\RossCarlson.Vatsim.Network` 源码，这样 VATPRCPlugin 的这个依赖也有了）；没有 AFV / 语音、提示音播放（`wav\` 未放文件）、METAR、GRIB 高空风。

**插件兼容**
- 第二 ASD / 地面窗口（Window = ASD / ASMGCS）的插件菜单项未接。
- Generated.cs 全是空实现；插件功能要等航班 / 网络 / 语音实现后，把对应成员移到手写代码。
- `RossCarlson.Vatsim.Network` 类型的成员（`Facility`）未提供；VATPRCPlugin 不能加载。
- 用 Harmony 修改 vatSys 内部方法的插件（VATPRC、LiveArea、Radar Switcher）相关功能无法工作，属于结构性限制。
- 插件打开的 WinForms 窗口没有专门测过（显示、焦点、关闭、与 Avalonia 窗口层级）。
- **最后一次测试里，用 `RADAR_OPEN_WINDOWS` 打开的关于窗口和自动打开的错误窗口都没有出现**（之前几次正常）。怀疑某个插件（WindowManager / Fullscreen）在操作窗口，未查明。

**其他**
- 单文件发布版里，插件加载失败的异常消息是空的（如 `FileNotFoundException: ` 后面没有内容），调试版正常，原因未查。
- 单文件发布版测试时，截图里出现了已展开的“设置”菜单弹出层，测试并没有点它，怀疑某个插件操作了菜单，未查明。
- Linux / macOS 版本只验证过能编译，没运行过；那两个平台不加载 vatSys 插件。
- 没有设置保存（除上次配置包），vatSys 的 Settings（亮度、字号、按键绑定等）都未持久化。
