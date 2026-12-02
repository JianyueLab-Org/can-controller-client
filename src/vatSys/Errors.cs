using System;
using System.Collections.Generic;
using System.Linq;

namespace vatsys;

/// <summary>运行中的非致命错误（vatSys Errors：加载配置包、插件异常等都记到这里，错误窗口显示）。</summary>
public static class Errors
{
    public class ErrorArgs : EventArgs
    {
        public Exception Exception { get; }
        public bool Removed { get; }

        public ErrorArgs(Exception exception, bool removed)
        {
            Exception = exception;
            Removed = removed;
        }
    }

    private static readonly List<Exception> current = new();
    private static readonly object sync = new();

    public static IList<Exception> Current
    {
        get
        {
            lock (sync) return current.ToList();
        }
    }

    public static event EventHandler<ErrorArgs> ErrorsChanged;

    public static void Add(Exception ex, string source = "")
    {
        if (ex == null) return;
        if (!string.IsNullOrEmpty(source)) ex.Source = source;
        lock (sync)
        {
            if (current.Any(e => e.Source == ex.Source && e.Message == ex.Message)) return;
            current.Add(ex);
        }
        ErrorsChanged?.Invoke(null, new ErrorArgs(ex, false));
    }

    public static void Remove(Exception ex)
    {
        lock (sync) current.Remove(ex);
        ErrorsChanged?.Invoke(null, new ErrorArgs(ex, true));
    }

    public static void RemoveAll() => RemoveAll(_ => true);

    public static void RemoveAll(Predicate<Exception> predicate)
    {
        List<Exception> removed;
        lock (sync)
        {
            removed = current.Where(e => predicate(e)).ToList();
            current.RemoveAll(predicate);
        }
        foreach (var ex in removed) ErrorsChanged?.Invoke(null, new ErrorArgs(ex, true));
    }
}
