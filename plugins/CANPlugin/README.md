# 公制高度层（CAN 插件）

CAN 雷达客户端的 .NET 插件，只用于 CAN 客户端。随客户端编译，安装在程序目录的 `CanPlugins\CANPlugin`，
在「信息 → 插件」里显示为“公制高度层”。删除该目录即停用。

配置包 `Labels.xml` / `Strips.xml` 使用下列项时由本插件显示：

| 项 | 显示 |
|---|---|
| `LABEL_ITEM_CFL_METRIC` | 许可高度，百米三位（8400 米 → `084`）；块高度 `084B092`，目视 `VSA` |
| `LABEL_ITEM_RFL_METRIC` | 申请巡航高度，百米三位 |
| `LABEL_ITEM_MCL_METRIC` | 当前高度，百米三位 |
| `LABEL_ITEM_GS_METRIC` | 地速，十公里 / 小时三位（850 km/h → `085`） |

在标牌或进程单上左键点公制许可高度，打开 S / FT 双制式菜单：

- 顶部按钮切换 **S 公制**（中国公制高度层表，S0840 = 8400 米 = 27600 英尺）和 **FT 英制**（vatSys 高度列表）。
- 单击一项即设许可高度；`VSA` 目视，`NONE` 清除；`VISUAL` 按下为目视条件。
- 高度按英尺保存（与 vatSys 一致），其他管制员看到的是对应的英尺高度。
- 中键或 Esc 关闭。上次用的制式会记住。

## 编译

不单独编译。`dotnet build` / `dotnet publish` 客户端（`src/RadarClient`）时自动编译本项目并复制到输出目录的
`CanPlugins\CANPlugin`（见 `RadarClient.csproj` 的 `BuildCanPlugins`）。
