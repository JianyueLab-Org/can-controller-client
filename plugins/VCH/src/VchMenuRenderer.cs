using System.Drawing;
using System.Windows.Forms;
using vatsys;

namespace VCH
{
    /// <summary>
    /// Draws VCH's popup menus in vatSys' colours. vatSys' own MenuRenderer
    /// (ComboField.DefaultMenuRenderer) changes item properties while painting;
    /// on a plugin's ContextMenuStrip that made painting recurse until the stack
    /// overflowed and vatSys closed. This one only paints.
    /// </summary>
    internal sealed class VchMenuRenderer : ToolStripSystemRenderer
    {
        public static readonly VchMenuRenderer Instance = new VchMenuRenderer();

        private static Color Get(Colours.Identities id) => Colours.GetColour(id);

        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
        {
            using (SolidBrush b = new SolidBrush(Get(Colours.Identities.WindowBackground)))
            {
                e.Graphics.FillRectangle(b, e.AffectedBounds);
            }
        }

        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            ControlPaint.DrawBorder3D(e.Graphics, e.AffectedBounds, Border3DStyle.RaisedOuter);
        }

        protected override void OnRenderImageMargin(ToolStripRenderEventArgs e)
        {
            using (SolidBrush b = new SolidBrush(Get(Colours.Identities.WindowBackground)))
            {
                e.Graphics.FillRectangle(b, e.AffectedBounds);
            }
        }

        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e) => PaintItem(e);

        protected override void OnRenderItemBackground(ToolStripItemRenderEventArgs e) => PaintItem(e);

        protected override void OnRenderButtonBackground(ToolStripItemRenderEventArgs e) => PaintItem(e);

        private static void PaintItem(ToolStripItemRenderEventArgs e)
        {
            Rectangle r = new Rectangle(Point.Empty, e.Item.Size);
            bool hot = e.Item.Enabled && (e.Item.Selected || e.Item.Pressed);
            Color back = hot ? Get(Colours.Identities.WindowButtonDepressed) : Get(Colours.Identities.WindowBackground);
            using (SolidBrush b = new SolidBrush(back))
            {
                e.Graphics.FillRectangle(b, r);
            }

            if (e.Item.Pressed)
            {
                ControlPaint.DrawBorder3D(e.Graphics, r, Border3DStyle.SunkenInner);
            }
        }

        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            // A filled box in the vatSys "selected" colour marks the checked item.
            Rectangle r = e.ImageRectangle;
            r.Inflate(-3, -3);
            using (SolidBrush b = new SolidBrush(Get(Colours.Identities.WindowButtonSelected)))
            {
                e.Graphics.FillRectangle(b, r);
            }

            ControlPaint.DrawBorder3D(e.Graphics, r, Border3DStyle.SunkenInner);
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            if (e.Item is ToolStripMenuItem)
            {
                e.TextColor = e.Item.Enabled ? Get(Colours.Identities.InteractiveText) : Get(Colours.Identities.GenericText);
            }

            base.OnRenderItemText(e);
        }

        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
        {
            e.ArrowColor = Get(Colours.Identities.InteractiveText);
            base.OnRenderArrow(e);
        }

        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            int y = e.Item.Height / 2;
            using (Pen p = new Pen(Get(Colours.Identities.NonInteractiveText)))
            {
                e.Graphics.DrawLine(p, 4, y, e.Item.Width - 4, y);
            }
        }
    }
}
