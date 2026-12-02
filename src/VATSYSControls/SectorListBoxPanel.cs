using System.Windows.Forms;

namespace VATSYSControls;

public class SectorListBoxPanel : FlowLayoutPanel
{
	public SectorListBoxPanel()
	{
		SetStyle(ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, value: true);
	}

	protected override void OnPaint(PaintEventArgs pe)
	{
		base.OnPaint(pe);
		ControlPaint.DrawBorder3D(pe.Graphics, base.ClientRectangle, Border3DStyle.SunkenInner);
	}
}
