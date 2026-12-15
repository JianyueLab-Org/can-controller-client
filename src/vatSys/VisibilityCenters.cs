using System;
using System.Collections.Generic;
using System.Linq;

namespace vatsys;

/// <summary>
/// 可见中心，照 vatSys Network.VisibilityCenters / AutoVisCenters / MMI.EndGraphicSetVisCenter：
/// 第 1 个是主中心（随 FSD 位置包 % 发出），其余是次要中心（服务器支持 SECPOS 时用 ' 包发出），最多 4 个。
/// 自动模式下只有一个中心，固定在席位默认中心（不随平移移动，用户要求）；手动模式下由用户在可见中心窗口里添加、移动、删除（主中心不能删）。
/// 主窗口定时调用 <see cref="UpdateAuto"/> 并把结果交给 CanFsd。
/// </summary>
public static class VisibilityCenters
{
    public const int Max = 4;

    private static readonly object Sync = new();
    private static List<Coordinate> centers = new();

    /// <summary>中心或模式改变（任意线程触发，界面要自己切回 UI 线程）。</summary>
    public static event EventHandler Changed;

    /// <summary>自动模式（vatSys 默认）。</summary>
    public static bool Auto { get; private set; } = true;

    public static IReadOnlyList<Coordinate> Current
    {
        get { lock (Sync) return centers.ToArray(); }
    }

    /// <summary>切换自动 / 手动。切到手动时保留当前中心作为起点。</summary>
    public static void SetAuto(bool auto)
    {
        if (Auto == auto) return;
        Auto = auto;
        if (auto) lock (Sync) if (centers.Count > 1) centers = centers.Take(1).ToList();
        Changed?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>自动模式：唯一的中心设为给定点（主窗口传席位默认中心，vatSys AutoSetVisibilityCenters 传显示中心）。手动模式下只在还没有中心时补一个。</summary>
    public static void UpdateAuto(Coordinate screenCentre)
    {
        if (screenCentre == null) return;
        lock (Sync)
        {
            if (!Auto && centers.Count > 0) return;
            if (centers.Count == 1 && centers[0].Latitude == screenCentre.Latitude && centers[0].Longitude == screenCentre.Longitude) return;
            centers = new List<Coordinate> { screenCentre };
        }
        Changed?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>设置第 index 个中心；index 等于当前个数时添加（不超过 <see cref="Max"/>）。会切到手动模式。</summary>
    public static bool Set(int index, Coordinate position)
    {
        if (position == null || double.IsNaN(position.Latitude) || double.IsNaN(position.Longitude)) return false;
        lock (Sync)
        {
            if (index < 0 || index > centers.Count || index >= Max) return false;
            if (index == centers.Count) centers.Add(position);
            else centers[index] = position;
        }
        Auto = false;
        Changed?.Invoke(null, EventArgs.Empty);
        return true;
    }

    /// <summary>删除第 index 个中心；至少保留一个（同 vatSys，主中心不能删到没有）。会切到手动模式。</summary>
    public static bool Remove(int index)
    {
        lock (Sync)
        {
            if (centers.Count <= 1 || index < 0 || index >= centers.Count) return false;
            centers.RemoveAt(index);
        }
        Auto = false;
        Changed?.Invoke(null, EventArgs.Empty);
        return true;
    }

    /// <summary>可见范围圈半径（海里），同 vatSys PaintVisRange：登录范围与席位类型电台范围取小。</summary>
    public static int RadioRange(int loginRange, int facility) => Math.Min(loginRange, facility switch
    {
        // FSD 席位类型：0 OBS、1 FSS、2 DEL、3 GND、4 TWR、5 APP、6 CTR
        4 => 30,
        2 or 3 => 5,
        5 => 100,
        6 => 400,
        1 => 1500,
        _ => loginRange,
    });
}
