using System.ComponentModel;
using System.Drawing;
using System.Windows.Forms;

namespace VATSYSControls;

public class test : Form
{
	private IContainer components;

	private Panel panel1;

	private ScrollBar scrollBar1;

	private NoBarListBox noBarListBox1;

	public test()
	{
		InitializeComponent();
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
		this.panel1 = new System.Windows.Forms.Panel();
		this.noBarListBox1 = new VATSYSControls.NoBarListBox();
		this.scrollBar1 = new VATSYSControls.ScrollBar();
		this.panel1.SuspendLayout();
		base.SuspendLayout();
		this.panel1.AutoSize = true;
		this.panel1.AutoSizeMode = System.Windows.Forms.AutoSizeMode.GrowAndShrink;
		this.panel1.Controls.Add(this.scrollBar1);
		this.panel1.Controls.Add(this.noBarListBox1);
		this.panel1.Location = new System.Drawing.Point(39, 76);
		this.panel1.Name = "panel1";
		this.panel1.Size = new System.Drawing.Size(149, 103);
		this.panel1.TabIndex = 0;
		this.noBarListBox1.FormattingEnabled = true;
		this.noBarListBox1.Location = new System.Drawing.Point(3, 5);
		this.noBarListBox1.Margin = new System.Windows.Forms.Padding(3, 3, 27, 3);
		this.noBarListBox1.Name = "noBarListBox1";
		this.noBarListBox1.Size = new System.Drawing.Size(119, 95);
		this.noBarListBox1.TabIndex = 0;
		this.scrollBar1.Dock = System.Windows.Forms.DockStyle.Right;
		this.scrollBar1.Location = new System.Drawing.Point(126, 0);
		this.scrollBar1.MinimumSize = new System.Drawing.Size(0, 5);
		this.scrollBar1.Name = "scrollBar1";
		this.scrollBar1.Size = new System.Drawing.Size(23, 103);
		this.scrollBar1.Change = 1;
		this.scrollBar1.TabIndex = 1;
		this.scrollBar1.Text = "scrollBar1";
		this.scrollBar1.Value = 0;
		base.AutoScaleDimensions = new System.Drawing.SizeF(6f, 13f);
		base.AutoScaleMode = System.Windows.Forms.AutoScaleMode.Font;
		base.ClientSize = new System.Drawing.Size(284, 261);
		base.Controls.Add(this.panel1);
		base.Name = "test";
		this.Text = "test";
		this.panel1.ResumeLayout(false);
		base.ResumeLayout(false);
		base.PerformLayout();
	}
}
