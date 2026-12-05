using System.IO;
using vatsys;

namespace VCH
{
    /// <summary>
    /// CAN 客户端自带版本：VCH 的状态、设置、日志和地面列表栏目都放在 CAN 数据目录下的 VCH 文件夹
    /// （Helpers.GetClientDataFolder()，默认 %AppData%\CanRadarClient\VCH），不碰原版 vatSys 的 %APPDATA%\VCH。
    /// 插件 DLL 由加载器复制到私有缓存运行，所以也不能把文件放在 DLL 旁边。
    /// </summary>
    internal static class VchPaths
    {
        public static string Folder => Path.Combine(Helpers.GetClientDataFolder(), "VCH");
    }
}
