using Avalonia.Controls;
using vatsys;
using Sector = vatsys.SectorsVolumes.Sector;

namespace RadarClient.Views.Windows;

/// <summary>
/// 仿 vatSys SectorsWindow：左边管辖扇区、右边可用扇区（合并扇区带 * 并可展开其下属扇区），
/// 中间按钮在两边之间移动（选中右边显示 “&lt;&lt;”，选中左边显示 “&gt;&gt;”），“应用” 设为管辖扇区并重建动态填充。
/// </summary>
public partial class SectorsWindow : Window, IHostWindow
{
    private bool _loaded;
    private MainWindow? _owner;
    private List<Sector> _selected = [];

    public SectorsWindow()
    {
        InitializeComponent();
        availSectorsView.SelectionChanged += (_, _) =>
        {
            if (availSectorsView.SelectedItem is not null) currSectorsView.SelectedItem = null;
            UpdateChangeButtons();
        };
        currSectorsView.SelectionChanged += (_, _) =>
        {
            if (currSectorsView.SelectedItem is not null) availSectorsView.SelectedItem = null;
            UpdateChangeButtons();
        };
        addButton.Click += (_, _) => OnAdd();
        applyButton.Click += (_, _) =>
        {
            if (!_loaded) return;
            MMI.SetControlledSectors(_selected.Where(s => !s.IsDummy).ToList());
            UpdateChangeButtons();
            UpdateApplyCancelButtons();
        };
        cancelButton.Click += (_, _) =>
        {
            LoadSectors();
            UpdateChangeButtons();
        };
    }

    public void Load(MainWindow owner)
    {
        _loaded = true;
        _owner = owner;
        // 其他地方（插件、选择席位）改了管辖扇区时，未改动的列表跟着刷新（vatSys MMI_SectorsControlledChanged）
        MMI.SectorsControlledChanged += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (!applyButton.IsEnabled) LoadSectors();
        });
        LoadSectors();
        UpdateChangeButtons();
    }

    private void LoadSectors()
    {
        _selected = MMI.SectorsControlled.ToList();
        PopulateLists();
        UpdateApplyCancelButtons();
    }

    private static TreeViewItem Node(Sector s) => new() { Header = $"{s.Name} - {s.FullName}", Tag = s };

    private void PopulateLists()
    {
        if (!_loaded) return;

        var avail = new List<TreeViewItem>();
        foreach (var sector in SectorsVolumes.Sectors.Where(x => x.CSECEligible && !_selected.Any(ss => !ss.IsDummy && x.Name == ss.Name)))
        {
            var node = Node(sector);
            if (sector.SubSectors.Count > 0)
            {
                foreach (var sub in SectorsVolumes.SectorGroupings[sector])
                    if (!_selected.Contains(sub))
                        node.Items.Add(Node(sub));
                if (node.Items.Count > 0) node.Header += "*";
            }
            avail.Add(node);
        }
        availSectorsView.ItemsSource = avail;

        // 管辖扇区：属于某个已选合并扇区的，挂在该合并扇区下面
        var nodes = _selected.Select(Node).ToList();
        var roots = new List<TreeViewItem>();
        foreach (var node in nodes)
        {
            var s = (Sector)node.Tag!;
            var parent = _selected.FirstOrDefault(c => SectorsVolumes.SectorGroupings.TryGetValue(c, out var g) && g.Contains(s));
            if (parent is null)
                roots.Add(node);
            else if (parent == s)
            {
                node.Items.Add(new TreeViewItem { Header = node.Header, Tag = node.Tag });
                roots.Add(node);
            }
            else if (nodes.SingleOrDefault(n => n.Tag == parent) is { } parentNode)
                parentNode.Items.Add(node);
            else
                roots.Add(node);
        }
        foreach (var n in nodes) n.IsExpanded = true;
        currSectorsView.ItemsSource = roots;
    }

    private void OnAdd()
    {
        if (availSectorsView.SelectedItem is TreeViewItem { Tag: Sector sector } availNode)
        {
            if (_selected.Any(s => !s.IsDummy && s.Name == sector.Name)) return;
            _selected.RemoveAll(s => s.IsDummy && s.Name == sector.Name);
            _selected.Add(sector);
            foreach (var child in availNode.Items.OfType<TreeViewItem>())
                if (child.Tag is Sector sub && !_selected.Contains(sub))
                    _selected.Add(sub);
        }
        else if (currSectorsView.SelectedItem is TreeViewItem { Tag: Sector current } currNode)
        {
            foreach (var child in currNode.Items.OfType<TreeViewItem>())
                if (child.Tag is Sector sub) _selected.Remove(sub);
            _selected.Remove(current);
        }
        else return;

        PopulateLists();
        UpdateChangeButtons();
        UpdateApplyCancelButtons();
    }

    private void UpdateChangeButtons()
    {
        if (availSectorsView.SelectedItem is not null)
        {
            addButton.Content = "<<";
            addButton.IsEnabled = true;
        }
        else if (currSectorsView.SelectedItem is not null)
        {
            addButton.Content = ">>";
            addButton.IsEnabled = true;
        }
        else
        {
            addButton.Content = "<<>>";
            addButton.IsEnabled = false;
        }
    }

    private void UpdateApplyCancelButtons()
    {
        var changed = _loaded && !_selected.SequenceEqual(MMI.SectorsControlled);
        applyButton.IsEnabled = changed;
        cancelButton.IsEnabled = changed;
    }
}
