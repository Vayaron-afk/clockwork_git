using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace ClockworkGit.ViewModels;

/// <summary>Строка окна очистки веток: ветка, отметка для удаления и пояснение, безопасно ли её удалять.</summary>
public sealed class GoneBranchRow(GoneBranch branch) : Observable
{
    static readonly IBrush MergedBrush = new ImmutableSolidColorBrush(Color.Parse("#5fbf5f"));
    static readonly IBrush UnmergedBrush = new ImmutableSolidColorBrush(Color.Parse("#e0c050"));

    bool _isSelected = branch.IsMerged;

    /// <summary>Проверенная ветка.</summary>
    public GoneBranch Branch { get; } = branch;

    /// <summary>Отмечена ли ветка для удаления; по умолчанию отмечены только полностью влитые ветки.</summary>
    public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value); }

    /// <summary>Имя ветки.</summary>
    public string Name => Branch.Name;

    /// <summary>Значок состояния: ✓ для влитых веток, ⚠ для веток с изменениями, которых нет в основных ветках.</summary>
    public string Mark => Branch.IsMerged ? "✓" : "⚠";

    /// <summary>Цвет значка и пояснения.</summary>
    public IBrush MarkColor => Branch.IsMerged ? MergedBrush : UnmergedBrush;

    /// <summary>Пояснение: куда ветка влита или чего в основных ветках не хватает.</summary>
    public string StatusText => Branch.IsMerged
        ? $"merged into {Branch.MergedInto}"
        : (Branch.CheckedBases.Count == 0
              ? "no main branch to compare with"
              : "changes not in " + string.Join(", ", Branch.CheckedBases))
          + (Branch.Unpushed > 0 ? $" · {Branch.Unpushed} commit(s) not on any remote" : "");

    /// <summary>Последний коммит ветки: короткий хеш, тема и дата.</summary>
    public string LastCommit => $"{Branch.Hash[..Math.Min(8, Branch.Hash.Length)]}  {Branch.Subject}";

    /// <summary>Относительная дата последнего коммита.</summary>
    public string Date => Branch.Date;
}
