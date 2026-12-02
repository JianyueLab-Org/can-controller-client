using System;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace VATSYSControls;

public class ScrollBar : Control
{
	protected int prefHeight = 10;

	protected int actHeight = 10;

	protected int moChange = 1;

	protected int moValue;

	private int nClickPoint;

	protected int moThumbTop;

	protected bool moAutoSize;

	private bool moThumbDown;

	private bool moThumbDragging;

	private DateTime moThumbDraggingLastUpdate = DateTime.MinValue;

	private Rectangle TopScrollButton;

	private Rectangle BottomScrollButton;

	private Rectangle ThumbButton;

	private bool UpIsDown;

	private bool DownIsDown;

	private int ArrowHeight = 10;

	private int GraphicInset = 4;

	private bool PaintedFired;

	private ScrollOrientation orientation = ScrollOrientation.VerticalScroll;

	public ScrollOrientation Orientation
	{
		get
		{
			return orientation;
		}
		set
		{
			orientation = value;
			Invalidate();
		}
	}

	public int PreferredHeight
	{
		get
		{
			return prefHeight;
		}
		set
		{
			prefHeight = value;
			Value = moValue;
			Invalidate();
		}
	}

	public int ActualHeight
	{
		get
		{
			return actHeight;
		}
		set
		{
			actHeight = value;
			Value = moValue;
			Invalidate();
		}
	}

	public int Maximum
	{
		get
		{
			if (prefHeight - actHeight >= 0)
			{
				return prefHeight - actHeight;
			}
			return 0;
		}
	}

	[EditorBrowsable(EditorBrowsableState.Always)]
	[Browsable(true)]
	[DefaultValue(false)]
	[Category("Behavior")]
	[Description("SmallChange")]
	public int Change
	{
		get
		{
			return moChange;
		}
		set
		{
			moChange = value;
			Invalidate();
		}
	}

	[EditorBrowsable(EditorBrowsableState.Always)]
	[Browsable(true)]
	[DefaultValue(false)]
	[Category("Behavior")]
	[Description("Value")]
	public int Value
	{
		get
		{
			return moValue;
		}
		set
		{
			moValue = value;
			if (moValue < 0)
			{
				moValue = 0;
			}
			else if (moValue > Maximum)
			{
				moValue = Maximum;
			}
			DoLayout();
			int trackHeight = GetTrackHeight();
			int thumbHeight = GetThumbHeight();
			int num = trackHeight - thumbHeight;
			float num2 = 0f;
			if (Maximum != 0)
			{
				num2 = (float)moValue / (float)Maximum;
			}
			if (num2 > 1f)
			{
				num2 = 1f;
			}
			float num3 = num2 * (float)num;
			if (num3 < 0f)
			{
				moThumbTop = 0;
			}
			else
			{
				moThumbTop = (int)num3;
			}
			Invalidate();
			if (this.Scroll != null)
			{
				this.Scroll(this, new EventArgs());
			}
		}
	}

	public float PercentageValue
	{
		get
		{
			float num = 0f;
			if (Maximum != 0)
			{
				num = (float)moValue / (float)Maximum;
			}
			if (num > 1f)
			{
				num = 1f;
			}
			return num;
		}
		set
		{
			Value = (int)Math.Round((float)Maximum * value);
		}
	}

	public event EventHandler Scroll;

	public event EventHandler Scrolling;

	public event EventHandler Painted;

	private int GetTrackHeight()
	{
		return orientation switch
		{
			ScrollOrientation.HorizontalScroll => BottomScrollButton.Left - TopScrollButton.Right - GraphicInset, 
			ScrollOrientation.VerticalScroll => BottomScrollButton.Top - TopScrollButton.Bottom - GraphicInset, 
			_ => 0, 
		};
	}

	public int GetThumbHeight()
	{
		int trackHeight = GetTrackHeight();
		if (Maximum == 0)
		{
			return trackHeight;
		}
		int num = (int)((float)actHeight / (float)prefHeight * (float)trackHeight);
		if (num > trackHeight)
		{
			num = trackHeight;
		}
		if (num < 5)
		{
			num = 5;
		}
		return num;
	}

	public ScrollBar()
	{
		SetStyle(ControlStyles.ResizeRedraw, value: true);
		SetStyle(ControlStyles.AllPaintingInWmPaint, value: true);
		SetStyle(ControlStyles.DoubleBuffer, value: true);
		base.MinimumSize = new Size(TopScrollButton.Width, TopScrollButton.Height + BottomScrollButton.Height + GetThumbHeight());
		base.MouseDown += CustomScrollbar_MouseDown;
		base.MouseUp += CustomScrollbar_MouseUp;
	}

	private void DoLayout()
	{
		if (orientation == ScrollOrientation.VerticalScroll)
		{
			ArrowHeight = base.Width - 2 * GraphicInset;
			TopScrollButton = new Rectangle(GraphicInset, GraphicInset, ArrowHeight, ArrowHeight);
			BottomScrollButton = new Rectangle(GraphicInset, base.ClientRectangle.Bottom - GraphicInset - ArrowHeight, ArrowHeight, ArrowHeight);
			int thumbHeight = GetThumbHeight();
			int num = TopScrollButton.Bottom + moThumbTop + GraphicInset / 2;
			ThumbButton = new Rectangle(GraphicInset, num, ArrowHeight, thumbHeight);
		}
		else if (orientation == ScrollOrientation.HorizontalScroll)
		{
			ArrowHeight = base.Height - 2 * GraphicInset;
			TopScrollButton = new Rectangle(GraphicInset, GraphicInset, ArrowHeight, ArrowHeight);
			BottomScrollButton = new Rectangle(base.ClientRectangle.Right - GraphicInset - ArrowHeight, GraphicInset, ArrowHeight, ArrowHeight);
			int thumbHeight2 = GetThumbHeight();
			int num2 = TopScrollButton.Right + moThumbTop + GraphicInset / 2;
			ThumbButton = new Rectangle(num2, GraphicInset, thumbHeight2, ArrowHeight);
		}
	}

	protected override void OnPaint(PaintEventArgs pe)
	{
		DoLayout();
		if (base.Enabled)
		{
			pe.Graphics.Clear(BackColor);
		}
		else
		{
			pe.Graphics.Clear(ForeColor);
		}
		ControlPaint.DrawBorder3D(pe.Graphics, DisplayRectangle, Border3DStyle.Sunken);
		if (orientation == ScrollOrientation.VerticalScroll)
		{
			if (UpIsDown)
			{
				PaintSrollButton(pe.Graphics, TopScrollButton, ScrollButton.Up, ButtonState.Pushed);
			}
			else
			{
				PaintSrollButton(pe.Graphics, TopScrollButton, ScrollButton.Up, ButtonState.Normal);
			}
			if (DownIsDown)
			{
				PaintSrollButton(pe.Graphics, BottomScrollButton, ScrollButton.Down, ButtonState.Pushed);
			}
			else
			{
				PaintSrollButton(pe.Graphics, BottomScrollButton, ScrollButton.Down, ButtonState.Normal);
			}
			using SolidBrush brush = new SolidBrush(ForeColor);
			pe.Graphics.FillRectangle(brush, ThumbButton);
			ControlPaint.DrawBorder3D(pe.Graphics, ThumbButton, Border3DStyle.Raised);
		}
		else if (orientation == ScrollOrientation.HorizontalScroll)
		{
			if (UpIsDown)
			{
				PaintSrollButton(pe.Graphics, TopScrollButton, ScrollButton.Left, ButtonState.Pushed);
			}
			else
			{
				PaintSrollButton(pe.Graphics, TopScrollButton, ScrollButton.Left, ButtonState.Normal);
			}
			if (DownIsDown)
			{
				PaintSrollButton(pe.Graphics, BottomScrollButton, ScrollButton.Right, ButtonState.Pushed);
			}
			else
			{
				PaintSrollButton(pe.Graphics, BottomScrollButton, ScrollButton.Right, ButtonState.Normal);
			}
			using SolidBrush brush2 = new SolidBrush(ForeColor);
			pe.Graphics.FillRectangle(brush2, ThumbButton);
			ControlPaint.DrawBorder3D(pe.Graphics, ThumbButton, Border3DStyle.Raised);
		}
		if (!PaintedFired && this.Painted != null)
		{
			PaintedFired = true;
			this.Painted(this, new EventArgs());
		}
	}

	private void PaintSrollButton(Graphics g, Rectangle area, ScrollButton type, ButtonState state)
	{
		if (area.Width % 2 != 0)
		{
			area.Inflate(-1, -1);
		}
		g.InterpolationMode = InterpolationMode.NearestNeighbor;
		using SolidBrush brush = new SolidBrush(ForeColor);
		using Pen pen = new Pen(ControlPaint.LightLight(ForeColor), 2f);
		using Pen pen2 = new Pen(ControlPaint.Dark(ForeColor), 2f);
		Point[] array = new Point[3];
		switch (type)
		{
		case ScrollButton.Up:
			array[0] = new Point(area.Left + area.Width / 2, area.Top);
			array[1] = new Point(area.Right, area.Bottom);
			array[2] = new Point(area.Left, area.Bottom);
			break;
		case ScrollButton.Down:
			array[0] = new Point(area.Left + area.Width / 2, area.Bottom);
			array[1] = new Point(area.Right, area.Top);
			array[2] = new Point(area.Left, area.Top);
			break;
		case ScrollButton.Left:
			array[0] = new Point(area.Right, area.Bottom);
			array[1] = new Point(area.Right, area.Top);
			array[2] = new Point(area.Left, area.Top + area.Height / 2);
			break;
		case ScrollButton.Right:
			array[0] = new Point(area.Left, area.Bottom);
			array[1] = new Point(area.Left, area.Top);
			array[2] = new Point(area.Right, area.Top + area.Height / 2);
			break;
		default:
			array[0] = new Point(area.Left + area.Width / 2, area.Top);
			array[1] = new Point(area.Right, area.Bottom);
			array[2] = new Point(area.Left, area.Bottom);
			break;
		}
		g.FillPolygon(brush, array);
		switch (state)
		{
		case ButtonState.Normal:
			g.DrawLine(pen, array[2], array[0]);
			g.DrawLine(pen, array[2], array[1]);
			g.DrawLine(pen2, array[1], array[0]);
			break;
		default:
			g.DrawLine(pen, array[1], array[0]);
			g.DrawLine(pen2, array[2], array[0]);
			g.DrawLine(pen2, array[2], array[1]);
			break;
		case ButtonState.Inactive:
		case ButtonState.Flat:
			break;
		}
	}

	private void CustomScrollbar_MouseDown(object sender, MouseEventArgs e)
	{
		Point pt = PointToClient(Cursor.Position);
		GetTrackHeight();
		GetThumbHeight();
		int num = moThumbTop;
		num = ((orientation != ScrollOrientation.VerticalScroll) ? (num + TopScrollButton.Width) : (num + TopScrollButton.Height));
		if (ThumbButton.Contains(pt))
		{
			if (orientation == ScrollOrientation.VerticalScroll)
			{
				nClickPoint = pt.Y - num;
			}
			else
			{
				nClickPoint = pt.X - num;
			}
			moThumbDown = true;
		}
		else if (TopScrollButton.Contains(pt))
		{
			UpIsDown = true;
			if (moValue - Change < 0)
			{
				Value = 0;
			}
			else
			{
				Value = moValue - Change;
			}
			Invalidate();
		}
		else if (BottomScrollButton.Contains(pt))
		{
			DownIsDown = true;
			if (moValue + Change >= Maximum)
			{
				Value = Maximum;
			}
			else
			{
				Value = moValue + Change;
			}
			Invalidate();
		}
		else if (e.Button == MouseButtons.Middle)
		{
			if (orientation == ScrollOrientation.HorizontalScroll)
			{
				MoveThumb(e.X);
			}
			else
			{
				MoveThumb(e.Y);
			}
			if (this.Scrolling != null)
			{
				this.Scrolling(this, new EventArgs());
			}
			moThumbDown = true;
		}
		else if (pt.Y > ThumbButton.Bottom)
		{
			if (moValue + Change >= Maximum)
			{
				Value = Maximum;
			}
			else
			{
				Value = moValue + Change;
			}
			Invalidate();
		}
		else if (pt.Y < ThumbButton.Top)
		{
			if (moValue - Change < 0)
			{
				Value = 0;
			}
			else
			{
				Value = moValue - Change;
			}
			Invalidate();
		}
	}

	private void CustomScrollbar_MouseUp(object sender, MouseEventArgs e)
	{
		moThumbDown = false;
		DownIsDown = false;
		UpIsDown = false;
		if (moThumbDragging)
		{
			moThumbDragging = false;
			if (this.Scroll != null)
			{
				this.Scroll(this, new EventArgs());
			}
		}
		Invalidate();
	}

	private void MoveThumb(int y)
	{
		int maximum = Maximum;
		int trackHeight = GetTrackHeight();
		int thumbHeight = GetThumbHeight();
		int num = nClickPoint;
		int num2 = trackHeight - thumbHeight;
		if (maximum > 0 && num2 > 0)
		{
			int num3 = TopScrollButton.Height;
			if (orientation == ScrollOrientation.HorizontalScroll)
			{
				num3 = TopScrollButton.Width;
			}
			int num4 = y - (num3 + num);
			if (num4 < 0)
			{
				num4 = (moThumbTop = 0);
			}
			else if (num4 > num2)
			{
				num4 = (moThumbTop = num2);
			}
			else
			{
				moThumbTop = y - (num3 + num);
			}
			float num5 = (float)moThumbTop / (float)num2 * (float)Maximum;
			moValue = (int)num5;
		}
		Invalidate();
	}

	protected override void OnMouseMove(MouseEventArgs e)
	{
		base.OnMouseMove(e);
		if (moThumbDown)
		{
			moThumbDragging = true;
		}
		if (!((DateTime.UtcNow - moThumbDraggingLastUpdate).TotalMilliseconds < 25.0))
		{
			int num = ((orientation == ScrollOrientation.HorizontalScroll) ? e.X : e.Y);
			if (moThumbDragging)
			{
				MoveThumb(num);
				this.Scrolling?.Invoke(this, new EventArgs());
			}
			moThumbDraggingLastUpdate = DateTime.UtcNow;
		}
	}
}
