using System;
using System.Collections.Generic;

namespace vatsys;

/// <summary>
/// 由高度报告求升降率和升降趋势。高度按整数报来、到达间隔也不均匀，只用相邻两次高度算会把几十英尺的
/// 起伏变成几百英尺 / 分，平飞的飞机就一会儿升一会儿降。
/// 升降率取最近约 10 秒的线性拟合；趋势在离开平飞高度 80 英尺以上才算升降，升降率落到 150 英尺 / 分以内才回到平飞。
/// </summary>
internal sealed class VerticalFilter
{
    private const double WindowSeconds = 10, LeaveLevelFeet = 80, StartFpm = 200, StopFpm = 150;
    /// <summary>平飞高度和预测用升降率的平滑时间（秒）。</summary>
    private const double SmoothSeconds = 20;

    private readonly List<(DateTime Time, double Feet)> samples = new();
    private double level, smooth;

    /// <summary>最近约 10 秒的升降率（英尺 / 分）。</summary>
    public double Rate { get; private set; }
    /// <summary>1 上升、-1 下降、0 平飞。</summary>
    public int Trend { get; private set; }
    /// <summary>再平滑一次的升降率，算 TC / BOD 距离用；平飞时为 0。</summary>
    public double SteadyRate => Trend == 0 ? 0 : smooth;

    public void Add(DateTime time, int feet, bool onGround)
    {
        if (samples.Count > 0 && time <= samples[^1].Time) return;
        // 地面，或中断一分钟以上：之前的高度不再有意义
        if (onGround || (samples.Count > 0 && (time - samples[^1].Time).TotalSeconds > 60))
        {
            samples.Clear();
            (Rate, Trend) = (0, 0);
        }
        double seconds = samples.Count > 0 ? (time - samples[^1].Time).TotalSeconds : 0;
        samples.Add((time, feet));
        if (samples.Count == 1) { level = feet; return; }
        while (samples.Count > 2 && (time - samples[1].Time).TotalSeconds >= WindowSeconds) samples.RemoveAt(0);
        // 刚收到的两三次报告挤在一起时，间隔太短算不出可信的升降率
        if ((time - samples[0].Time).TotalSeconds >= 2) Rate = Slope(time);

        double weight = 1 - Math.Exp(-seconds / SmoothSeconds);
        if (Trend != 0)
        {
            smooth += (Rate - smooth) * weight;
            if (Rate * Trend < StopFpm) (Trend, level) = (0, feet);
        }
        else if (Math.Abs(feet - level) >= LeaveLevelFeet && Math.Abs(Rate) >= StartFpm && Rate > 0 == feet > level)
            (Trend, smooth) = (Math.Sign(Rate), Rate);
        else level += (feet - level) * weight;
    }

    private double Slope(DateTime now)
    {
        double st = 0, sf = 0, stt = 0, stf = 0;
        foreach (var (time, feet) in samples)
        {
            double t = (time - now).TotalMinutes;
            st += t; sf += feet; stt += t * t; stf += t * feet;
        }
        int n = samples.Count;
        double d = n * stt - st * st;
        return d <= 0 ? 0 : (n * stf - st * sf) / d;
    }
}
