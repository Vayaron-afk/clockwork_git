namespace ClockworkGit.Models;

/// <summary>Локальная ветка, upstream которой удалён на сервере (Git сообщает [gone]), с оценкой, безопасно ли её удалять.</summary>
/// <param name="Name">Короткое имя локальной ветки.</param>
/// <param name="Hash">Полный хеш вершины ветки на момент проверки; удаление сверяет его, чтобы не удалить ветку, изменившуюся после показа.</param>
/// <param name="Upstream">Короткое имя исчезнувшей upstream-ветки, например origin/1440945.</param>
/// <param name="MergedInto">Основная ветка, в которой уже есть все изменения этой ветки, или null, если таких нет.</param>
/// <param name="CheckedBases">Основные ветки, с которыми сравнивалась ветка, например origin/develop и origin/main.</param>
/// <param name="Unpushed">Число коммитов ветки, которых нет ни в одной ветке удалённых репозиториев.</param>
/// <param name="Subject">Тема последнего коммита ветки.</param>
/// <param name="Date">Дата последнего коммита в виде относительной строки Git, например «3 days ago».</param>
public sealed record GoneBranch(
    string Name, string Hash, string Upstream, string? MergedInto, IReadOnlyList<string> CheckedBases,
    int Unpushed, string Subject, string Date)
{
    /// <summary>Все изменения ветки уже есть в одной из основных веток: удаление ничего не теряет.</summary>
    public bool IsMerged => MergedInto != null;
}
