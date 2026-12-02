using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace VATSYSControls;

public class DropDownBox : Control
{
	private static StringFormat stringFormat = new StringFormat
	{
		Alignment = StringAlignment.Near,
		LineAlignment = StringAlignment.Center,
		FormatFlags = StringFormatFlags.NoWrap
	};

	private ContextMenuStrip dropDownMenu = new ContextMenuStrip();

	private ObservableCollection<string> _items = new ObservableCollection<string>();

	private int selectedIndex = -1;

	private Color focusColor = Color.Cyan;

	private IContainer components;

	public IList<string> Items
	{
		get
		{
			return _items;
		}
		set
		{
			SetItems(value);
		}
	}

	public int ItemCount => _items?.Count ?? 0;

	public int SelectedIndex
	{
		get
		{
			return selectedIndex;
		}
		set
		{
			SelectedIndexChangingEventArgs e = new SelectedIndexChangingEventArgs(value);
			if (this.SelectedIndexChanging != null)
			{
				this.SelectedIndexChanging(this, e);
			}
			if (!e.Cancel)
			{
				if (value < _items.Count)
				{
					selectedIndex = value;
				}
				else
				{
					selectedIndex = _items.Count - 1;
				}
				if (selectedIndex != -1)
				{
					Text = _items[selectedIndex];
				}
				if (this.SelectedIndexChanged != null)
				{
					this.SelectedIndexChanged(this, new EventArgs());
				}
			}
		}
	}

	public Color FocusColor
	{
		get
		{
			return focusColor;
		}
		set
		{
			focusColor = value;
			Invalidate();
		}
	}

	[DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
	public static ToolStripRenderer DefaultMenuRenderer { get; set; }

	[DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
	public ToolStripRenderer MenuRenderer
	{
		get
		{
			return dropDownMenu?.Renderer;
		}
		set
		{
			dropDownMenu.Renderer = value;
		}
	}

	public string this[int index]
	{
		get
		{
			if (base.InvokeRequired)
			{
				throw new InvalidOperationException("InvokeRequired");
			}
			return _items[index];
		}
	}

	public event EventHandler SelectedIndexChanged;

	public event EventHandler<SelectedIndexChangingEventArgs> SelectedIndexChanging;

	public DropDownBox()
	{
		SetStyle(ControlStyles.AllPaintingInWmPaint, value: true);
		SetStyle(ControlStyles.DoubleBuffer, value: true);
		SetStyle(ControlStyles.Selectable, value: true);
		CreateDropDownMenu();
		SelectedIndexChanged += DropDownBox_SelectedIndexChanged;
	}

	public int ItemIndex(string item)
	{
		if (base.InvokeRequired)
		{
			throw new InvalidOperationException("InvokeRequired");
		}
		return _items?.IndexOf(item) ?? (-1);
	}

	private void SetItems(IEnumerable<string> value)
	{
		if (base.InvokeRequired)
		{
			throw new InvalidOperationException("InvokeRequired");
		}
		if (value != null)
		{
			if (_items != null)
			{
				_items.CollectionChanged -= _items_CollectionChanged;
			}
			_items = new ObservableCollection<string>(value);
			_items.CollectionChanged += _items_CollectionChanged;
		}
		PopulateDropDownMenu();
	}

	private void _items_CollectionChanged(object sender, NotifyCollectionChangedEventArgs e)
	{
		PopulateDropDownMenu();
	}

	private void CreateDropDownMenu()
	{
		dropDownMenu = new ContextMenuStrip();
		dropDownMenu.ShowCheckMargin = false;
		dropDownMenu.ShowImageMargin = false;
		dropDownMenu.Font = Font;
		dropDownMenu.Renderer = DefaultMenuRenderer;
		dropDownMenu.ItemClicked += DropDownMenu_ItemClicked;
	}

	private void PopulateDropDownMenu()
	{
		dropDownMenu.SuspendLayout();
		dropDownMenu.Items.Clear();
		string[] array = Items.ToArray();
		foreach (string text in array)
		{
			dropDownMenu.Items.Add(text);
		}
		dropDownMenu.ResumeLayout(performLayout: true);
		UpdateMenuItemSizes();
	}

	private void DropDownMenu_ItemClicked(object sender, ToolStripItemClickedEventArgs e)
	{
		SelectedIndex = _items.IndexOf(e.ClickedItem.Text);
	}

	private void DropDownBox_SelectedIndexChanged(object sender, EventArgs e)
	{
		Invalidate();
	}

	protected override void OnResize(EventArgs e)
	{
		base.OnResize(e);
		dropDownMenu.MinimumSize = base.ClientSize;
		UpdateMenuItemSizes();
		Invalidate();
	}

	private void UpdateMenuItemSizes()
	{
		foreach (ToolStripMenuItem item in dropDownMenu.Items)
		{
			item.AutoSize = false;
			item.Size = new Size(dropDownMenu.Width, item.Height);
		}
	}

	protected override void OnFontChanged(EventArgs e)
	{
		base.OnFontChanged(e);
		dropDownMenu.Font = Font;
	}

	protected override void OnPaint(PaintEventArgs pe)
	{
		pe.Graphics.Clear(BackColor);
		ControlPaint.DrawBorder3D(pe.Graphics, base.ClientRectangle, Border3DStyle.SunkenInner);
		if (Focused)
		{
			using Pen pen = new Pen(focusColor, 2f);
			pe.Graphics.DrawRectangle(pen, base.ClientRectangle);
		}
		Rectangle bounds = new Rectangle(base.ClientRectangle.Right - (base.ClientRectangle.Height - 4) - 2, base.ClientRectangle.Top + 2, base.ClientRectangle.Height - 4, base.ClientRectangle.Height - 4);
		PaintArrowButton(pe.Graphics, bounds);
		Rectangle rectangle = new Rectangle(base.ClientRectangle.Left + 2, base.ClientRectangle.Top + 2, base.ClientRectangle.Width - bounds.Width - 2, base.ClientRectangle.Height - 4);
		Brush brush = ((!base.Enabled) ? ((Brush)new HatchBrush(HatchStyle.Percent40, ControlPaint.Dark(ForeColor, 0.5f), BackColor)) : ((Brush)new SolidBrush(ForeColor)));
		using (brush)
		{
			if (selectedIndex == -1 || selectedIndex > _items.Count - 1)
			{
				pe.Graphics.DrawString(Text, Font, brush, rectangle, stringFormat);
			}
			else
			{
				pe.Graphics.DrawString(_items[selectedIndex], Font, brush, rectangle, stringFormat);
			}
		}
	}

	protected override void OnLostFocus(EventArgs e)
	{
		base.OnLostFocus(e);
		Invalidate();
	}

	protected override void OnGotFocus(EventArgs e)
	{
		base.OnGotFocus(e);
		Invalidate();
	}

	private void PaintArrowButton(Graphics g, Rectangle bounds)
	{
		Brush brush = ((!base.Enabled) ? ((Brush)new HatchBrush(HatchStyle.Percent40, ControlPaint.Dark(ForeColor, 0.5f), BackColor)) : ((Brush)new SolidBrush(ForeColor)));
		using (brush)
		{
			Rectangle rectangle = new Rectangle(bounds.Left + bounds.Width / 2 - 3, bounds.Top + bounds.Height / 2 - 3, 6, 6);
			g.FillPolygon(brush, new Point[3]
			{
				new Point(rectangle.Left + rectangle.Width / 2, rectangle.Bottom),
				new Point(rectangle.Right, rectangle.Top),
				new Point(rectangle.Left, rectangle.Top)
			});
		}
	}

	protected override void OnMouseUp(MouseEventArgs e)
	{
		base.OnMouseUp(e);
		Focus();
		dropDownMenu.Show(this, new Point(base.ClientRectangle.Left, base.ClientRectangle.Bottom - 2));
		Invalidate();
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
