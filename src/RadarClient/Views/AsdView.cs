using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using vatsys;
using static vatsys.DisplayMaps;
using Position = vatsys.LogicalPositions.Position;

namespace RadarClient.Views;

/// <summary>
/// 雷达显示（ASD），移植自 vatSys ASDControlDX 的地图部分：
/// 立体投影（ConvertLLToScreen / ConvertScreenToLL）、范围与缩放（SetZoom / CalculateZoom / CalculateRange）、
/// 地图绘制（PaintMap：填充、线型、跑道延长线、符号、标注避让）、比例尺、以及显示操作。
/// 鼠标操作按 vatSys 插件 Drag and Zoom（平移键设为右键）的默认设置：
///   右键拖动 平移并停在松开的位置；右键单击（未拖动）照常交给右键功能，原生框选缩放被禁用；
///   滚轮 缩放（向上范围 ×0.8，向下 ×1.25）；中键拖动 仍是 vatSys 原生的临时平移（松开回到原中心，期间按 Ins 保留）。
///   比例尺（vatSys Scale_Marker）：右键单击或中键点它拿起，跟随鼠标，再按右键放下、中键取消。
///   机场天气：在文字上按住右键拖动，松开放下。
/// 键盘操作与 vatSys 相同：
///   方向键 平移 10% 范围；PgDn / End 放大 / 缩小范围 10%；PgUp 以光标处为中心；
///   Home 恢复席位默认；Ins 存储、Del 恢复、Shift+Del 回到存储的中心。
/// 颜色全部来自配置包 Colours.xml（与 vatSys 一致），不使用界面主题色。
/// </summary>
public partial class AsdView : Control
{
    // 普通 ASD 同 vatSys MMI.Minimum/MaximumASDRange（10 ~ 9999）。地面不设限（用户要求，vatSys 为 0.1 ~ 30）；
    // 0.01 海里（整个画面约 18 米宽）只是保证数值有效，地图坐标本身的精度约 1 米。
    private double MinRange => IsGround ? 0.01 : 10;
    private const double MaxRange = 9999;

    /// <summary>地面显示（vatSys ASDTypes.Ground）：画 Ground 类地图、地面背景色、填充不用图案。</summary>
    public bool IsGround { get; set; }


    private Position? _position;
    private uint[] _visibleMaps = [];

    // RenderParams
    private Coordinate _screenCentre = Coordinate.Zero;
    private readonly double _viewScale = 1000.0;
    private double _zoom = 1.0;
    private float _rotation;
    private double _extraRotation;
    private double _range = -1;

    // 交互
    private Point _cursor;
    private bool _quickPan;
    private Coordinate _startPanCentre = Coordinate.Zero;
    private Point _startPanXY;
    private Vector _startCentreXYOffset;
    private Coordinate? _storedCentre;
    private double _storedRange = -1;
    private Rect _scaleRect = new(240, 100, 100, 100); // 左上角留给机场天气（PaintWeather）
    // 比例尺移动（vatSys scaleMoving）：右键 / 中键点比例尺拿起，跟随鼠标，再按右键放下、中键取消
    private bool _scaleMoving;
    private Rect _scaleMovingRect;

    // Drag and Zoom：右键按下先挂起，移动超过拖动阈值才开始平移，否则算普通右键单击
    private const double DragThreshold = 2; // Windows SystemInformation.DragSize 默认 4×4 的一半
    private Point? _rightPending;
    private bool _rightPanning;

    // 标注字体（vatSys MMI.ASDMapFont：Terminus (TTF) 18px 粗体）
    private readonly Typeface _mapTypeface;
    // 字号在显示设置里改，地图（和叠加层）与标牌分开
    private static double MapFontSize => ClientSettings.Current.Display.EffectiveMapFontSize;
    private static double LabelFontSize => ClientSettings.Current.Display.EffectiveLabelFontSize;
    private double _mapFontWidth = -1, _mapFontHeight = -1, _labelFontWidth = -1, _labelFontHeight = -1;
    private (double Map, double Label) _fontSizes;
    private readonly Dictionary<(string, Color, double), FormattedText> _textCache = [];

    // 线型：与 vatSys StrokeStyle 一致，单位为线宽
    private static readonly DashStyle DashDot = new([12, 6, 2, 6], 0);   // Broken
    private static readonly DashStyle ShortDash = new([4, 4], 0);        // Hash
    private static readonly DashStyle Dash = new([8, 8], 0);             // Dashed
    private static readonly DashStyle Dot = new([2, 2], 0);              // Dotted（D2D DashStyle.Dash）

    /// <summary>范围变化（海里，画面宽度对应的距离）。</summary>
    public event EventHandler? RangeChanged;

    /// <summary>屏幕上方的状态（OFC / CEN / STO / RST / DEF），对应 vatSys StatusLabelText。</summary>
    public event EventHandler<string>? StatusChanged;

    public int Range => (int)Math.Round(_range);
    /// <summary>范围的文字：10 海里以上取整，以下（地面）保留小数。</summary>
    public string RangeText => _range >= 10 ? Range.ToString(CultureInfo.InvariantCulture)
        : _range.ToString(_range >= 1 ? "0.#" : "0.##", CultureInfo.InvariantCulture);
    public Position? DisplayPosition => _position;
    public Coordinate DisplayCentre => _screenCentre;

    /// <summary>宿主完成原生地图、航迹和比例尺之后绘制插件叠加层，坐标原点在控件左上角。</summary>
    public event Action<AsdView, DrawingContext>? DrawOverlay;
    public Point ProjectLocation(Coordinate location) =>
        ConvertLLToScreen(location) + new Point(Bounds.Width / 2, Bounds.Height / 2);
    public Coordinate LocationAt(Point point) => ConvertScreenToLL(point);

    public AsdView()
    {
        ClipToBounds = true;
        Focusable = true;
        // 中文输入法会把字母键变成 ImeProcessed，雷达上不需要输入法
        InputMethod.SetIsInputMethodEnabled(this, false);
        var family = Application.Current?.TryFindResource("Font.Mono", out var f) == true && f is FontFamily mono
            ? new FontFamily("Terminus (TTF), " + mono)
            : new FontFamily("Terminus (TTF)");
        _mapTypeface = new Typeface(family, FontStyle.Normal, FontWeight.Bold);
    }

    // =====================================================================
    // 配置包 / 席位 / 地图可见性
    // =====================================================================

    /// <summary>配置包加载完成后调用（vatsys.Profile 是全局的，一次运行只加载一个）。</summary>
    public void OnProfileLoaded()
    {
        _position = null;
        _visibleMaps = [];
        _textCache.Clear();
        Labels.LoadLabels();
        LoadTrackSymbols();
        InvalidateVisual();
    }

    public bool IsMapVisible(Map map) => _visibleMaps.Contains(map.Id);

    public void SetMapVisible(Map map, bool visible)
    {
        var list = _visibleMaps.ToList();
        if (!visible) list.Remove(map.Id);
        else if (!list.Contains(map.Id)) list.Add(map.Id);
        _visibleMaps = list.Order().ToArray();
        InvalidateVisual();
    }

    public void LoadPosition(Position? position)
    {
        _position = position;
        if (position is null)
        {
            _rotation = 0;
            InvalidateVisual();
            return;
        }
        _visibleMaps = position.Maps.Select(m => m.Id).Order().ToArray();
        _extraRotation = 0;
        _rotation = (float)Conversions.DegreesToRadians(position.Rotation + position.MagneticVariation);
        SetDisplayCenter(position.DefaultCenter, redraw: false);
        SetZoom(position.DefaultRange, setExact: true);
        PositionLoaded?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>载入席位后触发（插件据此套用按机场保存的设置，如地面图旋转）。</summary>
    public event EventHandler? PositionLoaded;

    /// <summary>
    /// 在席位自带的旋转（Rotation + MagneticVariation）之外再转的角度（度，顺时针为正），插件用（地面图旋转）。
    /// 换席位时归零；地图、航迹和点击位置一起旋转。
    /// </summary>
    public double ExtraRotation
    {
        get => _extraRotation;
        set
        {
            var baseDegrees = _position == null ? 0 : _position.Rotation + _position.MagneticVariation;
            _extraRotation = value;
            _rotation = (float)Conversions.DegreesToRadians(baseDegrees + value);
            InvalidateVisual();
        }
    }

    // =====================================================================
    // 投影（球面立体投影，以画面中心为切点）
    // =====================================================================

    private Point ConvertLLToScreen(Coordinate ll)
    {
        var c = _screenCentre;
        var dLon = ll.LongitudeRads - c.LongitudeRads;
        var k = 2.0 / (1.0 + c.SinLatitudeRads * ll.SinLatitudeRads + c.CosLatitudeRads * ll.CosLatitudeRads * Math.Cos(dLon));
        var x = k * ll.CosLatitudeRads * Math.Sin(dLon) * _viewScale * _zoom;
        var y = -k * (c.CosLatitudeRads * ll.SinLatitudeRads - c.SinLatitudeRads * ll.CosLatitudeRads * Math.Cos(dLon)) * _viewScale * _zoom;
        float cos = MathF.Cos(_rotation), sin = MathF.Sin(_rotation);
        return new Point((float)(x * cos - y * sin), (float)(x * sin + y * cos));
    }

    private Coordinate ConvertScreenToLL(Point p) => ConvertScreenToLL(p, _screenCentre);

    private Coordinate ConvertScreenToLL(Point p, Coordinate centre)
    {
        double px = p.X - Bounds.Width / 2, py = p.Y - Bounds.Height / 2;
        double cos = Math.Cos(-_rotation), sin = Math.Sin(-_rotation);
        var x = (px * cos - py * sin) / (_viewScale * _zoom);
        var y = (px * sin + py * cos) / (_viewScale * _zoom * -1.0);

        var rho = Math.Sqrt(x * x + y * y);
        var c = 2.0 * Math.Atan(rho / 2.0);
        var lat = Math.Asin(Math.Cos(c) * Math.Sin(centre.LatitudeRads) + y * Math.Sin(c) * Math.Cos(centre.LatitudeRads) / rho);
        var lon = centre.LongitudeRads + Math.Atan2(x * Math.Sin(c),
            rho * Math.Cos(centre.LatitudeRads) * Math.Cos(c) - y * Math.Sin(centre.LatitudeRads) * Math.Sin(c));
        if (rho == 0) (lat, lon) = (centre.LatitudeRads, centre.LongitudeRads);
        // Coordinate 的构造函数会截成 float（约 1 米），地面放大后平移和缩放会跳，这里直接写双精度
        return Conversions.CheckLLExtents(new Coordinate { Latitude = Conversions.RadiansToDegrees(lat), Longitude = Conversions.RadiansToDegrees(lon) });
    }

    /// <summary>画面宽度为 rangeNm 海里时的缩放：立体投影里离切点角距 c 的点在 2·tan(c/2) 处。</summary>
    private double CalculateZoom(double rangeNm) =>
        Bounds.Width / 2.0 / (2.0 * Math.Tan(rangeNm / 2.0 * Math.PI / 10800.0 / 2.0) * _viewScale);

    private double CalculateRange() =>
        Conversions.CalculateDistance(
            ConvertScreenToLL(new Point(0, Bounds.Height / 2)),
            ConvertScreenToLL(new Point(Bounds.Width, Bounds.Height / 2)));

    // =====================================================================
    // 范围 / 中心
    // =====================================================================

    public void SetZoom(double nRange, bool setExact, bool update = false)
    {
        if (!update && nRange >= 10.0 && Math.Round(nRange) == Math.Round(_range))
            return;
        nRange = Math.Min(Math.Max(MinRange, nRange), MaxRange);
        if (Bounds.Width <= 0)
        {
            // 还没有尺寸：先记下，布局完成后在 OnSizeChanged 里应用
            _range = nRange;
            return;
        }
        _zoom = Math.Max(0.5, CalculateZoom(nRange));
        if (!IsGround) _zoom = Math.Min(_zoom, 16000.0);
        _range = CalculateRange();
        InvalidateVisual();
        RangeChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SetDisplayCenter(Coordinate centre, bool redraw = true)
    {
        _screenCentre = Conversions.CheckLLExtents(centre);
        if (redraw) InvalidateVisual();
    }

    private void PanDisplay(int directionDegrees)
    {
        var centre = Conversions.CalculateLLFromBearingRange(_screenCentre, _range * 0.10000000149011612,
            directionDegrees - Conversions.RadiansToDegrees(_rotation));
        SetDisplayCenter(centre);
        Status("OFC");
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        // vatSys UpdateRenderSize：改变窗口大小时保持范围不变
        if (_range > 0) SetZoom(_range, setExact: true, update: true);
    }

    private void Status(string s) => StatusChanged?.Invoke(this, s);

    // =====================================================================
    // 鼠标 / 键盘
    // =====================================================================

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        var pt = e.GetCurrentPoint(this);
        var p = pt.Position;
        if (HandleVisPickPress(e, p)) return;
        bool idle = !_scaleMoving && !_quickPan && !_rightPanning && _movingLabel is null && !BrlInteractive;
        if (idle && (_weatherPicked || !ToolInteractive) && HandleWeatherPress(e, p)) return;
        if (idle && HandleToolPress(e, p)) return;
        if (!_scaleMoving && !_quickPan && !_rightPanning && HandleBrlPress(e, p)) return;
        // 设置 → 按键 里绑定的鼠标键优先于雷达原有的鼠标操作；正在拖动或移动标牌时除外
        if (!_scaleMoving && !_quickPan && !_rightPanning && _movingLabel is null)
        {
            _cursor = p;
            var mouse = KeyBinding.FromMouse(pt.Properties.PointerUpdateKind.GetMouseButton(), e.KeyModifiers);
            if (mouse.Mouse != MouseButton.None && RunCommand(name => KeyCommands.Get(name) == mouse))
            {
                e.Handled = true;
                return;
            }
        }
        if (!_scaleMoving && !_quickPan && !_rightPanning && StartTagInteraction(e, pt.Properties.PointerUpdateKind, p)) return;
        if (pt.Properties.PointerUpdateKind == PointerUpdateKind.RightButtonPressed)
        {
            if (_scaleMoving)
            {
                _scaleMoving = false;
                _scaleRect = _scaleMovingRect;
                if (IsMain)
                {
                    (ClientSettings.Current.Display.ScaleX, ClientSettings.Current.Display.ScaleY) = (_scaleRect.X, _scaleRect.Y);
                    ClientSettings.Current.Save();
                }
                EndInteractiveFunction();
                InvalidateVisual();
            }
            else if (!_quickPan)
            {
                _rightPending = p;
                e.Pointer.Capture(this);
            }
            e.Handled = true;
        }
        else if (pt.Properties.PointerUpdateKind == PointerUpdateKind.MiddleButtonPressed && _scaleMoving)
        {
            _scaleMoving = false;
            _scaleMovingRect = _scaleRect;
            EndInteractiveFunction();
            InvalidateVisual();
            e.Handled = true;
        }
        else if (pt.Properties.PointerUpdateKind == PointerUpdateKind.MiddleButtonPressed && HitScaleMarker(p))
        {
            BeginScaleMove();
            e.Handled = true;
        }
        else if (pt.Properties.PointerUpdateKind == PointerUpdateKind.MiddleButtonPressed)
        {
            _startPanCentre = _screenCentre;
            _startPanXY = p;
            _startCentreXYOffset = new Point(Bounds.Width / 2, Bounds.Height / 2) - p;
            _quickPan = true;
            e.Pointer.Capture(this);
            BeginInteractiveFunction();
            e.Handled = true;
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var p = _cursor = e.GetPosition(this);
        if (PickingVisCenter || BrlInteractive || ToolInteractive) { InvalidateVisual(); return; }
        if (MMI.TerrainHeights && Terrain.HasData && !IsGround) InvalidateVisual(); // 鼠标旁的高度
        if (MoveTag(p)) { e.Handled = true; return; }
        if (_weatherGrab is { } grab)
        {
            if (_weatherPicked || e.GetCurrentPoint(this).Properties.IsRightButtonPressed) MoveWeather(p - grab);
            else EndWeatherMove();
            return;
        }
        HoverWeather(p);
        if (_rightPending is { } down)
        {
            if (Math.Abs(p.X - down.X) <= DragThreshold && Math.Abs(p.Y - down.Y) <= DragThreshold) return;
            if (HitWeather(down))
            {
                _rightPending = null;
                BeginWeatherMove(down);
                MoveWeather(p - _weatherGrab!.Value);
                return;
            }
            // 超过拖动阈值：从按下的位置开始平移（BeginConfiguredPan）
            _rightPending = null;
            _rightPanning = true;
            _startPanCentre = _screenCentre;
            _startPanXY = down;
            _startCentreXYOffset = new Point(Bounds.Width / 2, Bounds.Height / 2) - down;
            BeginInteractiveFunction();
        }
        if (_scaleMoving)
        {
            var r = new Rect(p.X - _scaleMovingRect.Width / 2, p.Y - _scaleMovingRect.Height / 2, _scaleMovingRect.Width, _scaleMovingRect.Height);
            if (r.Right > Bounds.Width) r = r.WithX(r.X - (r.Right - Bounds.Width));
            if (r.Bottom > Bounds.Height) r = r.WithY(r.Y - (r.Bottom - Bounds.Height));
            if (r.X < 0) r = r.WithX(0);
            if (r.Y < 0) r = r.WithY(0);
            _scaleMovingRect = r;
            InvalidateVisual();
        }
        else if (_rightPanning)
        {
            var d = p - _startPanXY;
            SetDisplayCenter(ConvertScreenToLL(_startPanXY + _startCentreXYOffset - d, _startPanCentre));
        }
        else if (_quickPan)
        {
            var d = p - _startPanXY;
            var target = _startPanXY + _startCentreXYOffset - d;
            SetDisplayCenter(ConvertScreenToLL(target, _startPanCentre));
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (e.InitialPressMouseButton == MouseButton.Right)
        {
            // 未拖动：普通右键单击（Drag and Zoom 把按键交还 vatSys）。点在比例尺上则拿起比例尺；原生框选缩放已禁用
            if (_weatherGrab != null && !_weatherPicked) EndWeatherMove();
            var click = _rightPanning ? null : _rightPending;
            _rightPending = null;
            if (_rightPanning)
            {
                // 平移结束，停在松开的位置（EndConfiguredPan）
                _rightPanning = false;
                EndInteractiveFunction();
                Status("OFC");
            }
            e.Pointer.Capture(null);
            if (click is { } down)
            {
                if (HitScaleMarker(down)) BeginScaleMove();
                else if (HitWeather(down)) { BeginWeatherMove(down); _weatherPicked = true; InvalidateVisual(); }
                else if (!RunSpot(down, MouseButton.Right)) OpenTagMenu(down);
            }
        }
        else if (e.InitialPressMouseButton == MouseButton.Middle && _quickPan) EndQuickPan();
    }

    /// <summary>
    /// 滚轮缩放（ZoomWithWheel）：向上范围 ×0.8，向下 ×1.25；10 海里以上四舍五入到整数，以下（地面）不取整，否则到 1 海里就放不大了。
    /// 以鼠标所在位置为中心缩放（用户要求）：缩放后平移，使鼠标下的经纬度仍在鼠标下。
    /// </summary>
    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (e.Delta.Y == 0) return;
        var next = e.Delta.Y > 0 ? _range * 0.8 : _range * 1.25;
        if (next >= 10) next = Math.Round(next, MidpointRounding.AwayFromZero);
        var cursor = e.GetPosition(this);
        var anchor = ConvertScreenToLL(cursor);
        var zoom = _zoom;
        SetZoom(next, setExact: true);
        if (_zoom != zoom && !_quickPan) KeepUnderCursor(anchor, cursor);
        e.Handled = true;
    }

    /// <summary>平移画面使 <paramref name="anchor"/> 落在屏幕点 <paramref name="cursor"/>（投影以中心为切点，迭代两次收敛）。</summary>
    private void KeepUnderCursor(Coordinate anchor, Point cursor)
    {
        var half = new Point(Bounds.Width / 2, Bounds.Height / 2);
        if (Point.Distance(cursor, half) < 1) return;
        for (int i = 0; i < 3; i++)
        {
            var now = ConvertLLToScreen(anchor) + half;
            var error = now - cursor;
            if (Math.Abs(error.X) < 0.5 && Math.Abs(error.Y) < 0.5) break;
            _screenCentre = Conversions.CheckLLExtents(ConvertScreenToLL(half + error));
        }
        InvalidateVisual();
        Status("OFC");
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (_quickPan) EndQuickPan();
        HoverWeather(new Point(-1, -1));
    }

    /// <summary>临时平移结束：回到按下中键时的中心（vatSys QuickPan）。</summary>
    private void EndQuickPan()
    {
        _quickPan = false;
        EndInteractiveFunction();
        SetDisplayCenter(_startPanCentre);
    }

    private bool HitScaleMarker(Point p) => MMI.ScaleMarker && !IsGround && _range > 0 && _scaleRect.Contains(p);

    private void BeginScaleMove()
    {
        _scaleMoving = true;
        _scaleMovingRect = _scaleRect;
        BeginInteractiveFunction();
        InvalidateVisual();
    }

    private void BeginInteractiveFunction() => Cursor = new Cursor(StandardCursorType.Cross);

    private void EndInteractiveFunction() => Cursor = null;

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!e.Handled) HandleKeyCommand(e);
    }

    /// <summary>
    /// 把雷达所在窗口里没人处理的按键交给雷达（同 vatSys 主窗体收键）：不用先点一下雷达，
    /// 焦点在菜单栏、按钮上或没有焦点时按键命令也有效；焦点在输入框里时不接管。
    /// </summary>
    /// <summary>Quicktext 键（vatSys ShowQuickText）：主窗口设为打开消息区并聚焦输入框。</summary>
    public static Action? QuickTextRequested { get; set; }

    public static void AttachWindowKeys(Window window, AsdView asd) =>
        window.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Handled || e.Source is TextBox || ReferenceEquals(e.Source, asd)) return;
            if (e.Source is Visual v && (v.FindAncestorOfType<MenuBase>(includeSelf: true) is not null || v.FindAncestorOfType<MenuItem>(includeSelf: true) is not null)) return;
            asd.HandleKeyCommand(e);
        }, RoutingStrategies.Bubble);

    public void HandleKeyCommand(KeyEventArgs e)
    {
        e.Handled = true;
        if (PickingVisCenter && e.Key == Key.Escape) EndPickVisCenter(null);
        else if (BrlInteractive && e.Key == Key.Escape)
        {
            if (_activeBrl != null) _brls.Remove(_activeBrl);
            CancelBrlInteraction();
            InvalidateVisual();
        }
        else if (e.Key == Key.Escape && CancelTool()) { }
        else e.Handled = RunCommand(name => KeyCommands.Is(name, e));
    }

    /// <summary>执行 <paramref name="Is"/> 匹配到的命令（键盘和鼠标共用），没有匹配时返回 false。</summary>
    private bool RunCommand(Func<string, bool> Is)
    {
        // 按键命令读 KeyCommands（vatSys Properties.Keys，可在 设置 → 按键 修改）；Recenter 默认 Shift+Del 要先于 Restore（Del）判断
        if (Is("BRL")) BrlKey();
        else if (Is("HideRoutes")) HideAllRoutes(); // 默认 Shift+小键盘 -，要先于 Route（小键盘 -）判断
        else if (Is("Route")) { if (RouteKeyTarget() is { } routeTrack) ToggleRoute(routeTrack); }
        else if (Is("Accept"))
        {
            if ((IsGround ? MMI.SelectedGroundTrack : MMI.SelectedTrack) is { } accept && accept.GetFDR() is { } plan)
                MMI.AcceptJurisdiction(plan);
        }
        else if (Is("Handoff"))
        {
            if ((IsGround ? MMI.SelectedGroundTrack : MMI.SelectedTrack) is { } handoff)
                TagMenus.OpenHandoff(this, handoff);
        }
        else if (Is("Inhibit"))
        {
            // vatSys Inhibit 键：选中航迹的计划抑制（快速标记的去掉标记）
            if (MMI.SelectedTrack is { } inhibit)
            {
                if (inhibit.GetFDR() is { } plan) MMI.Inhibit(plan);
                else if (inhibit.GetQuickTag() is { } tag) RDP.RemoveQuickTag(tag);
                else Errors.Add(new Exception("选中的航迹没有关联的飞行计划或快速标记。"), "抑制");
                InvalidateVisual();
            }
        }
        else if (Is("QuickLook"))
        {
            // vatSys QuickLook 键：有选中航迹时切换它的 IQL，否则切换全部（禁用过滤）
            if (MMI.SelectedTrack is { } look) look.IQL = !look.IQL;
            else MMI.QuicklookAll = !MMI.QuicklookAll;
            InvalidateVisual();
        }
        else if (Is("Recenter"))
        {
            if (!_quickPan && _storedCentre is not null)
            {
                SetDisplayCenter(_storedCentre);
                Status("CEN");
            }
        }
        else if (Is("Store"))
        {
            _storedCentre = _screenCentre;
            _storedRange = _range;
            Status("STO");
            if (_quickPan)
            {
                _quickPan = false;
                EndInteractiveFunction();
            }
            SetDisplayCenter(_storedCentre);
        }
        else if (Is("Restore"))
        {
            if (!_quickPan && _storedRange != -1 && _storedCentre is not null)
            {
                SetDisplayCenter(_storedCentre);
                SetZoom(_storedRange, setExact: true);
                Status("RST");
            }
        }
        else if (Is("RanceDec")) SetZoom(_range * 0.8999999761581421, setExact: false);
        else if (Is("RangeInc")) SetZoom(_range * 1.100000023841858, setExact: false);
        else if (Is("DefaultASD"))
        {
            if (_quickPan)
            {
                _quickPan = false;
                EndInteractiveFunction();
            }
            if (_position is not null)
            {
                SetDisplayCenter(_position.DefaultCenter);
                SetZoom(_position.DefaultRange, setExact: true);
                Status("DEF");
            }
        }
        else if (Is("Offcenter"))
        {
            if (!_quickPan)
            {
                SetDisplayCenter(ConvertScreenToLL(_cursor));
                Status("OFC");
            }
        }
        else if (Is("PanUp")) { if (!_quickPan) PanDisplay(0); }
        else if (Is("PanDown")) { if (!_quickPan) PanDisplay(180); }
        else if (Is("PanLeft")) { if (!_quickPan) PanDisplay(270); }
        else if (Is("PanRight")) { if (!_quickPan) PanDisplay(90); }
        else if (Is("Quicktext") && QuickTextRequested is { } quickText) quickText();
        else if (Is("Find") && FindRequested is { } find) find(this);
        else if (Is("SRP")) { if (!IsGround && MMI.SelectedTrack is { } probe) { probe.ToggleSRP(); MMI.RequestRedraw(); } }
        else if (Is("LATC")) BeginPair(PairTools.ConflictArea);
        else if (Is("TOP")) BeginPair(PairTools.ClosestApproach);
        else if (Is("Reroute")) { if (RouteKeyTarget() is { } reroute) BeginReroute(reroute); }
        else if (Is("DeleteAllLatLong")) ClearLatLongPoints(); // 默认 Shift+F10，先于 F10 判断
        else if (Is("AddLatLong")) AddLatLongPoint();
        else if (Is("TextArea")) AddTextArea();
        else if (Is("ContactMe")) { if (SelectedOf(IsGround) is { } contact) TagMenus.SendContactMe(contact); }
        else return false;
        return true;
    }

    // =====================================================================
    // 绘制
    // =====================================================================

    public override void Render(DrawingContext ctx)
    {
        var bg = vatsys.Profile.Loaded ? C(IsGround ? Colours.Identities.GroundBackground : Colours.Identities.ASDBackground) : Colors.Black;
        ctx.FillRectangle(new SolidColorBrush(bg), new Rect(Bounds.Size));
        if (!vatsys.Profile.Loaded)
        {
            DrawOverlay?.Invoke(this, ctx);
            return;
        }

        EnsureFontMetrics();
        _spots.Clear();

        // 地图层：以画面中心为原点
        using (ctx.PushTransform(Matrix.CreateTranslation(Bounds.Width / 2, Bounds.Height / 2)))
        {
            if (!IsGround && MMI.DynamicInfill)
                PaintMap(ctx, DisplayMaps.DynamicInfill);
            if (!IsGround) PaintMap(ctx, DisplayMaps.DynamicRestrictedAreaInfills);
            var visible = new HashSet<uint>(_visibleMaps);
            foreach (var map in DisplayMaps.Maps)
                if (visible.Contains(map.Id) && map.Category == (IsGround ? MapCategories.Ground : MapCategories.ASD))
                    PaintMap(ctx, map);
            if (!IsGround)
            {
                PaintMap(ctx, DisplayMaps.DynamicRestrictedAreas);
                PaintProbes(ctx);
            }
            PaintTracks(ctx);
            PaintRoutes(ctx);
            PaintVisCenters(ctx);
            PaintBrls(ctx);
            if (!IsGround)
            {
                PaintPairs(ctx);
                PaintReroute(ctx);
            }
            PaintNotes(ctx);
            PaintFound(ctx);
        }

        if (!IsGround)
        {
            if (_scaleMoving)
            {
                _scaleMovingRect = PaintScaleMarker(ctx, _scaleMovingRect, new SolidColorBrush(C(Colours.Identities.DynamicTools)));
                using (ctx.PushRenderOptions(new RenderOptions { EdgeMode = EdgeMode.Aliased }))
                    ctx.DrawRectangle(new Pen(new SolidColorBrush(C(Colours.Identities.DynamicTools))), _scaleMovingRect);
            }
            else if (MMI.ScaleMarker)
            {
                var r = PaintScaleMarker(ctx, _scaleRect, new SolidColorBrush(C(Colours.Identities.StaticTools)));
                if (r.Right > Bounds.Width) r = r.WithX(r.X - (r.Right - Bounds.Width));
                if (r.Bottom > Bounds.Height) r = r.WithY(r.Y - (r.Bottom - Bounds.Height));
                if (r.X < 0) r = r.WithX(0);
                if (r.Y < 0) r = r.WithY(0);
                _scaleRect = r;
            }
            PaintWeather(ctx);
            if (MMI.CompassRose) PaintCompassRose(ctx);
            if (MMI.TerrainHeights) PaintTerrain(ctx);
            if (IsMain ? MMI.ATCList : MMI.ATCList2) PaintAtcList(ctx);
        }
        DrawOverlay?.Invoke(this, ctx);
    }

    private void EnsureFontMetrics()
    {
        var sizes = (MapFontSize, LabelFontSize);
        if (_mapFontWidth > 0 && _fontSizes == sizes) return;
        _fontSizes = sizes;
        _textCache.Clear();
        (double, double) Measure(double size)
        {
            var probe = new FormattedText("_", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, _mapTypeface, size, Brushes.White);
            return (Math.Round(probe.WidthIncludingTrailingWhitespace), Math.Round(probe.Baseline) + 1); // MMI.GetFontHeight：字号 × 上升高度 / em + 1
        }
        (_mapFontWidth, _mapFontHeight) = Measure(sizes.MapFontSize);
        (_labelFontWidth, _labelFontHeight) = Measure(sizes.LabelFontSize);
    }

    private static Color ToAvalonia(System.Drawing.Color c) => Color.FromArgb(c.A, c.R, c.G, c.B);

    /// <summary>配置包颜色（vatsys.Colours，System.Drawing.Color）→ Avalonia 颜色。</summary>
    private static Color C(Colours.Identities id) => ToAvalonia(Colours.GetColour(id));

    private static Color SelectMapColour(Map map)
    {
        if (!string.IsNullOrEmpty(map.CustomColourName)) return ToAvalonia(Colours.GetCustomColour(map.CustomColourName));
        return map.Type switch
        {
            MapTypes.System2 or MapTypes.Flex => C(Colours.Identities.SecondaryMap),
            MapTypes.Local_Private or MapTypes.Global_Private => C(Colours.Identities.UserMap),
            MapTypes.Supervisor or MapTypes.TDA or MapTypes.REST_NTZ_DAIW => C(Colours.Identities.PRDArea),
            MapTypes.Ground_RWY => C(Colours.Identities.GroundRunway),
            MapTypes.Ground_TWY => C(Colours.Identities.GroundTaxiway),
            MapTypes.Ground_APR => C(Colours.Identities.GroundApron),
            MapTypes.Ground_BLD => C(Colours.Identities.GroundBuilding),
            MapTypes.Ground_INF => C(Colours.Identities.GroundOther),
            MapTypes.Filled => C(Colours.Identities.Infill),
            _ => C(Colours.Identities.PrimaryMap),
        };
    }

    /// <summary>可见区域（以中心为原点），四周多留 50 像素，与 RenderParams.ClipRectangle 相同。</summary>
    private Rect ClipRect => new(-Bounds.Width / 2 - 50, -Bounds.Height / 2 - 50, Bounds.Width + 100, Bounds.Height + 100);

    private Rect ClientRect => new(-Bounds.Width / 2, -Bounds.Height / 2, Bounds.Width, Bounds.Height);

    private static Rect SegmentBounds(Point a, Point b) =>
        new((int)Math.Min(a.X, b.X), (int)Math.Min(a.Y, b.Y), (int)Math.Abs(b.X - a.X), (int)Math.Abs(b.Y - a.Y));

    private static bool Intersects(Rect client, Rect r) =>
        r.Left <= client.Right && r.Right >= client.Left && r.Top <= client.Bottom && r.Bottom >= client.Top;

    private void PaintMap(DrawingContext ctx, Map map)
    {
        var colour = SelectMapColour(map);
        var brush = new SolidColorBrush(colour);
        var bgBrush = new SolidColorBrush(C(IsGround ? Colours.Identities.GroundBackground : Colours.Identities.ASDBackground));

        // ---------- 填充（锯齿模式） ----------
        if (map.Infills.Count > 0)
        {
            // 地面显示的填充抗锯齿（vatSys PaintMaps：Ground 用 PerPrimitive）
            using (ctx.PushRenderOptions(new RenderOptions { EdgeMode = IsGround ? EdgeMode.Antialias : EdgeMode.Aliased }))
            {
                IBrush? broken = null;
                foreach (var infill in map.Infills)
                {
                    var geo = new StreamGeometry();
                    using (var g = geo.Open())
                    {
                        g.BeginFigure(ConvertLLToScreen(infill.Points[0]), true);
                        for (var i = 1; i < infill.Points.Count; i++) g.LineTo(ConvertLLToScreen(infill.Points[i]));
                        g.EndFigure(true);
                    }
                    if (infill.Type == Map.InfillTypes.Background)
                        ctx.DrawGeometry(bgBrush, null, geo);
                    else if (!IsGround && infill.Pattern is Map.Patterns.Broken or Map.Patterns.Hash or Map.Patterns.Dashed or Map.Patterns.Dotted)
                        ctx.DrawGeometry(broken ??= CreateBrokenInfillBrush(), null, geo);
                    else
                        ctx.DrawGeometry(brush, null, geo);
                }
            }
        }

        // ---------- 线 ----------
        var client = ClientRect;
        foreach (var line in map.Lines)
        {
            if (line.Pattern == Map.Patterns.None) continue;
            var dashed = line.Pattern == Map.Patterns.Dashed;
            var pen = new Pen(brush, line.Width, line.Pattern switch
            {
                Map.Patterns.Broken => DashDot,
                Map.Patterns.Hash => ShortDash,
                Map.Patterns.Dashed => Dash,
                Map.Patterns.Dotted => Dot,
                _ => null,
            });
            // System 地图的 Dashed 在 vatSys 里用 “地图色 8 + 背景色 8” 的条纹画刷，间隔处会盖住下层
            var gapPen = dashed && map.Type == MapTypes.System ? new Pen(bgBrush, line.Width) : null;

            var prev = ConvertLLToScreen(line.Points[0]);
            for (var j = 1; j < line.Points.Count; j++)
            {
                var cur = ConvertLLToScreen(line.Points[j]);
                if (Intersects(client, SegmentBounds(prev, cur)))
                {
                    if (gapPen is not null) ctx.DrawLine(gapPen, prev, cur);
                    ctx.DrawLine(pen, prev, cur);
                }
                prev = cur;
            }
        }

        // ---------- 跑道与延长中线 ----------
        var thin = new Pen(brush, 1);
        var rwyPen = new Pen(brush, 2.5);
        foreach (var rwy in map.Runways)
        {
            var t1 = ConvertLLToScreen(rwy.Threshold1);
            var t2 = ConvertLLToScreen(rwy.Threshold2);
            if (Intersects(client, SegmentBounds(t1, t2)))
                ctx.DrawLine(rwyPen, t1, t2);
            PaintCentreline(ctx, thin, client, rwy.Threshold1, t1, rwy.ExtendedCentrelineLength1, rwy.ExtendedCentrelineTrack1, rwy.TickInterval1);
            PaintCentreline(ctx, thin, client, rwy.Threshold2, t2, rwy.ExtendedCentrelineLength2, rwy.ExtendedCentrelineTrack2, rwy.TickInterval2);
        }

        // ---------- 符号 ----------
        var clip = ClipRect;
        foreach (var symbol in map.Symbols)
        {
            var v = ConvertLLToScreen(symbol.Location);
            if (clip.Contains(v)) PaintSymbol(ctx, symbol.Type, v, brush, thin);
        }

        // ---------- 标注（与本图已画的标注重叠则跳过） ----------
        var placed = new List<Rect>();
        bool procedure = map.Folder.EndsWith(" PROC", StringComparison.Ordinal);
        foreach (var label in map.Labels)
        {
            var v = ConvertLLToScreen(label.Location);
            if (!clip.Contains(v)) continue;
            // 程序图只有航路点名称，没有符号，补上与航路图相同的三角
            if (procedure) PaintSymbol(ctx, Map.Symbol.Types.HollowTriangle, v, brush, thin);

            var width = _mapFontWidth * label.Name.Length;
            var dx = label.Alignment switch
            {
                Map.Label.Alignments.Center => width / 2,
                Map.Label.Alignments.Right => width,
                _ => 0,
            };
            var dy = label.VerticalAlignment switch
            {
                Map.Label.VerticalAlignments.Top => 0,
                Map.Label.VerticalAlignments.Middle => _mapFontHeight / 2,
                _ => _mapFontHeight,
            };
            Point origin; // 有引线的标注只错开位置，不画引线：密集时像航线，容易看错
            if (!label.Leader)
            {
                origin = new Point(v.X - dx, v.Y - dy);
            }
            else
            {
                var leaderEnd = label.Direction switch
                {
                    Map.Label.Directions.N => new Point(v.X, v.Y - 14),
                    Map.Label.Directions.E => new Point(v.X + 14, v.Y),
                    Map.Label.Directions.SE => new Point(v.X + 10, v.Y + 10),
                    Map.Label.Directions.S => new Point(v.X, v.Y + 14),
                    Map.Label.Directions.SW => new Point(v.X - 10, v.Y + 10),
                    Map.Label.Directions.W => new Point(v.X - 19, v.Y),
                    Map.Label.Directions.NW => new Point(v.X - 15, v.Y - 15),
                    _ => new Point(v.X + 10, v.Y - 10),
                };
                origin = new Point(leaderEnd.X - dx, leaderEnd.Y - dy);
            }

            var box = new Rect(origin.X, origin.Y, width, _mapFontHeight);
            if (placed.Any(r => r.Intersects(box))) continue;
            placed.Add(box);

            var text = MapText(label.Name, colour);
            ctx.DrawText(text, new Point(origin.X, origin.Y + (_mapFontHeight - text.Height) / 2));
            DrawTextBorder(ctx, thin, new Point(origin.X - 1, origin.Y + 1), width + 1, _mapFontHeight, label.Border);
        }
    }

    private void PaintCentreline(DrawingContext ctx, Pen pen, Rect client, Coordinate threshold, Point t, int length, double track, int tick)
    {
        if (length <= 0) return;
        var end = ConvertLLToScreen(Conversions.CalculateLLFromBearingRange(threshold, length, track));
        if (!Intersects(client, SegmentBounds(t, end))) return;
        ctx.DrawLine(pen, t, end);
        if (tick <= 0) return;
        var a = Conversions.DegreesToRadians(track) + _rotation;
        var off = new Vector(6.0 * Math.Cos(a), 6.0 * Math.Sin(a));
        for (var k = tick; k <= length; k += tick)
        {
            var p = ConvertLLToScreen(Conversions.CalculateLLFromBearingRange(threshold, k, track));
            ctx.DrawLine(pen, p + off, p - off);
        }
    }

    private static void DrawTextBorder(DrawingContext ctx, Pen pen, Point xy, double width, double height, BorderFlags border)
    {
        if (border == BorderFlags.None) return;
        using var _ = ctx.PushRenderOptions(new RenderOptions { EdgeMode = EdgeMode.Aliased });
        if (border == BorderFlags.All)
        {
            ctx.DrawRectangle(pen, new Rect(xy.X, xy.Y, width, height));
            return;
        }
        if (border.HasFlag(BorderFlags.Left)) ctx.DrawLine(pen, xy, new Point(xy.X, xy.Y + height));
        if (border.HasFlag(BorderFlags.Right)) ctx.DrawLine(pen, new Point(xy.X + width, xy.Y), new Point(xy.X + width, xy.Y + height));
        if (border.HasFlag(BorderFlags.Top)) ctx.DrawLine(pen, xy, new Point(xy.X + width, xy.Y));
        if (border.HasFlag(BorderFlags.Bottom)) ctx.DrawLine(pen, new Point(xy.X, xy.Y + height), new Point(xy.X + width, xy.Y + height));
    }

    private FormattedText MapText(string s, Color colour, double size = 0)
    {
        if (size == 0) size = _fontSizes.Map;
        if (!_textCache.TryGetValue((s, colour, size), out var t))
            _textCache[(s, colour, size)] = t = new FormattedText(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                _mapTypeface, size, new SolidColorBrush(colour));
        return t;
    }

    /// <summary>Broken 等图案填充：8×8 棋盘格（背景色底 + 填充色 4×4 方块），与 vatSys infillBrokenBrush 相同。</summary>
    private static IBrush CreateBrokenInfillBrush()
    {
        var fill = new SolidColorBrush(C(Colours.Identities.Infill));
        var group = new DrawingGroup();
        group.Children.Add(new GeometryDrawing { Brush = new SolidColorBrush(C(Colours.Identities.ASDBackground)), Geometry = new RectangleGeometry(new Rect(0, 0, 8, 8)) });
        group.Children.Add(new GeometryDrawing { Brush = fill, Geometry = new RectangleGeometry(new Rect(0, 0, 4, 4)) });
        group.Children.Add(new GeometryDrawing { Brush = fill, Geometry = new RectangleGeometry(new Rect(4, 4, 4, 4)) });
        return new DrawingBrush(group)
        {
            TileMode = TileMode.Tile,
            Stretch = Stretch.None,
            DestinationRect = new RelativeRect(0, 0, 8, 8, RelativeUnit.Absolute),
        };
    }

    // ---------- 地图符号（几何形状与 vatSys CreateDeviceIndResoures / CreateSymbolOpacityBitmaps 一致） ----------

    private static readonly Point[] Triangle = [new(0, -4), new(4, 3), new(-4, 3)];
    private static readonly Point[] Star = [new(0, 8), new(2, 2), new(8, 0), new(2, -2), new(0, -8), new(-2, -2), new(-8, 0), new(-2, 2)];
    private static readonly Point[] Maltese =
        [new(-3, 7), new(3, 7), new(1, 1), new(7, 3), new(7, -3), new(1, -1), new(3, -7), new(-3, -7), new(-1, -1), new(-7, -3), new(-7, 3), new(-1, 1)];
    private static readonly Point[] Hexagon = [new(3, -5), new(-3, -5), new(-6, 0), new(-3, 5), new(3, 5), new(6, 0)];

    private static Geometry Poly(Point[] pts, Point at)
    {
        var geo = new StreamGeometry();
        using var g = geo.Open();
        g.BeginFigure(pts[0] + at, true);
        foreach (var p in pts.Skip(1)) g.LineTo(p + at);
        g.EndFigure(true);
        return geo;
    }

    private static void PaintSymbol(DrawingContext ctx, Map.Symbol.Types type, Point at, IBrush brush, Pen pen)
    {
        switch (type)
        {
            case Map.Symbol.Types.SolidTriangle:
                ctx.DrawGeometry(brush, pen, Poly(Triangle, at));
                break;
            case Map.Symbol.Types.HollowTriangle:
                ctx.DrawGeometry(null, pen, Poly(Triangle, at));
                break;
            case Map.Symbol.Types.SolidTriangleWithBorder:
                ctx.DrawGeometry(brush, null, Poly(Triangle, at));
                ctx.DrawRectangle(pen, new Rect(at.X - 4, at.Y - 4, 8, 7));
                break;
            case Map.Symbol.Types.HollowTriangleWithBorder:
                ctx.DrawGeometry(null, pen, Poly(Triangle, at));
                ctx.DrawRectangle(pen, new Rect(at.X - 4, at.Y - 4, 8, 7));
                break;
            case Map.Symbol.Types.SolidSquare:
                ctx.FillRectangle(brush, new Rect(at.X - 4, at.Y - 4, 8, 8));
                break;
            case Map.Symbol.Types.HollowSquare:
                ctx.DrawRectangle(pen, new Rect(at.X - 3, at.Y - 3, 6, 6));
                break;
            case Map.Symbol.Types.SolidStar:
                ctx.DrawGeometry(brush, pen, Poly(Star, at));
                break;
            case Map.Symbol.Types.HollowStar:
                ctx.DrawGeometry(null, pen, Poly(Star, at));
                break;
            case Map.Symbol.Types.MalteseCross:
                ctx.DrawGeometry(brush, null, Poly(Maltese, at));
                break;
            case Map.Symbol.Types.Circle:
                ctx.DrawEllipse(null, pen, at, 6, 6);
                break;
            case Map.Symbol.Types.DashedCircle:
                ctx.DrawEllipse(null, new Pen(brush, 1, Dash), at, 6, 6);
                break;
            case Map.Symbol.Types.DotFillCircle:
                ctx.DrawEllipse(null, pen, at, 2, 2);
                var dotted = new Pen(brush, 0.5, Dot);
                for (var r = 3; r <= 7; r++) ctx.DrawEllipse(null, dotted, at, r, r);
                break;
            case Map.Symbol.Types.Reticle:
                ctx.DrawLine(pen, at + new Point(0, 5), at + new Point(0, 8));
                ctx.DrawLine(pen, at + new Point(5, 0), at + new Point(8, 0));
                ctx.DrawLine(pen, at + new Point(0, -5), at + new Point(0, -8));
                ctx.DrawLine(pen, at + new Point(-5, 0), at + new Point(-8, 0));
                ctx.DrawEllipse(null, pen, at, 6, 6);
                break;
            case Map.Symbol.Types.Hexagon:
                ctx.DrawGeometry(null, pen, Poly(Hexagon, at));
                break;
        }
    }

    /// <summary>比例尺：横 6 海里、竖 10 海里的十字，每海里一个刻度（vatSys PaintScaleMarker）。</summary>
    /// <returns>按当前范围算出大小后的比例尺区域（也是右键 / 中键的命中区域）。</returns>
    private Rect PaintScaleMarker(DrawingContext ctx, Rect at, IBrush brush)
    {
        if (_range <= 0) return at;
        var perNm = Bounds.Width / _range;
        var w = Math.Max(1, (int)Math.Round(6.0 * perNm));
        var h = Math.Max(1, (int)Math.Round(10.0 * perNm));
        var s = new Rect(at.X, at.Y, w + 1, h + 1);
        var pen = new Pen(brush, 1);
        var tickPen = new Pen(brush, 1.5);
        var left = new Point(s.X, s.Y + h / 2);
        var top = new Point(s.X + w / 2, s.Y);
        ctx.DrawLine(pen, left, new Point(s.X + w, left.Y));
        ctx.DrawLine(pen, top, new Point(top.X, s.Y + h));
        var tick = (int)Math.Round(perNm * 0.25);
        if (w > 5)
            for (var i = 0; i <= 6; i++)
            {
                var x = left.X + (int)Math.Round(perNm * i);
                ctx.DrawLine(tickPen, new Point(x, left.Y - tick), new Point(x, left.Y + tick));
            }
        if (h > 10)
            for (var j = 0; j <= 10; j++)
            {
                var y = top.Y + (int)Math.Round(perNm * j);
                ctx.DrawLine(tickPen, new Point(top.X - tick, y), new Point(top.X + tick, y));
            }
        return s;
    }
}
