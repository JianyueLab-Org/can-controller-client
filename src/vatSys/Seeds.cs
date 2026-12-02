namespace vatsys;

[System.Flags]
public enum BorderFlags
{
    None = 0, Left = 1, Right = 2, Top = 4, Bottom = 8,
    Vertical = 3, Horizontal = 0xC, All = 0xF,
}

#if WINDOWS
// vatSys 的 MET.Instance、RestrictedAreas.Instance 在启动时就有对象；插件（如 ATISPlugin）在构造函数里直接订阅其事件。
// Generated.cs 只声明了字段，这里补上实例。
public partial class MET { static MET() => Instance = new MET(); }
public partial class RestrictedAreas { static RestrictedAreas() => Instance = new RestrictedAreas(); }
#endif
