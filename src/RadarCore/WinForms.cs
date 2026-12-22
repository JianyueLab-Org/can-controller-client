#if WINDOWS
using System;
using System.Drawing;
using System.Windows.Forms;

namespace vatsys;

// vatSys 的 WinForms 基础控件（插件窗口继承它们）。外观按 vatSys：配置包 Colours 里的窗口颜色 + Terminus 字体。
// vatSys 自绘了非客户区（标题栏按钮）；这里用系统窗口边框代替，属性语义保持一致。

public partial class NonClientBaseForm : Form
{
    public int TitleBarHeight { get; set; } = 25;
    public int BorderThickness { get; set; } = 1;
}

public partial class BaseForm : NonClientBaseForm
{
    private bool resizeable = true;

    /// <summary>程序正在退出（窗口关闭时不要再隐藏）。</summary>
    public static bool AppClosing { get; internal set; }

    public BaseForm()
    {
        Font = MMI.eurofont_winsml;
        BackColor = Colours.GetColour(Colours.Identities.WindowBackground);
        ForeColor = Colours.GetColour(Colours.Identities.GenericText);
        StartPosition = FormStartPosition.CenterScreen;
        ShowInTaskbar = false;
    }

    public bool Resizeable
    {
        get => resizeable;
        set
        {
            resizeable = value;
            FormBorderStyle = value ? FormBorderStyle.Sizable : FormBorderStyle.FixedSingle;
        }
    }

    public bool HasCloseButton
    {
        get => ControlBox;
        set => ControlBox = value;
    }

    public bool HasMinimizeButton
    {
        get => MinimizeBox;
        set => MinimizeBox = value;
    }

    public bool HasMaximizeButton
    {
        get => MaximizeBox;
        set => MaximizeBox = value;
    }

    public bool HasSendBackButton { get; set; }

    public bool MiddleClickClose { get; set; }

    /// <summary>关闭时只隐藏（vatSys 大多数窗口如此），程序退出时才真正关闭。</summary>
    public bool HideOnClose { get; set; }

    public Color TitleTextColor { get; set; }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (HideOnClose && !AppClosing && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
        }
        base.OnFormClosing(e);
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        if (MiddleClickClose && e.Button == MouseButtons.Middle) Close();
    }
}

public partial class GenericButton : Button
{
    private Color disabledForeColor = SystemColors.GrayText;

    public GenericButton()
    {
        FlatStyle = FlatStyle.Flat;
        Font = MMI.eurofont_winsml;
        BackColor = Colours.GetColour(Colours.Identities.WindowBackground);
        ForeColor = Colours.GetColour(Colours.Identities.InteractiveText);
    }

    public Color DisabledForeColor
    {
        get => disabledForeColor;
        set
        {
            disabledForeColor = value;
            Invalidate();
        }
    }

    public string SubText { get; set; } = "";

    public Font SubFont { get; set; } = MMI.eurofont_winverysml;
}

public partial class TextLabel : Label
{
    public TextLabel()
    {
        Font = MMI.eurofont_winsml;
        AutoSize = true;
    }

    public bool HasBorder
    {
        get => BorderStyle != BorderStyle.None;
        set => BorderStyle = value ? BorderStyle.FixedSingle : BorderStyle.None;
    }

    public bool InteractiveText { get; set; }
}

public partial class TextField : TextBox
{
    public object Source;

    public bool TakesReturn { get; set; }

    public event EventHandler Escape;

    public event EventHandler OnReturn;

    public TextField()
    {
        Font = MMI.eurofont_winsml;
        BorderStyle = BorderStyle.FixedSingle;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode == Keys.Escape)
        {
            Escape?.Invoke(this, EventArgs.Empty);
            e.SuppressKeyPress = true;
        }
        else if (e.KeyCode == Keys.Return && (TakesReturn || !Multiline))
        {
            OnReturn?.Invoke(this, EventArgs.Empty);
            e.SuppressKeyPress = TakesReturn;
        }
    }
}

/// <summary>可输入的下拉框：文本框 + 下拉菜单（vatSys ComboField）。</summary>
public partial class ComboField : Control
{
    private readonly TextBox textBox = new() { BorderStyle = BorderStyle.FixedSingle, Dock = DockStyle.Fill };
    private readonly ContextMenuStrip dropDownMenu = new();

    public static ToolStripRenderer DefaultMenuRenderer { get; set; }

    public ComboField()
    {
        Font = MMI.eurofont_winsml;
        Controls.Add(textBox);
        textBox.TextChanged += (_, e) => TextChanged?.Invoke(this, e);
        textBox.MouseDown += (_, e) =>
        {
            if (e.Button == MouseButtons.Right && dropDownMenu.Items.Count > 0)
                dropDownMenu.Show(this, new Point(0, Height));
        };
        if (DefaultMenuRenderer != null) dropDownMenu.Renderer = DefaultMenuRenderer;
    }

    public ToolStripItemCollection Items => dropDownMenu.Items;

    public override string Text
    {
        get => textBox.Text;
        set => textBox.Text = value;
    }

    public CharacterCasing CharacterCasing
    {
        get => textBox.CharacterCasing;
        set => textBox.CharacterCasing = value;
    }

    public int MaxLength
    {
        get => textBox.MaxLength;
        set => textBox.MaxLength = value;
    }

    public new event EventHandler TextChanged;
}
#endif
