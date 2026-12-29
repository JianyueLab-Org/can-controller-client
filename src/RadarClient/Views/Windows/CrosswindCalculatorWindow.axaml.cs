using System.Globalization;
using Avalonia.Controls;

namespace RadarClient.Views.Windows;

/// <summary>仿 vatSys CrosswindCalculatorWindow：侧风（L 左 / R 右来风）和顶风 H / 顺风 T，单位同输入的风速。</summary>
public partial class CrosswindCalculatorWindow : Window
{
    public CrosswindCalculatorWindow()
    {
        InitializeComponent();
        crossField.IsReadOnly = alongField.IsReadOnly = true;
        foreach (var field in new[] { rwyField, wndDirField, windSpdField }) field.TextChanged += (_, _) => Update();
        Opened += (_, _) => rwyField.Focus();
        Update();
    }

    /// <summary>侧风正值为左侧来风，顺向正值为顶风。</summary>
    public static (double Cross, double Along) Components(double runway, double direction, double speed)
    {
        double angle = (runway - direction) * Math.PI / 180;
        return (speed * Math.Sin(angle), speed * Math.Cos(angle));
    }

    private void Update()
    {
        static bool Read(TextBox box, out double value) =>
            double.TryParse(box.Text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value);
        crossField.Text = alongField.Text = "";
        if (!Read(rwyField, out var runway) || !Read(wndDirField, out var direction) || !Read(windSpdField, out var speed)) return;
        // 1~2 位的是跑道号，3 位的是航向
        if (runway <= 36 && (rwyField.Text ?? "").Trim().Length <= 2) runway *= 10;
        var (cross, along) = Components(runway, direction, speed);
        crossField.Text = Text(cross, "L", "R");
        alongField.Text = Text(along, "H", "T");
    }

    private static string Text(double value, string positive, string negative)
    {
        int rounded = (int)Math.Round(Math.Abs(value));
        return rounded == 0 ? "0" : (value > 0 ? positive : negative) + rounded.ToString(CultureInfo.InvariantCulture);
    }
}
