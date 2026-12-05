using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;

namespace VCH
{
    /// <summary>
    /// A small trace of VCH's UI actions in %APPDATA%\VCH\debug.log. Each line is
    /// written straight to disk with the stack depth, so after a hard crash (which
    /// .NET cannot catch, e.g. a stack overflow) the last lines show where it was.
    /// The file is restarted once it passes 512 KB.
    /// </summary>
    internal static class VchDebug
    {
        private const long MaxSize = 512 * 1024;

        private static readonly string FilePath = Path.Combine(
            VchPaths.Folder, "debug.log");

        private static readonly object Sync = new object();

        public static void Log(string message)
        {
            try
            {
                string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture)
                    + " t" + Thread.CurrentThread.ManagedThreadId
                    + " d" + new StackTrace(false).FrameCount
                    + " " + message + Environment.NewLine;
                lock (Sync)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                    FileInfo info = new FileInfo(FilePath);
                    if (info.Exists && info.Length > MaxSize)
                    {
                        File.Delete(FilePath);
                    }

                    File.AppendAllText(FilePath, line);
                }
            }
            catch (Exception)
            {
                // Tracing must never break the plugin.
            }
        }
    }
}
