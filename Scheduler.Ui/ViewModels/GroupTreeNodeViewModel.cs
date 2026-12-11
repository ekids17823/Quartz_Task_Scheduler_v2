using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Scheduler.Ui.ViewModels;

public partial class GroupTreeNodeViewModel : ObservableObject
{
    public string? FullPath { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayText))]
    private string _name = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayText))]
    private int _count;

    [ObservableProperty]
    private bool _isExpanded = true;

    [ObservableProperty]
    private bool _isSelected;

    public string DisplayText => $"{Name} ({Count})";

    public bool CanRenameGroup => !string.IsNullOrEmpty(FullPath);

    public ObservableCollection<GroupTreeNodeViewModel> Children { get; } = new();

    public GroupTreeNodeViewModel(string name, string? fullPath, int count, bool isSelected = false)
    {
        _name = name;
        FullPath = fullPath;
        _count = count;
        _isSelected = isSelected;
    }
}

/// <summary>
/// 由群組路徑清單建立並就地同步樹狀節點，保留使用者既有的展開與選取狀態。
/// </summary>
public static class GroupTreeBuilder
{
    private sealed class MutableNode
    {
        public string Name { get; }
        public string FullPath { get; }
        public int DirectCount { get; set; }
        public int TotalCount { get; set; }
        public Dictionary<string, MutableNode> Children { get; } = new(StringComparer.OrdinalIgnoreCase);

        public MutableNode(string name, string fullPath)
        {
            Name = name;
            FullPath = fullPath;
        }
    }

    public static string? SyncTree(
        ObservableCollection<GroupTreeNodeViewModel> roots,
        IEnumerable<string?> jobGroups,
        string? currentSelectedPath)
    {
        var groupList = jobGroups.ToList();
        var topChildren = new Dictionary<string, MutableNode>(StringComparer.OrdinalIgnoreCase);

        foreach (var rawGroup in groupList)
        {
            var segments = SplitGroupPath(rawGroup);
            if (segments.Length == 0)
            {
                if (!topChildren.TryGetValue(string.Empty, out var emptyNode))
                {
                    emptyNode = new MutableNode("(未分類)", string.Empty);
                    topChildren[string.Empty] = emptyNode;
                }
                emptyNode.DirectCount++;
                continue;
            }

            var currentMap = topChildren;
            string accPath = string.Empty;
            MutableNode? current = null;
            foreach (var seg in segments)
            {
                accPath = string.IsNullOrEmpty(accPath) ? seg : $"{accPath}\\{seg}";
                if (!currentMap.TryGetValue(seg, out var child))
                {
                    child = new MutableNode(seg, accPath);
                    currentMap[seg] = child;
                }
                current = child;
                currentMap = child.Children;
            }

            if (current != null)
            {
                current.DirectCount++;
            }
        }

        foreach (var node in topChildren.Values)
        {
            ComputeTotalCounts(node);
        }

        if (roots.Count == 0)
        {
            roots.Add(new GroupTreeNodeViewModel("全部排程", null, groupList.Count, currentSelectedPath == null));
        }
        else
        {
            roots[0].Name = "全部排程";
            roots[0].Count = groupList.Count;
        }

        bool selectedFound = currentSelectedPath == null;
        SyncChildren(roots[0].Children, topChildren.Values, currentSelectedPath, ref selectedFound);

        if (!selectedFound)
        {
            roots[0].IsSelected = true;
            return null;
        }

        return currentSelectedPath;
    }

    public static string NormalizeGroupPath(string? rawGroup)
    {
        var segments = SplitGroupPath(rawGroup);
        return segments.Length == 0 ? string.Empty : string.Join("\\", segments);
    }

    public static void SelectByPath(ObservableCollection<GroupTreeNodeViewModel> roots, string? targetPath)
    {
        foreach (var node in roots)
        {
            SelectRecursive(node, targetPath);
        }
    }

    private static bool SelectRecursive(GroupTreeNodeViewModel node, string? targetPath)
    {
        bool matchSelf = targetPath == null
            ? node.FullPath == null
            : string.Equals(node.FullPath, targetPath, StringComparison.OrdinalIgnoreCase);

        bool childMatched = false;
        foreach (var child in node.Children)
        {
            if (SelectRecursive(child, targetPath))
            {
                childMatched = true;
            }
        }

        node.IsSelected = matchSelf;
        if (childMatched)
        {
            node.IsExpanded = true;
        }

        return matchSelf || childMatched;
    }

    private static string[] SplitGroupPath(string? rawGroup)
    {
        if (string.IsNullOrWhiteSpace(rawGroup))
        {
            return Array.Empty<string>();
        }

        return rawGroup.Split('\\', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    private static int ComputeTotalCounts(MutableNode node)
    {
        int sum = node.DirectCount;
        foreach (var child in node.Children.Values)
        {
            sum += ComputeTotalCounts(child);
        }
        node.TotalCount = sum;
        return sum;
    }

    private static void SyncChildren(
        ObservableCollection<GroupTreeNodeViewModel> target,
        IEnumerable<MutableNode> desiredNodes,
        string? currentSelectedPath,
        ref bool selectedFound)
    {
        var ordered = desiredNodes
            .OrderBy(n => n.FullPath == string.Empty ? 0 : 1)
            .ThenBy(n => n.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        var desiredPaths = ordered.Select(n => n.FullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);

        for (int i = target.Count - 1; i >= 0; i--)
        {
            if (target[i].FullPath == null || !desiredPaths.Contains(target[i].FullPath!))
            {
                target.RemoveAt(i);
            }
        }

        for (int idx = 0; idx < ordered.Count; idx++)
        {
            var desired = ordered[idx];
            var existingIdx = -1;
            for (int j = 0; j < target.Count; j++)
            {
                if (string.Equals(target[j].FullPath, desired.FullPath, StringComparison.OrdinalIgnoreCase))
                {
                    existingIdx = j;
                    break;
                }
            }

            GroupTreeNodeViewModel vm;
            if (existingIdx >= 0)
            {
                vm = target[existingIdx];
                vm.Name = desired.Name;
                vm.Count = desired.TotalCount;
                if (existingIdx != idx)
                {
                    target.Move(existingIdx, idx);
                }
            }
            else
            {
                bool shouldSelect = currentSelectedPath != null
                    && string.Equals(currentSelectedPath, desired.FullPath, StringComparison.OrdinalIgnoreCase);
                vm = new GroupTreeNodeViewModel(desired.Name, desired.FullPath, desired.TotalCount, shouldSelect);
                target.Insert(idx, vm);
            }

            if (currentSelectedPath != null
                && string.Equals(currentSelectedPath, vm.FullPath, StringComparison.OrdinalIgnoreCase))
            {
                selectedFound = true;
            }

            SyncChildren(vm.Children, desired.Children.Values, currentSelectedPath, ref selectedFound);
        }
    }
}
