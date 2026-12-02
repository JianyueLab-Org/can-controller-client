Windows 版 vatSys 兼容插件目录

可将为 vatSys 编译的插件 DLL、依赖和相邻配置一同放入子目录。入口使用 vatSys 原有的 MEF 导出 [Export(typeof(vatsys.Plugin.IPlugin))]。

启动时依次读取当前配置包的 Plugins、本目录以及 Windows 已注册的 vatSys 安装目录下的 bin\Plugins。同名程序集优先使用先发现的版本。
便携版可用环境变量 CAN_VATSYS_INSTALL 指定含 bin\vatSys.exe 的完整安装目录。
插件在 CAN 用户目录的 LegacyPlugins 私有副本中运行。原版配置更新会同步到尚未自行修改的副本；CAN 里已改动的配置会保留。
请在插件管理窗口查看加载结果。占用原版固定端口、迁移原版布局或写入已知共享设置的旧插件会列出跳过原因。
