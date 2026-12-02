using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace VATSYSControls;

public class StripLabel : Label
{
	private delegate void TextCallback();

	private const int WM_SETREDRAW = 11;

	private bool swapped;

	private bool clicked;

	private bool clickable = true;

	private int maxlength = -1;

	private Color disabledColor;

	private bool swappedWhenClicked;

	public bool Clickable
	{
		get
		{
			return clickable;
		}
		set
		{
			clickable = value;
		}
	}

	public int MaxLength
	{
		get
		{
			return maxlength;
		}
		set
		{
			maxlength = value;
		}
	}

	public bool InverseColour => swapped;

	public Color DisabledColour
	{
		get
		{
			return disabledColor;
		}
		set
		{
			disabledColor = value;
		}
	}

	public StripLabel()
	{
		base.TextChanged += StripLabel_TextChanged;
		base.MouseDown += StripLabel_MouseDown;
		base.MouseUp += StripLabel_MouseUp;
		base.MouseLeave += StripLabel_MouseLeave;
		base.LostFocus += StripLabel_LostFocus;
		base.Leave += StripLabel_Leave;
		base.MouseCaptureChanged += StripLabel_MouseCaptureChanged;
		DoubleBuffered = true;
	}

	private void StripLabel_MouseCaptureChanged(object sender, EventArgs e)
	{
		StopClick();
	}

	private void StripLabel_Leave(object sender, EventArgs e)
	{
		StopClick();
	}

	private void StripLabel_LostFocus(object sender, EventArgs e)
	{
		StopClick();
	}

	private void StripLabel_MouseLeave(object sender, EventArgs e)
	{
		StopClick();
	}

	private void StripLabel_MouseUp(object sender, MouseEventArgs e)
	{
		StopClick();
	}

	private void StripLabel_MouseDown(object sender, MouseEventArgs e)
	{
		if (clickable && !clicked)
		{
			clicked = true;
			swappedWhenClicked = swapped;
			SwapColours();
			SuspendDrawing();
		}
	}

	private void StripLabel_TextChanged(object sender, EventArgs e)
	{
		if (base.InvokeRequired)
		{
			BeginInvoke(new TextCallback(SetTextForLength));
		}
		else
		{
			SetTextForLength();
		}
	}

	private void StopClick()
	{
		if (clicked)
		{
			clicked = false;
			if (swapped != swappedWhenClicked)
			{
				SwapColours();
			}
		}
		ResumeDrawing();
	}

	private void SuspendDrawing()
	{
		Message m = Message.Create(base.Handle, 11, IntPtr.Zero, IntPtr.Zero);
		NativeWindow.FromHandle(base.Handle).DefWndProc(ref m);
	}

	private void ResumeDrawing()
	{
		Message m = Message.Create(wparam: new IntPtr(1), hWnd: base.Handle, msg: 11, lparam: IntPtr.Zero);
		NativeWindow.FromHandle(base.Handle).DefWndProc(ref m);
		Invalidate();
	}

	protected override void OnPaint(PaintEventArgs e)
	{
		if (base.Enabled)
		{
			base.OnPaint(e);
			return;
		}
		Brush brush = new HatchBrush(HatchStyle.Percent50, disabledColor, BackColor);
		using (brush)
		{
			e.Graphics.Clear(BackColor);
			e.Graphics.DrawString(Text, Font, brush, DisplayRectangle);
		}
	}

	private void SetTextForLength()
	{
		if (maxlength != -1 && Text.Length > maxlength)
		{
			Text = Text.Substring(0, maxlength - 1) + "*";
		}
	}

	public void SwapColours()
	{
		swapped = !swapped;
		Color backColor = BackColor;
		BackColor = ForeColor;
		ForeColor = backColor;
		Refresh();
	}
}
