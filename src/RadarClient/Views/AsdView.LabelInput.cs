using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using vatsys;
using vatsys.Plugin;
using Spot = vatsys.MMI.ClickspotTypes;

namespace RadarClient.Views;

public partial class AsdView
{
    /// <summary>鼠标最后所在的屏幕位置（按键打开的菜单放在这里）。</summary>
    internal PixelPoint PointerScreenPosition => this.PointToScreen(_cursor);

    private void CancelLabelMove()
    {
        _movingLabel = null;
        EndInteractiveFunction();
        InvalidateVisual();
    }
    private bool StartTagInteraction(PointerPressedEventArgs e, PointerUpdateKind kind, Point p)
    {
        if (_movingLabel is { } t)
        {
            if (kind == PointerUpdateKind.RightButtonPressed)
            {
                MoveTag(p);
                if (IsGround) (t.ASMGCSLabelDirection, t.ASMGCSLabelLeaderLength) = _preview;
                else (t.ASDLabelDirection, t.ASDLabelLeaderLength) = _preview;
                MMI.RequestRedraw();
            }
            else if (kind != PointerUpdateKind.MiddleButtonPressed) return false;
            CancelLabelMove();
            e.Handled = true;
            return true;
        }
        if (HitScaleMarker(p)) return false;
        bool handled = kind switch
        {
            PointerUpdateKind.LeftButtonPressed => RunLabelAction(p, CustomLabelItemMouseButton.Left),
            PointerUpdateKind.MiddleButtonPressed => RunLabelAction(p, CustomLabelItemMouseButton.Middle),
            _ => false // 普通右键由释放时的平移阈值仲裁。
        };
        if (handled) e.Handled = true;
        return handled;
    }
    private bool MoveTag(Point p)
    {
        if (_movingLabel == null) return false;
        var origin = ProjectLocation(_movingLabel.GetLocation());
        double angle = Math.Atan2(p.Y - origin.Y, p.X - origin.X);
        _preview = (((int)Math.Round(angle * 8 / Math.PI) + 16) % 16,
            Math.Clamp((int)Math.Round((Point.Distance(origin, p) - 5) / 35), 0, 2));
        InvalidateVisual();
        return true;
    }
    private void OpenTagMenu(Point p) => RunLabelAction(p, CustomLabelItemMouseButton.Right);

    private bool RunLabelAction(Point p, CustomLabelItemMouseButton button)
    {
        var local = new Point(p.X - Bounds.Width / 2, p.Y - Bounds.Height / 2);
        foreach (var hit in _hits.AsEnumerable().Reverse())
        {
            if (!hit.Bounds.Contains(local) || !Traffic.Tracks.Contains(hit.Track)) continue;
            // 点一下移交后（后管辖）仍在闪的航迹或标牌 = 确认，停止闪烁；点击原有的功能照常执行。
            if (hit.Track.State == MMI.HMIStates.PostJurisdiction && !hit.Track.FlashAcknowledged)
            {
                hit.Track.FlashAcknowledged = true;
                InvalidateVisual();
            }
            var f = hit.Field;
            var action = button switch
            {
                CustomLabelItemMouseButton.Left => f?.LeftClick ?? Spot.Track_Select,
                CustomLabelItemMouseButton.Right => f?.RightClick ?? Spot.Label_Move,
                _ => f?.MiddleClick ?? (IsGround ? Spot.Null : Spot.Track_IQL)
            };
            LabelClick.Set(this, this.PointToScreen(p));
            if (hit.Custom?.Click(button, action == Spot.Null ? Spot.Label_Custom_Item : action, hit.Track) == true) return true;
            if (action == Spot.Null) continue;
            var t = hit.Track;
            switch (action)
            {
                case Spot.Track_Select when PickPair(t): break;
                case Spot.Track_Select:
                    if (IsGround) MMI.SelectOrDeselectGroundTrack(t); else MMI.SelectOrDeselectTrack(t);
                    break;
                case Spot.Track_IQL: t.IQL = !t.IQL; break;
                case Spot.Label_CPrompt: t.CPrompt = !t.CPrompt; break;
                case Spot.Label_Extend_Toggle: t.ManualExtend = !t.ManualExtend; break;
                case Spot.Label_NewCFL_Toggle: t.NewCFL = !t.NewCFL; break;
                case Spot.Label_CPDLC_Message_Toggle: t.CPDLCMessageToggle = !t.CPDLCMessageToggle; break;
                case Spot.Label_Toggle or Spot.Label_Toggle_1 or Spot.Label_Toggle_2 or Spot.Label_Toggle_3:
                    string? key = button switch
                    {
                        CustomLabelItemMouseButton.Left => f?.ToggleLineIdLeftClick,
                        CustomLabelItemMouseButton.Right => f?.ToggleLineIdRightClick,
                        _ => f?.ToggleLineIdMiddleClick
                    };
                    if (!string.IsNullOrEmpty(key)) t.LabelLineToggles[key] = !t.LabelLineToggles.GetValueOrDefault(key);
                    break;
                case Spot.Label_Move:
                    if (!(IsGround ? t.HasASMGCSLabel : t.HasASDLabel)) continue;
                    _movingLabel = t;
                    _preview = Orientation(t);
                    BeginInteractiveFunction();
                    break;
                default:
                    // 呼号 → 航空器菜单（移交 / 接受），CFL / PRL / 绕飞 / SAR / 跑道 / 操作信息 → vatSys 对应菜单。
                    var field = new Rect(hit.Bounds.X + Bounds.Width / 2, hit.Bounds.Y + Bounds.Height / 2, hit.Bounds.Width, hit.Bounds.Height);
                    if (!TagMenus.Run(this, this.PointToScreen(p), t, action, IsGround, field)) continue;
                    break;
            }
            MMI.RequestRedraw(); InvalidateVisual();
            return true;
        }
        return false;
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        _rightPending = null;
        if (_rightPanning) { _rightPanning = false; EndInteractiveFunction(); }
        if (_quickPan) EndQuickPan();
    }
}
