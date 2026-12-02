# Files

vatSys 需要的数据放在这里（程序不读取 vatSys 自己的目录）：

- `Profiles\<配置包>\`：配置包（vatSys 的 文档\vatSys Files\Profiles）
- `NavData\`：导航数据
- `DefaultColours.xml`、`DefaultStrips.xml`、`DefaultTracks.xml`（vatSys 的 ProgramData\Sawbe.com\vatSys）

从已安装的 vatSys 复制：`tools/import-vatsys-files.ps1 -Target <程序目录>`。
