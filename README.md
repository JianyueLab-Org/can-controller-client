# CAN 雷达管制客户端

CAN（中文模拟飞行连飞网络）的雷达管制员客户端，用 Avalonia 12.1 和 .NET 10 编写，64 位。

## 功能

- 雷达显示：地图、颜色、扇区和席位读取 vatSys 格式的配置包；主雷达、第二雷达和地面窗口。
- 航迹与标牌：接管、移交、许可高度、航路显示（含进离场程序、ILS 进近、预计过点时间、TC / BOD / TD）、直飞、在雷达上改航、快速标记、速度矢量和历史轨迹。
- 雷达工具：查找、航路探测、拉线、冲突区域、最接近点、文本和经纬度点、罗盘、地形高度、限制区、标牌过滤；亮度和字号可调，显示设置和窗口位置会保存。
- 进程单、飞行计划和放行窗口。
- 连接 CAN 的 FSD 服务器：席位、航迹、飞行计划、标牌数据、频率文字和私聊。
- 可以同时开几个程序：先连线的那个经 localhost 共享 FSD 连接，其余自动加入、数据同步（语音只在先连线的程序里用）。
- 语音：语音开关（仅频率）或 Landline（频率与内话），使用 [can-audio](https://github.com/JianyueLab-Org/can-audio) 的语音引擎。
- 插件：Python 和 .NET 的 CAN 插件；Windows 上还可以加载 vatSys 插件，依赖原版内部方法的功能不可用。
- 界面语言：中文和英文。

未完成的功能见 [docs/TODO.md](docs/TODO.md)。

## 系统

| 系统 | 架构 | 情况 |
| --- | --- | --- |
| Windows | x64 | CI 编译并发布 |
| Linux | x64 | CI 只检查能否编译，不加载 vatSys 插件 |
| macOS | ARM64 | CI 只检查能否编译，不加载 vatSys 插件 |

## 使用

1. 从 Releases 下载 `CanRadar-<版本>-win-x64.zip` 并解压。
2. 把导航数据放进 `Files\NavData`。
3. 运行 `RadarClient.exe`，用 CAN 账号登录。密码只留在本次运行的内存里，重启后要重新输入。
4. 选择配置包。“管理配置包…”可以从服务器安装、更新和卸载，也可以手动把配置包放进 `Files\Profiles`。

界面语言在登录窗口左下角切换，也可以在 设置 → 常规与音频 里选择，立即生效。配置包里的名称、收到的消息、中文放行指令和插件自己的文字不翻译。

### 程序目录

| 目录 | 内容 |
| --- | --- |
| `Files\` | 配置包和导航数据 |
| `Plugins\` | vatSys 插件，含随程序发布的 VCH |
| `CanPlugins\` | CAN 插件，含公制高度层插件 |
| `Aliases\` | 快捷短语，格式同 CRC |
| `Callsigns\` | 航空公司无线电呼号；`Custom.txt` 是自定义内容 |
| `Voice\` | 语音引擎 |
| `wav\` | 提示音。仓库不含音频，可用 `tools/import-crc-sounds.ps1` 从本机安装的 CRC 复制 |

## 从源码运行

需要 .NET 10 SDK。

```bash
dotnet build
dotnet run --project src/RadarClient
```

使用语音前先取得语音引擎（在 Windows 上需要 Python 3.12）：

```powershell
pwsh tools/sync-voice.ps1 -Venv
```

发布 Windows 版：

```bash
dotnet publish src/RadarClient -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none -o publish/win-x64
```

`tools/import-legacy-files.ps1 -Target <程序目录>` 把本机已安装的 vatSys 数据复制到程序目录。

### 环境变量

| 变量 | 作用 |
| --- | --- |
| `CAN_DATA_FILES` | 配置包和导航数据所在目录，代替 `Files` |
| `CAN_CLIENT_DATA` | 设置文件所在目录 |
| `CAN_LEGACY_INSTALL` | 便携安装的 vatSys 目录，用来导入插件 |
| `CAN_AUDIO_DIR` | can-audio 检出目录 |
| `CAN_PYTHON` | 运行语音引擎的 Python |
| `CAN_PLUGIN_PYTHON` | 运行 Python 插件的 Python |
| `CAN_SIMULATED_TRAFFIC=1` | 未连线时生成模拟航班 |
| `CAN_SKIP_LOGIN=1` | 跳过登录窗口，供测试使用 |

## 代码

| 目录 | 内容 |
| --- | --- |
| `src/RadarClient` | 主程序和界面 |
| `src/RadarCore` | 数据、FSD 和 vatSys 插件兼容层，程序集名为 `vatSys` |
| `src/LegacyControls` | vatSys 插件引用的控件库，仅 Windows |
| `src/System.Web.Extensions` | `JavaScriptSerializer` 的替代实现，供插件使用 |
| `plugins/CANPlugin` | 公制高度层插件 |
| `plugins/VCH` | VCH 插件，GPL v3 |
| `tools` | 检查程序和脚本 |

检查程序各自用 `dotnet run --project tools/<名称>` 运行：

| 名称 | 检查内容 |
| --- | --- |
| `TrafficCheck` | 航班、协调、标牌和放行 |
| `FsdCheck` | FSD 连接 |
| `VoiceCheck` | 语音 |
| `LegacyPluginCheck` | vatSys 插件导入和加载 |
| `PythonPluginCheck` | Python 插件 |
| `PluginUiCheck` | 插件界面接口和菜单 |
| `LangCheck` | 界面文字是否都有英文 |

界面文字在代码里写中文，英文在 `src/RadarClient/Lang/en.txt`。

推送到 `main` 后，CI 编译通过就发布测试版 `v<VersionPrefix>-beta.<编号>`；推送 `v*` 标签发布对应版本。

## 文档

- [功能清单](docs/TODO.md)
- [CAN 插件](src/RadarClient/CanPlugins/README.md)
- [Python 插件界面接口](docs/CAN_PYTHON_UI_API.md)
- [VCH 插件](plugins/VCH/README.md)
