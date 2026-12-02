# CAN Python 插件界面接口（API 1）

在 SDK 的 `ready` 或其他事件回调中调用 `app.call("方法", 参数名=值)`。调用返回可被 JSON 表达的值。用 `@app.on("事件")` 注册接收一个参数的回调。安装示例见 `src/RadarClient/PluginExamples/python-sample`。

| 方法 | 参数与结果 |
| --- | --- |
| `ui.tree` | 可选 `id` 指定子树，`depth` 默认 8。返回真实控件的 `id, parent, name, type`。可传 `main`、控件名称或查询结果中的 ID。 |
| `ui.get` | `id`。读取类型、名称、文本、值、实际尺寸、可见性、可用状态和透明度。文本编辑内容仅对本插件创建的文本框开放。连接、私聊等私密窗口不列入控件树。 |
| `ui.set` | `id, properties`。修改下表中的控件属性。插件退出时还原对内置控件的外观覆盖。 |
| `ui.window` | `title`，可选 `width, height`。返回窗口 `id` 和内容容器 `content`。 |
| `ui.open` | `window` 是内置窗口类名，例如 `StripWindow`。与主窗口菜单打开同一实例。 |
| `ui.create` | `parent, type`，可选 `properties, action`。返回 `{id}`。支持 TextBlock、TextBox、Button、CheckBox、Slider、ComboBox、ListBox、StackPanel、Grid、Canvas、Border、ProgressBar。 |
| `ui.menu` | `parent, title`，可选 `action`。父项可取 `ToolsMenu` 等已有菜单或插件菜单句柄。返回 `{id}`。 |
| `ui.remove` | `id`。移除本插件创建的控件或关闭窗口。 |
| `ui.on` | `id, event, action`。可选事件有按钮或菜单的 `click`、列表或下拉框的 `selection`、滑块的 `value`、本插件文本框的 `change`。 |
| `ui.resource` | `key, value`。例如 `key="Brush.Accent", value="#28B6B6"`，修改使用该主题资源的界面。 |
| `radar.view` | `id` 默认主雷达 `Asd`，可选 `range, latitude, longitude` 修改范围和中心。返回当前范围、中心和地面模式。 |
| `radar.layer` | `id, items`，可选 `target`（`all`、`air`、`ground` 或雷达控件 ID）。同一插件再次提交同名图层会整体替换。 |
| `radar.clear` | `id`。清除本插件的一个雷达图层。 |
| `traffic.list` | 返回呼号、航迹、飞行计划、许可高度、状态、移交目标及选中情况。高度单位为英尺，地速单位为节。 |
| `traffic.action` | `callsign, action`。支持 `select, assume, accept, refuse, transfer, cancel, release, cfl, hideStrip`。移交另传 `target`，许可高度另传 `feet`。联机协调动作等待服务器处理，拒绝原因返回给调用方。 |
| `strips.list` / `strips.restore` | 列出有飞行计划的航班、进程单状态、隐藏状态，或恢复被隐藏的进程单。 |
| `connection.status` | 返回 FSD 连接状态与可显示的状态说明。 |

| 控件 | 可写属性 |
| --- | --- |
| 所有控件 | `visible, enabled, opacity, width, height, margin, horizontalAlignment, verticalAlignment, row, column, left, top` |
| 文本与模板控件 | `text, fontSize, foreground, background, padding` 随控件类型适用。文本框内容仅可写本插件创建的文本框。 |
| StackPanel | `orientation, spacing` |
| 本插件的 Grid | `rows, columns`，例如 `"Auto,*"` |
| 复选框和滑块 | `value` |
| 本插件的列表和下拉框 | `items`（字符串数组）、`value`（选中项下标） |

雷达图元的 `type` 可取 `line, circle, rect, text`。使用 `lat, lon` 跟随地图投影，或使用 `x, y` 固定在雷达控件的左上角坐标系中。线段终点使用 `lat2, lon2` 或 `x2, y2`。圆的 `radius`、矩形的 `width, height`、文字的 `size` 以界面逻辑像素计。图元接受 `color, fill, thickness, action`，文字内容使用 `text`。

设置 `action` 的控件触发 `ui.action`，数据包含 `id, kind, action`。命中图元时向所属插件发送 `radar.click`，包含图层 `id`、动作、雷达句柄、点击位置、经纬度和鼠标按钮。`ui.opened` 通知内置窗口打开；`traffic.changed`、`strips.changed` 和 `connection.changed` 可用于更新插件面板。
