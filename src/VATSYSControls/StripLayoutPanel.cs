using System.Drawing;
using System.Windows.Forms;

namespace VATSYSControls;

public class StripLayoutPanel : TableLayoutPanel
{
	protected override void OnPaint(PaintEventArgs pe)
	{
		base.OnPaint(pe);
		PaintBorder(pe.Graphics, ForeColor, base.ClientRectangle);
	}

	private void PaintBorder(Graphics g, Color BorderColour, Rectangle Area)
	{
		ControlPaint.DrawBorder(g, Area, BorderColour, 2, ButtonBorderStyle.Solid, BorderColour, 2, ButtonBorderStyle.Solid, BorderColour, 2, ButtonBorderStyle.Solid, BorderColour, 2, ButtonBorderStyle.Solid);
	}
}
