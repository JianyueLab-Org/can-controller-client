using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace VATSYSControls;

public class NoBarsFlowLayoutPanel : FlowLayoutPanel
{
	private enum ScrollBarDirection
	{
		SB_HORZ,
		SB_VERT,
		SB_CTL,
		SB_BOTH
	}

	public enum RedrawWindowFlags : uint
	{
		Invalidate = 1u,
		InternalPaint = 2u,
		Erase = 4u,
		Validate = 8u,
		NoInternalPaint = 0x10u,
		NoErase = 0x20u,
		NoChildren = 0x40u,
		AllChildren = 0x80u,
		UpdateNow = 0x100u,
		EraseNow = 0x200u,
		Frame = 0x400u,
		NoFrame = 0x800u
	}

	private const int WM_CTLCOLORSCROLLBAR = 311;

	private const int WM_SETREDRAW = 11;

	private bool suspendPaint;

	private Bitmap buffer;

	private List<Control> msgControls;

	[DllImport("user32.dll")]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool ShowScrollBar(IntPtr hWnd, int wBar, bool bShow);

	[DllImport("user32.dll")]
	public static extern int SendMessage(IntPtr hWnd, int wMsg, bool wParam, int lParam);

	[DllImport("user32.dll")]
	public static extern bool RedrawWindow(IntPtr hWnd, IntPtr lprcUpdate, IntPtr hrgnUpdate, RedrawWindowFlags flags);

	public NoBarsFlowLayoutPanel()
	{
		msgControls = new List<Control>();
	}

	public void SuspendAll()
	{
		SuspendLayout();
		foreach (Control control in base.Controls)
		{
			control.SuspendLayout();
		}
		SuspendPainting();
	}

	public void ResumeAll()
	{
		foreach (Control control in base.Controls)
		{
			control.ResumeLayout(performLayout: false);
		}
		ResumeLayout(performLayout: true);
		ResumePainting();
	}

	public void SuspendPainting()
	{
		buffer = new Bitmap(base.Width, base.Height);
		DrawToBitmap(buffer, new Rectangle(0, 0, buffer.Width, buffer.Height));
		msgControls.Clear();
		foreach (Control control in base.Controls)
		{
			msgControls.Add(control);
			SendMessage(control.Handle, 11, wParam: false, 0);
		}
		suspendPaint = true;
	}

	public void ResumePainting()
	{
		foreach (Control msgControl in msgControls)
		{
			SendMessage(msgControl.Handle, 11, wParam: true, 0);
		}
		suspendPaint = false;
		Invalidate(invalidateChildren: true);
		Update();
		if (buffer != null)
		{
			buffer.Dispose();
		}
	}

	protected override void OnResize(EventArgs e)
	{
		base.OnResize(e);
	}

	protected override void OnPaint(PaintEventArgs pe)
	{
		if (suspendPaint)
		{
			pe.Graphics.DrawImageUnscaled(buffer, 0, 0);
		}
		else
		{
			base.OnPaint(pe);
		}
	}

	protected override void OnMouseWheel(MouseEventArgs e)
	{
		base.OnMouseWheel(e);
	}

	protected override void WndProc(ref Message m)
	{
		base.WndProc(ref m);
		ShowScrollBar(base.Handle, 3, bShow: false);
	}
}
