using System;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace VATSYSControls;

public class Slider : TrackBar
{
	public struct PAINTSTRUCT
	{
		private IntPtr hdc;

		public bool fErase;

		public Rectangle rcPaint;

		public bool fRestore;

		public bool fIncUpdate;

		[MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)]
		public byte[] rgbReserved;
	}

	private uint WM_PAINT = 15u;

	private int publishedValue = -1;

	private Color foreColor = Color.Aqua;

	private Color fontColor = Color.Aqua;

	private Font font = SystemFonts.DefaultFont;

	private bool customPaintText;

	private IContainer components;

	public new Color ForeColor
	{
		get
		{
			return foreColor;
		}
		set
		{
			foreColor = value;
			Invalidate();
		}
	}

	public Color FontColor
	{
		get
		{
			return fontColor;
		}
		set
		{
			fontColor = value;
			Invalidate();
		}
	}

	public new Font Font
	{
		get
		{
			return font;
		}
		set
		{
			font = value;
			Invalidate();
		}
	}

	[Browsable(false)]
	public new Orientation Orientation => base.Orientation;

	[Browsable(false)]
	[DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
	public new TickStyle TickStyle => base.TickStyle;

	public bool CustomPaintText
	{
		get
		{
			return customPaintText;
		}
		set
		{
			customPaintText = value;
			Invalidate();
		}
	}

	public event PaintEventHandler PaintText;

	[DllImport("user32.dll")]
	public static extern IntPtr BeginPaint(IntPtr hWnd, ref PAINTSTRUCT lpPaintStruct);

	[DllImport("user32.dll")]
	public static extern int EndPaint(IntPtr hWnd, ref PAINTSTRUCT lpPaintStruct);

	public Slider()
	{
		InitializeComponent();
		SetStyle(ControlStyles.AllPaintingInWmPaint, value: true);
		base.Orientation = Orientation.Horizontal;
		base.TickStyle = TickStyle.Both;
	}

	protected override void OnValueChanged(EventArgs e)
	{
		base.OnValueChanged(e);
		publishedValue = base.Value;
	}

	protected override void WndProc(ref Message m)
	{
		if (m.Msg == WM_PAINT)
		{
			PAINTSTRUCT lpPaintStruct = default(PAINTSTRUCT);
			BeginPaint(m.HWnd, ref lpPaintStruct);
			using (Graphics targetGraphics = Graphics.FromHwndInternal(m.HWnd))
			{
				BufferedGraphics bufferedGraphics = BufferedGraphicsManager.Current.Allocate(targetGraphics, base.ClientRectangle);
				CustomPaint(new PaintEventArgs(bufferedGraphics.Graphics, base.ClientRectangle));
				bufferedGraphics.Render();
				bufferedGraphics.Dispose();
			}
			EndPaint(m.HWnd, ref lpPaintStruct);
			if (publishedValue != base.Value)
			{
				OnScroll(new EventArgs());
				OnValueChanged(new EventArgs());
			}
		}
		else
		{
			base.WndProc(ref m);
		}
	}

	protected void CustomPaint(PaintEventArgs e)
	{
		e.Graphics.Clear(BackColor);
		e.Graphics.PixelOffsetMode = PixelOffsetMode.Half;
		Rectangle rectangle = new Rectangle(12, base.ClientRectangle.Height / 2 - 2, base.ClientRectangle.Width - 24, 5);
		using SolidBrush brush = new SolidBrush(foreColor);
		e.Graphics.FillRectangle(brush, rectangle);
		ControlPaint.DrawBorder3D(e.Graphics, rectangle, Border3DStyle.Sunken);
		using (SolidBrush brush2 = new SolidBrush(fontColor))
		{
			StringFormat stringFormat = new StringFormat();
			stringFormat.Alignment = StringAlignment.Center;
			Rectangle rectangle2 = new Rectangle(rectangle.Left + 2, rectangle.Bottom + 7, rectangle.Width - 2, font.Height);
			if (!customPaintText)
			{
				e.Graphics.DrawString(base.Value.ToString(), font, brush2, rectangle2, stringFormat);
			}
			else if (this.PaintText != null)
			{
				this.PaintText(this, new PaintEventArgs(e.Graphics, rectangle2));
			}
		}
		double num = (double)base.Value / (double)base.Maximum;
		Point point = new Point((int)(num * (double)rectangle.Width) + rectangle.Left, base.ClientRectangle.Height / 2);
		Rectangle rectangle3 = new Rectangle(point.X - 6, point.Y - 12, 10, 20);
		e.Graphics.FillRectangle(brush, rectangle3);
		ControlPaint.DrawBorder3D(e.Graphics, rectangle3, Border3DStyle.Raised);
	}

	protected override void Dispose(bool disposing)
	{
		if (disposing && components != null)
		{
			components.Dispose();
		}
		base.Dispose(disposing);
	}

	private void InitializeComponent()
	{
		this.components = new System.ComponentModel.Container();
	}
}
