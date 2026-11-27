using Avalonia.Controls;
using Avalonia.Interactivity;

namespace ClockworkGit.Views;

/// <summary>Список веток с исчезнувшим upstream; возвращает выбранные для удаления ветки или null при отмене.</summary>
/// <remarks>Если среди выбранных есть невлитые ветки, перед закрытием запрашивается одно дополнительное подтверждение.</remarks>
public partial class BranchCleanupWindow : Window
{
    readonly List<GoneBranchRow> _rows = new();

    /// <summary>Инициализирует элементы XAML окна очистки веток.</summary>
    public BranchCleanupWindow()
    {
        InitializeComponent();
    }

    /// <summary>Создаёт окно для найденных веток; влитые ветки отмечены заранее.</summary>
    public BranchCleanupWindow(IEnumerable<GoneBranch> branches) : this()
    {
        foreach (var b in branches.OrderBy(b => b.IsMerged ? 0 : 1).ThenBy(b => b.Name, NaturalComparer.Instance))
        {
            var row = new GoneBranchRow(b);
            row.PropertyChanged += (_, _) => UpdateSummary();
            _rows.Add(row);
        }
        Items.ItemsSource = _rows;
        var merged = _rows.Count(r => r.Branch.IsMerged);
        HeaderText.Text = $"{_rows.Count} branch(es) with a deleted remote branch: {merged} merged, {_rows.Count - merged} with unmerged changes";
        UpdateSummary();
    }

    /// <summary>Обновляет счётчик выбранных веток и подпись кнопки удаления.</summary>
    void UpdateSummary()
    {
        var selected = _rows.Count(r => r.IsSelected);
        var risky = _rows.Count(r => r.IsSelected && !r.Branch.IsMerged);
        DeleteButton.Content = selected == 0 ? "Delete" : $"Delete {selected}";
        DeleteButton.IsEnabled = selected > 0;
        SummaryText.Text = risky > 0 ? $"{risky} selected branch(es) have unmerged changes" : "";
        SummaryText.Foreground = risky > 0 ? Avalonia.Media.Brushes.Goldenrod : Avalonia.Media.Brushes.Gray;
    }

    void SelectWhere(Func<GoneBranchRow, bool> predicate)
    {
        foreach (var r in _rows) r.IsSelected = predicate(r);
    }

    void OnSelectMerged(object? sender, RoutedEventArgs e) => SelectWhere(r => r.Branch.IsMerged);
    void OnSelectAll(object? sender, RoutedEventArgs e) => SelectWhere(_ => true);
    void OnSelectNone(object? sender, RoutedEventArgs e) => SelectWhere(_ => false);

    /// <summary>Закрывает окно с выбранными ветками; для невлитых веток сначала запрашивает подтверждение.</summary>
    async void OnDelete(object? sender, RoutedEventArgs e)
    {
        var selected = _rows.Where(r => r.IsSelected).Select(r => r.Branch).ToList();
        if (selected.Count == 0) return;
        var risky = selected.Where(b => !b.IsMerged).ToList();
        if (risky.Count > 0)
        {
            var names = string.Join("\n", risky.Take(10).Select(b => "  " + b.Name)) + (risky.Count > 10 ? $"\n  … and {risky.Count - 10} more" : "");
            if (!await Dialogs.Confirm(this, "Delete unmerged branches",
                    $"These branches have changes that are not in any main branch:\n\n{names}\n\n" +
                    "Their commits will only be recoverable by hash (listed in .git/clockwork-deleted-branches.log). Delete them anyway?",
                    "Delete"))
                return;
        }
        Close(selected);
    }

    void OnCancel(object? sender, RoutedEventArgs e) => Close(null);
}
