using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Quercus;

internal sealed partial class Workspace
{
    private sealed record ProjectHubRow(Button Button, string Name, string Uuid);

    private const int DuplicateProjectAction = 0;
    private const int RenameProjectAction = 1;
    private const int DeleteProjectAction = 3;
    private readonly List<ProjectHubRow> projectRows = [];
    private readonly List<ProjectHubRow> visibleProjectRows = [];
    private readonly List<Control> projectAccessories = [];
    private Control? projectHeader;
    private ProjectHubRow? selectedProject;
    private Control projectHub = null!;
    private TextBlock activeLibrary = null!;
    private TextBlock projectSelection = null!;
    private TextBlock projectCount = null!;
    private TextBox projectSearch = null!;
    private ComboBox projectSort = null!;
    private Button projectOpen = null!;
    private Button projectRename = null!;
    private Button projectDuplicate = null!;
    private Button projectDelete = null!;
    private Button projectListMode = null!;
    private Button projectGridMode = null!;
    private bool projectGridLayout;

    private static string ManagerText(string key, string fallback) =>
        Labels.Translate("manager." + key, fallback);

    private Button ProjectActionButton(string key, string zh, string en, string tag, Action action)
    {
        string text = ManagerText(key, Local(zh, en));
        var button = ActionButton(text, action);
        button.Tag = tag;
        AutomationProperties.SetName(button, text);
        return button;
    }

    private void BuildProjectHub()
    {
        string title = ManagerText("title", Local("项目管理器", "Project manager"));
        string search = ManagerText("search", Local("搜索项目名称或 UUID", "Search project name or UUID"));
        string sort = ManagerText("sort", Local("排序", "Sort"));
        activeLibrary = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = Brushes.Silver
        };
        projectSelection = new TextBlock { TextWrapping = TextWrapping.Wrap };
        projectCount = new TextBlock
        {
            Foreground = Brushes.Silver,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(12, 0, 0, 0)
        };
        projectSearch = new TextBox { Tag = "project-search", Width = 250, PlaceholderText = search };
        projectSort = new ComboBox
        {
            Tag = "project-sort",
            MinWidth = 170,
            ItemsSource = new[]
            {
                ManagerText("sort.recent", Local("最近修改", "Recently modified")),
                ManagerText("sort.name_asc", Local("名称（升序）", "Name (A–Z)")),
                ManagerText("sort.name_desc", Local("名称（降序）", "Name (Z–A)"))
            },
            SelectedIndex = 0
        };
        AutomationProperties.SetName(projectSearch, search);
        AutomationProperties.SetName(projectSort, sort);
        AutomationProperties.SetName(projects, Local("项目", "Projects"));

        projectOpen = ProjectActionButton("open", "打开 / 编辑", "Open / Edit", "project-open", () => OpenProject(selectedProject));
        projectRename = ProjectActionButton("rename", "重命名…", "Rename…", "project-rename",
            () => InvokeSelectedProjectAction(RenameProjectAction));
        projectDuplicate = ProjectActionButton("duplicate", "在此库中复制项目", "Duplicate in this library", "project-duplicate",
            () => InvokeSelectedProjectAction(DuplicateProjectAction));
        projectDelete = ProjectActionButton("delete", "删除", "Delete", "project-delete",
            () => InvokeSelectedProjectAction(DeleteProjectAction));
        projectListMode = ProjectActionButton("list", "列表", "List", "project-list", () => SetProjectLayout(false));
        projectGridMode = ProjectActionButton("grid", "网格", "Grid", "project-grid", () => SetProjectLayout(true));
        ToolTip.SetTip(projectOpen, Local("Enter 或双击打开", "Enter or double-click to open"));
        ToolTip.SetTip(projectRename, Local("F2 重命名", "F2 to rename"));
        ToolTip.SetTip(projectDelete, Local("Delete 删除，需确认", "Delete to remove after confirmation"));

        var tools = new WrapPanel
        {
            Children =
            {
                projectSearch,
                new TextBlock { Text = sort, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 4, 0) },
                projectSort, projectListMode, projectGridMode
            }
        };
        var actions = new WrapPanel { Children = { projectOpen, projectRename, projectDuplicate, projectDelete } };
        var headerTitle = new TextBlock
        {
            Text = title,
            FontSize = 16,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };
        var header = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            ColumnSpacing = 10,
            Children = { headerTitle, activeLibrary }
        };
        Grid.SetColumn(activeLibrary, 1);
        var summary = new WrapPanel { Children = { projectSelection, projectCount } };
        var content = new StackPanel
        {
            Spacing = 6,
            Children =
            {
                header, tools, actions, summary
            }
        };
        projectHub = new Border
        {
            Background = Panels.Surface,
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(8),
            Child = content,
            IsVisible = false
        };
        projectSearch.TextChanged += (_, _) => Try(ApplyProjectView);
        projectSort.SelectionChanged += (_, _) => Try(ApplyProjectView);
    }

    private void BeginProjectHub(Control header, string path)
    {
        projectHeader = header;
        string label = Local("当前项目库", "Active library");
        string display = SafeLibraryDisplay(path);
        activeLibrary.Text = display.Length == 0 ? label : label + ": " + display;
        projectHub.IsVisible = true;
    }

    private static string SafeLibraryDisplay(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        string value = path.Trim();
        if (Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
            !string.IsNullOrEmpty(uri.Scheme) && !uri.IsFile)
        {
            string host = uri.Host;
            if (uri.HostNameType == UriHostNameType.IPv6 && host.Length > 0 &&
                !host.StartsWith("[", StringComparison.Ordinal))
                host = "[" + host + "]";
            string port = uri.IsDefaultPort ? "" : ":" + uri.Port.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return $"{uri.Scheme}://{host}{port}{uri.AbsolutePath}";
        }
        string safe = Regex.Replace(value,
            @"(?i)(^|[;&?&\s])((?:password|passwd|pwd|secret|token|api[_-]?key)\s*=\s*)[^;&\s]+",
            "$1$2***");
        return Regex.Replace(safe, @"(?i)(://[^/@\s]+):[^@\s]+@", "$1:***@");
    }

    private void AddProjectHubAccessory(Control accessory) => projectAccessories.Add(accessory);

    private void AddProjectHubRow(Button button, LibraryEntry entry)
    {
        var row = new ProjectHubRow(button, entry.Name, entry.Uuid);
        projectRows.Add(row);
        button.Tag = entry.Uuid;
        button.MinHeight = 36;
        button.Padding = new Thickness(10, 6);
        button.HorizontalAlignment = HorizontalAlignment.Stretch;
        button.HorizontalContentAlignment = HorizontalAlignment.Left;
        AutomationProperties.SetName(button, entry.Name);
        ToolTip.SetTip(button, $"{entry.Name}\n{entry.Uuid}\n{Local("Enter 或双击打开", "Enter or double-click to open")}");
        button.GotFocus += (_, _) => SelectProject(row);
        // Use the system double-click threshold. Consume pointer presses
        // before Button can turn the first release into an Open command.
        button.AddHandler(PointerPressedEvent, (_, e) =>
        {
            SelectProject(row);
            if (!e.GetCurrentPoint(button).Properties.IsLeftButtonPressed) return;
            e.Handled = true;
            button.Focus(NavigationMethod.Pointer);
            if (e.ClickCount == 2) Try(() => OpenProject(row));
        }, RoutingStrategies.Tunnel);
        button.AddHandler(KeyDownEvent, (_, e) => Try(() => ProjectRowKeyDown(row, e)), RoutingStrategies.Tunnel);
    }

    private void CompleteProjectHub() => ApplyProjectView();

    private void ClearProjectHub()
    {
        projectRows.Clear();
        visibleProjectRows.Clear();
        projectAccessories.Clear();
        selectedProject = null;
        projectHeader = null;
        projects.Children.Clear();
        projects.LeadingRows = 1;
        projectHub.IsVisible = false;
        activeLibrary.Text = "";
        projectCount.Text = "";
        UpdateProjectSelection();
    }

    private void SetProjectLayout(bool grid)
    {
        projectGridLayout = grid;
        ApplyProjectView();
    }

    private void ApplyProjectView()
    {
        if (!projectHub.IsVisible || projectHeader == null) return;
        string query = projectSearch.Text?.Trim() ?? "";
        IEnumerable<ProjectHubRow> rows = projectRows.Where(row =>
            query.Length == 0 || row.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            row.Uuid.Contains(query, StringComparison.OrdinalIgnoreCase));
        rows = projectSort.SelectedIndex switch
        {
            1 => rows.OrderBy(row => row.Name, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(row => row.Uuid, StringComparer.Ordinal),
            2 => rows.OrderByDescending(row => row.Name, StringComparer.CurrentCultureIgnoreCase)
                .ThenByDescending(row => row.Uuid, StringComparer.Ordinal),
            _ => rows
        };
        visibleProjectRows.Clear();
        visibleProjectRows.AddRange(rows);

        projects.Children.Clear();
        projects.LeadingRows = 1 + projectAccessories.Count;
        projects.Children.Add(projectHeader);
        foreach (var accessory in projectAccessories) projects.Children.Add(accessory);
        foreach (var row in visibleProjectRows) projects.Children.Add(row.Button);
        projects.SetGrid(projectGridLayout);
        if (selectedProject == null || !visibleProjectRows.Contains(selectedProject))
            selectedProject = visibleProjectRows.FirstOrDefault();
        UpdateProjectSelection();

        projectCount.Text = Local("显示 {visible} / {total} 个项目", "{visible} of {total} projects")
            .Replace("{visible}", visibleProjectRows.Count.ToString())
            .Replace("{total}", projectRows.Count.ToString());
        if (visibleProjectRows.Count == 0 && projectRows.Count != 0)
            projectCount.Text += " · " + ManagerText("no_match", Local("没有匹配的项目", "No matching projects"));
    }

    private void SelectProject(ProjectHubRow row)
    {
        if (!projectRows.Contains(row) || !projects.Children.Contains(row.Button)) return;
        selectedProject = row;
        UpdateProjectSelection();
    }

    private void UpdateProjectSelection()
    {
        foreach (var row in projectRows)
            row.Button.Background = ReferenceEquals(row, selectedProject) ? Panels.Accent : Brushes.Transparent;
        if (selectedProject == null)
            projectSelection.Text = Local("未选择项目", "No project selected");
        else
        {
            string label = ManagerText("selected", Local("已选择项目", "Selected project"));
            projectSelection.Text = label.Contains("{name}", StringComparison.Ordinal)
                ? label.Replace("{name}", selectedProject.Name)
                : label + ": " + selectedProject.Name;
        }
        bool enabled = selectedProject != null && projects.Children.Contains(selectedProject.Button);
        projectOpen.IsEnabled = projectRename.IsEnabled = projectDuplicate.IsEnabled = projectDelete.IsEnabled = enabled;
        projectListMode.Background = projectGridLayout ? Panels.Surface : Panels.Accent;
        projectGridMode.Background = projectGridLayout ? Panels.Accent : Panels.Surface;
    }

    private void OpenProject(ProjectHubRow? row)
    {
        if (row == null || !projects.Children.Contains(row.Button)) return;
        SelectProject(row);
        row.Button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
    }

    private void InvokeSelectedProjectAction(int action)
    {
        if (selectedProject != null) InvokeProjectAction(selectedProject, action);
    }

    private void InvokeProjectAction(ProjectHubRow row, int action)
    {
        if (!projects.Children.Contains(row.Button)) return;
        SelectProject(row);
        var item = FindProjectActionItem(row, action);
        if (item != null && item.IsEnabled)
            item.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
    }

    private static MenuItem? FindProjectActionItem(ProjectHubRow row, int action) =>
        row.Button.ContextMenu?.Items.OfType<MenuItem>().SingleOrDefault(item => Equals(item.Tag, action));

    private void ProjectRowKeyDown(ProjectHubRow row, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None) return;
        switch (e.Key)
        {
            case Key.Enter:
                OpenProject(row);
                e.Handled = true;
                return;
            case Key.Space:
                SelectProject(row);
                e.Handled = true;
                return;
            case Key.F2:
                InvokeProjectAction(row, RenameProjectAction);
                e.Handled = true;
                return;
            case Key.Delete:
                InvokeProjectAction(row, DeleteProjectAction);
                e.Handled = true;
                return;
        }
        if (e.Key is not (Key.Up or Key.Down or Key.Left or Key.Right or Key.Home or Key.End)) return;
        int current = visibleProjectRows.IndexOf(row);
        if (current < 0) return;
        int next = e.Key switch
        {
            Key.Home => 0,
            Key.End => visibleProjectRows.Count - 1,
            Key.Up => current - (projectGridLayout ? projects.Columns : 1),
            Key.Down => current + (projectGridLayout ? projects.Columns : 1),
            Key.Left => current - 1,
            _ => current + 1
        };
        next = Math.Clamp(next, 0, visibleProjectRows.Count - 1);
        var destination = visibleProjectRows[next];
        SelectProject(destination);
        destination.Button.Focus();
        e.Handled = true;
    }
}

internal sealed class ProjectHubPanel : Panel
{
    private const double TileWidth = 220;
    private const double TileHeight = 72;
    private const double Gap = 6;
    private bool grid;

    internal int LeadingRows { get; set; } = 1;
    internal int Columns { get; private set; } = 1;

    internal void SetGrid(bool value)
    {
        if (grid == value) return;
        grid = value;
        InvalidateMeasure();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        double width = double.IsFinite(availableSize.Width) ? Math.Max(0, availableSize.Width) : 900;
        double height = 0;
        int leading = Math.Min(LeadingRows, Children.Count);
        for (int i = 0; i < leading; i++)
        {
            var child = Children[i];
            child.Measure(new Size(width, double.PositiveInfinity));
            height += child.DesiredSize.Height + Gap;
        }
        var rows = Children.Skip(leading).Where(child => child.IsVisible).ToArray();
        if (grid)
        {
            Columns = Math.Max(1, (int)((width + Gap) / (TileWidth + Gap)));
            foreach (var row in rows) row.Measure(new Size(TileWidth, TileHeight));
            int lines = (rows.Length + Columns - 1) / Columns;
            height += lines * (TileHeight + Gap);
        }
        else
        {
            Columns = 1;
            foreach (var row in rows)
            {
                row.Measure(new Size(width, double.PositiveInfinity));
                height += row.DesiredSize.Height + Gap;
            }
        }
        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double width = Math.Max(0, finalSize.Width);
        double y = 0;
        int leading = Math.Min(LeadingRows, Children.Count);
        for (int i = 0; i < leading; i++)
        {
            var child = Children[i];
            double height = child.DesiredSize.Height;
            child.Arrange(new Rect(0, y, width, height));
            y += height + Gap;
        }
        var rows = Children.Skip(leading).Where(child => child.IsVisible).ToArray();
        if (grid)
        {
            Columns = Math.Max(1, (int)((width + Gap) / (TileWidth + Gap)));
            for (int i = 0; i < rows.Length; i++)
            {
                double x = i % Columns * (TileWidth + Gap);
                double rowY = y + i / Columns * (TileHeight + Gap);
                rows[i].Arrange(new Rect(x, rowY, TileWidth, TileHeight));
            }
        }
        else
        {
            Columns = 1;
            foreach (var row in rows)
            {
                double height = row.DesiredSize.Height;
                row.Arrange(new Rect(0, y, width, height));
                y += height + Gap;
            }
        }
        return finalSize;
    }
}
