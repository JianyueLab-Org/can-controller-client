using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;

namespace vatsys;

/// <summary>
/// 地形高度（vatSys DEM）：配置包 DEM.xml 列出需要的区域和下载地址，每个区域是 &lt;区域&gt;.hdr.zip（行列、范围）和 &lt;区域&gt;.dem.zip
/// （16 位大端，米）。第一次打开地形显示时才在后台读取，本机没有的从配置包给的地址下载到客户端数据目录 dem\。
/// </summary>
public static class Terrain
{
    public const short NoData = -9999;
    private const int MaxSide = 20000, MaxDownload = 64 * 1024 * 1024;

    public sealed class Tile
    {
        private readonly short[] metres;
        private readonly int rows, columns, noData;
        private readonly double north, west, dx, dy;

        public Tile(short[] metres, int rows, int columns, int noData, double north, double west, double dx, double dy) =>
            (this.metres, this.rows, this.columns, this.noData, this.north, this.west, this.dx, this.dy) = (metres, rows, columns, noData, north, west, dx, dy);

        /// <summary>英尺；不在本块内或没有数据时为 <see cref="NoData"/>。</summary>
        public short HeightAt(Coordinate at)
        {
            int column = (int)Math.Round((at.Longitude - west) / dx), row = (int)Math.Round((north - at.Latitude) / dy);
            if (row < 0 || column < 0 || row >= rows || column >= columns) return NoData;
            short m = metres[row * columns + column];
            return m == noData ? NoData : (short)Math.Round(m * 3.280839895);
        }

        public static Tile Read(Stream header, Stream heights)
        {
            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            using (var reader = new StreamReader(header))
                while (reader.ReadLine() is { } line)
                    if (line.Split(' ', '\t', StringSplitOptions.RemoveEmptyEntries) is { Length: >= 2 } f) values[f[0]] = f[1];
            double D(string name) => values.TryGetValue(name, out var v) ? double.Parse(v, NumberStyles.Float, CultureInfo.InvariantCulture) : throw new InvalidDataException("地形数据缺少 " + name);
            int rows = (int)D("NROWS"), columns = (int)D("NCOLS");
            double dx = D("XDIM"), dy = D("YDIM");
            if (rows is < 1 or > MaxSide || columns is < 1 or > MaxSide || dx <= 0 || dy <= 0 || (long)rows * columns > 100_000_000) throw new InvalidDataException("地形数据的大小无效。");
            var bytes = new byte[rows * columns * 2];
            heights.ReadExactly(bytes);
            var data = new short[rows * columns];
            for (int i = 0; i < data.Length; i++) data[i] = System.Buffers.Binary.BinaryPrimitives.ReadInt16BigEndian(bytes.AsSpan(i * 2));
            return new Tile(data, rows, columns, values.ContainsKey("NODATA") ? (int)D("NODATA") : NoData, D("ULYMAP"), D("ULXMAP"), dx, dy);
        }
    }

    private static volatile Tile[] tiles = Array.Empty<Tile>();
    private static bool loading;
    public static bool HasData => tiles.Length > 0;

    public static short GetHeight(Coordinate at)
    {
        foreach (var tile in tiles)
            if (tile.HeightAt(at) is var h && h != NoData) return h;
        return NoData;
    }

    public static string Folder => Path.Combine(Helpers.GetClientDataFolder(), "dem");

    /// <summary>读取配置包需要的全部区域，缺的先下载。失败的区域记入错误列表，再打开时重试。</summary>
    public static async Task LoadAsync()
    {
        if (loading || HasData) return;
        loading = true;
        try
        {
            var (address, regions) = Settings();
            if (regions.Count == 0) throw new InvalidOperationException("当前配置包没有地形数据。");
            var loaded = new List<Tile>();
            foreach (var region in regions)
            {
                try { loaded.Add(await Task.Run(() => LoadRegionAsync(address, region))); }
                catch (Exception ex) when (ex is IOException or HttpRequestException or OperationCanceledException or InvalidDataException or FormatException or UnauthorizedAccessException)
                {
                    Errors.Add(new Exception($"地形数据 {region} 无法载入：{ex.Message}"), "DEM");
                }
            }
            tiles = loaded.ToArray();
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or XmlException or UnauthorizedAccessException) { Errors.Add(new Exception(ex.Message), "DEM"); }
        finally { loading = false; }
        MMI.RequestRedraw();
    }

    private static (Uri Address, List<string> Regions) Settings()
    {
        var file = Path.Combine(Profile.DatasetPath, "DEM.xml");
        if (!File.Exists(file)) return (null, new());
        var doc = new XmlDocument();
        doc.Load(file);
        if (doc.GetElementsByTagName("DEM") is not { Count: > 0 } list) return (null, new());
        var e = (XmlElement)list[0];
        // 区域名会用作文件夹名，只收 e120n30 这样的
        var regions = (e["RequiredDataRegions"]?.InnerText ?? "").ToLowerInvariant().Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Where(r => r.All(char.IsAsciiLetterOrDigit)).Distinct().ToList();
        return (Uri.TryCreate(e.GetAttribute("DownloadURL").TrimEnd('/') + "/", UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" ? uri : null, regions);
    }

    private static async Task<Tile> LoadRegionAsync(Uri address, string region)
    {
        var folder = Path.Combine(Folder, region);
        string header = Path.Combine(folder, region + ".hdr.zip"), heights = Path.Combine(folder, region + ".dem.zip");
        foreach (var file in new[] { header, heights })
            if (!File.Exists(file)) await DownloadAsync(address, region, file);
        try
        {
            using var h = ZipFile.OpenRead(header);
            using var d = ZipFile.OpenRead(heights);
            using var hs = Entry(h, ".hdr").Open();
            using var ds = Entry(d, ".dem").Open();
            return Tile.Read(hs, ds);
        }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException or FormatException)
        {
            // 损坏的下载删掉，下次重新下载（只删这两个文件）
            File.Delete(header);
            File.Delete(heights);
            throw;
        }
    }

    private static ZipArchiveEntry Entry(ZipArchive zip, string extension) =>
        zip.Entries.FirstOrDefault(e => e.Name.EndsWith(extension, StringComparison.OrdinalIgnoreCase)) ?? throw new InvalidDataException("压缩包里没有 " + extension + " 文件。");

    private static async Task DownloadAsync(Uri address, string region, string file)
    {
        if (address == null) throw new InvalidDataException("配置包没有给出下载地址。");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        using var http = new HttpClient { MaxResponseContentBufferSize = MaxDownload, Timeout = Timeout.InfiniteTimeSpan };
        var bytes = await http.GetByteArrayAsync(new Uri(address, $"{region}/{Path.GetFileName(file)}"), limit.Token);
        var part = file + ".part";
        await File.WriteAllBytesAsync(part, bytes, limit.Token);
        File.Move(part, file, overwrite: true);
    }
}
