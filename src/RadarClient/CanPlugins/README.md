# CAN 插件开发

在程序目录的 `CanPlugins` 下为每个插件建立一个文件夹，放入 `plugin.json` 和入口文件。配置包也可以自带插件：放在 `<配置包>\CanPlugins\<插件>\`，载入该配置包后加载，只对这个配置包生效。重启客户端后，在 **信息 → 插件** 查看运行中的 Python、.NET 和 ccc 插件。加载错误会出现在错误窗口。

## 运行 Python 示例

1. 安装 Python 3。需要指定解释器或虚拟环境时，将环境变量 `CAN_PLUGIN_PYTHON` 设为 Python 可执行文件的绝对路径。
2. 将发布目录中的 `PluginExamples/python-sample` 整个复制到 `CanPlugins/python-sample`。
3. 启动客户端，在 **工具 → Python 航班统计** 打开插件窗口。示例只用 Python 标准库和随程序提供的 SDK。

Python 清单示例

```json
{"id":"my-flights","name":"我的航班面板","runtime":"python","apiVersion":1,"entry":"plugin.py"}
```

SDK 通过标准输入输出交换 JSON。每个插件在独立进程中运行，可订阅事件、修改已有控件和主题、创建窗口、绘制雷达图层、查询航班并执行接管和移交。宿主会在插件结束时回收其界面。完整接口和参数见 [Python 界面与雷达 API](CAN_PYTHON_UI_API.md)。插件使用当前用户的系统权限，请仅安装可信代码。

## 深度定制 .NET

以 .NET 10、与宿主一致的 Avalonia 12.1 和 `RadarClient` 程序集为编译引用。Windows 的目标框架是 `net10.0-windows`，跨平台目标是 `net10.0`。可直接通过项目引用连接本仓库的 `src/RadarClient/RadarClient.csproj`。把编好的插件 DLL 和它的私有依赖放入插件目录。

```json
{"id":"my-workstation","name":"我的工作台","runtime":"dotnet","apiVersion":1,"entry":"MyWorkstation.dll","type":"MyWorkstation.Plugin"}
```

```csharp
using Avalonia.Controls;
using RadarClient.Extensions;
using RadarClient.Views;

namespace MyWorkstation;

public sealed class Plugin : ICanPlugin
{
    private MainWindow? host;
    private string? previousTitle;

    public void Initialize(MainWindow mainWindow, string pluginDirectory)
    {
        host = mainWindow;
        previousTitle = host.Title;
        host.Title = "我的 CAN 工作台";
    }

    public void Dispose()
    {
        if (host != null) host.Title = previousTitle;
    }
}
```

`Initialize` 和 `Dispose` 在 UI 线程运行。.NET 插件可访问主窗口对象、Avalonia 控件树、输入事件、程序资源及 `vatsys` 数据层。可订阅 `MainWindow.ChildWindowOpened` 扩展子窗口，订阅 `AsdView.DrawOverlay` 绘制自定义雷达内容，或替换整个主界面。程序启动时主窗先出现，配置包随后加载。读取配置包相关数据时检查 `vatsys.Profile.Loaded`，或监听主窗视图模型的 `ProfileLoaded` 变化。注销事件、释放窗口和自建资源由插件的 `Dispose` 负责。

## 原版 ccc 插件

Windows 版本从当前配置包的 `Plugins`、CAN 程序旁的 `Plugins` 及已安装 ccc 的全局插件目录导入 DLL。相邻资源和依赖在 CAN 私有目录中使用。默认缓存位置为 `%LocalAppData%/CanRadarClient/LegacyPlugins`。固定监听原版端口或改写原版共享文件的已知插件会在实例化前跳过，具体原因显示在 **信息 → 插件**。依赖原版内部方法或尚未实现的子系统的插件仍有功能限制。
