using System.IO.Compression;
using System.Net;
using System.Text.Json;
using RadarClient.Account;
using RadarClient.Extensions;
using vatsys;

/// <summary>扇区包安装 / 更新 / 卸载、更新接口回包、登录结果判断（不联网，用临时目录）。</summary>
internal static class SectorPackageScenarios
{
    public static void Run()
    {
        var root = Helpers.GetFilesFolder();
        string P(string path) => Path.Combine(Helpers.GetProfilesFolder(), path);
        void Put(string path, string text) { Directory.CreateDirectory(Path.GetDirectoryName(P(path))!); File.WriteAllText(P(path), text); }
        string Zip(string name, params (string Path, string Text)[] files)
        {
            var file = Path.Combine(root, name);
            using var archive = ZipFile.Open(file, ZipArchiveMode.Create);
            foreach (var (path, text) in files)
            {
                using var writer = new StreamWriter(archive.CreateEntry(path).Open());
                writer.Write(text);
            }
            return file;
        }

        // 手动解压的 AAAA：原文件覆盖、CanPlugins 换掉、自己加的文件保留
        Put("AAAA/Profile.xml", "manual"); Put("AAAA/CanPlugins/old.dll", "x"); Put("AAAA/mine.txt", "mine"); Put("Own/Profile.xml", "own");
        var v1 = Zip("v1.zip", ("Profiles/AAAA/Profile.xml", "1"), ("Profiles/AAAA/Maps/gone.xml", "1"), ("Profiles/BBBB/Profile.xml", "1"), ("README.md", "x"));
        Check(SectorPackages.Unmanaged(v1, null).SequenceEqual(["AAAA"]), "找出手动安装的配置包");
        SectorPackages.Install(v1, "2612.9");
        Check(File.ReadAllText(P("AAAA/Profile.xml")) == "1" && File.Exists(P("BBBB/Profile.xml")), "安装");
        Check(File.Exists(P("AAAA/mine.txt")) && !File.Exists(P("AAAA/CanPlugins/old.dll")), "保留用户文件、换掉 CanPlugins");
        Check(SectorPackages.HasOlderThan("2612.10") && !SectorPackages.HasOlderThan("2612.9"), "有无新版");

        // 卸载的不随更新装回来，旧版独有的文件删掉
        SectorPackages.Uninstall("BBBB");
        Check(!Directory.Exists(P("BBBB")) && SectorPackages.List().Any(p => p is { Name: "BBBB", Present: false }), "卸载");
        var v2 = Zip("v2.zip", ("Profiles/AAAA/Profile.xml", "2"), ("Profiles/BBBB/Profile.xml", "2"), ("Profiles/CCCC/Profile.xml", "2"));
        SectorPackages.Install(v2, "2612.10");
        Check(File.ReadAllText(P("AAAA/Profile.xml")) == "2" && !File.Exists(P("AAAA/Maps/gone.xml")) && File.Exists(P("AAAA/mine.txt")), "更新");
        Check(!Directory.Exists(P("BBBB")) && Directory.Exists(P("CCCC")), "更新不装回卸载的，装上新增的");
        SectorPackages.Install(v2, "2612.10", "BBBB");
        Check(File.Exists(P("BBBB/Profile.xml")), "单独装回");
        Check(File.ReadAllText(P("Own/Profile.xml")) == "own" && Throws(() => SectorPackages.Uninstall("Own")), "不动其他配置包");

        // 有文件被占用时替换失败，原配置包不变（只有 Windows 会锁文件）
        if (OperatingSystem.IsWindows())
        {
            using (File.Open(P("AAAA/Profile.xml"), FileMode.Open, FileAccess.Read, FileShare.Read))
                Check(Throws(() => SectorPackages.Install(v1, "2612.11")), "占用时报错");
            Check(File.ReadAllText(P("AAAA/Profile.xml")) == "2" && File.Exists(P("AAAA/mine.txt")), "失败后保持原样");
        }

        // 更新中途退出：旧配置包放回
        Directory.CreateDirectory(Path.Combine(root, "SectorUpdate", "old"));
        Directory.Move(P("CCCC"), Path.Combine(root, "SectorUpdate", "old", "CCCC"));
        SectorPackages.Recover();
        Check(File.Exists(P("CCCC/Profile.xml")) && !Directory.Exists(Path.Combine(root, "SectorUpdate")), "中断恢复");

        Check(Throws(() => SectorPackages.Install(Zip("bad.zip", ("Profiles/AAAA/Profile.xml", "3"), ("Profiles/AAAA/../../../evil.txt", "x")), "9")), "拒绝越界路径");
        Check(File.ReadAllText(P("AAAA/Profile.xml")) == "2", "坏包不改动");
        Directory.Delete(Helpers.GetProfilesFolder(), true);
        Directory.CreateDirectory(Helpers.GetProfilesFolder());
        File.Delete(Path.Combine(root, "can-sector.json"));

        var sha = new string('a', 64);
        UpdateInfo? Read(string id, string current, string latest)
        {
            using var json = JsonDocument.Parse(JsonSerializer.Serialize(new
            {
                update = new { available = false, latest },
                apps = new Dictionary<string, object> { [id] = new { sha256 = sha, size = 5 } },
            }));
            return UpdateChecker.Read(json.RootElement, current, id);
        }
        Check(Read("can-sector-data", "0", "2612.3") is { ClientId: "can-sector-data", Size: 5 } i && i.Download.AbsolutePath.EndsWith("/download/can-sector-data"), "扇区包回包");
        Check(Read("can-sector", "0.1.0-beta.27", "0.1.0") is not null && Read("can-sector", "0.1.0", "0.1.0-beta.27") is null, "beta 能更新到同号正式版");

        Check(CanAccount.Judge(HttpStatusCode.OK, "", null) == (true, null), "登录通过");
        Check(CanAccount.Judge(HttpStatusCode.BadRequest, """{"message":"Invalid CID or password"}""", null).Error!.Contains("不正确"), "密码错误");
        Check(CanAccount.Judge(HttpStatusCode.BadRequest, """{"message":"User Not Allowed"}""", null).Error!.Contains("不能连接"), "账号停用");
        Check(CanAccount.Judge(HttpStatusCode.TooManyRequests, "", TimeSpan.FromSeconds(90)).Error!.Contains("2 分钟"), "限流");
        Check(CanAccount.Judge(HttpStatusCode.InternalServerError, "", null) == (false, null), "服务器故障时放行");
        Console.WriteLine("扇区包、更新接口、登录判断验证通过。");
    }

    private static bool Throws(Action action)
    {
        try { action(); return false; }
        catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException) { return true; }
    }

    private static void Check(bool ok, string what)
    {
        if (!ok) throw new Exception("失败：" + what);
    }
}
