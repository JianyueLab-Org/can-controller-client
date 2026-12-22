using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace VATSYSControls;

public class NoBarListBox : ListBox
{
	public struct DRAWITEMSTRUCT
	{
		public uint CtlType;

		public uint CtlId;

		public uint itemId;

		public uint itemAction;

		public uint itemState;

		public IntPtr hwndItem;

		public IntPtr hDC;

		public RECT rcItem;

		public IntPtr itemData;
	}

	public struct RECT
	{
		public int left;

		public int top;

		public int right;

		public int bottom;
	}

	private const int WM_USER = 1024;

	private const int WM_REFLECT = 8192;

	private const int WM_DRAWITEM = 43;

	public new int ItemHeight
	{
		get
		{
			if (DrawMode != DrawMode.OwnerDrawVariable || base.Items.Count == 0)
			{
				return base.ItemHeight;
			}
			return base.PreferredHeight / base.Items.Count;
		}
		set
		{
			base.ItemHeight = value;
		}
	}

	protected override CreateParams CreateParams
	{
		get
		{
			CreateParams obj = base.CreateParams;
			obj.Style &= -2097153;
			return obj;
		}
	}

	public NoBarListBox()
	{
		SetStyle(ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, value: true);
	}

	protected override void WndProc(ref Message m)
	{
		if (m.Msg == 8235)
		{
			DRAWITEMSTRUCT dRAWITEMSTRUCT = (DRAWITEMSTRUCT)Marshal.PtrToStructure(m.LParam, typeof(DRAWITEMSTRUCT));
			Invalidate(Rectangle.FromLTRB(dRAWITEMSTRUCT.rcItem.left, dRAWITEMSTRUCT.rcItem.top, dRAWITEMSTRUCT.rcItem.right, dRAWITEMSTRUCT.rcItem.bottom));
		}
		else
		{
			base.WndProc(ref m);
		}
	}

	protected override void OnPaint(PaintEventArgs e)
	{
		using (Region region = new Region(e.ClipRectangle))
		{
			using SolidBrush brush = new SolidBrush(BackColor);
			e.Graphics.FillRegion(brush, region);
			if (base.Items.Count > 0)
			{
				for (int i = 0; i < base.Items.Count; i++)
				{
					Rectangle itemRectangle = GetItemRectangle(i);
					if (e.ClipRectangle.IntersectsWith(itemRectangle))
					{
						if ((SelectionMode == SelectionMode.One && SelectedIndex == i) || (SelectionMode == SelectionMode.MultiSimple && base.SelectedIndices.Contains(i)) || (SelectionMode == SelectionMode.MultiExtended && base.SelectedIndices.Contains(i)))
						{
							OnDrawItem(new DrawItemEventArgs(e.Graphics, Font, itemRectangle, i, DrawItemState.Selected, ForeColor, BackColor));
						}
						else
						{
							OnDrawItem(new DrawItemEventArgs(e.Graphics, Font, itemRectangle, i, DrawItemState.Default, ForeColor, BackColor));
						}
						region.Complement(itemRectangle);
					}
				}
			}
		}
		base.OnPaint(e);
	}
}
