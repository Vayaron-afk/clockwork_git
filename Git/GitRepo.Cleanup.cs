namespace ClockworkGit.Git;

/// <summary>Поиск и удаление локальных веток, upstream которых удалён на сервере (например, после merge PR на GitHub).</summary>
public sealed partial class GitRepo
{
    /// <summary>Имена основных веток, с которыми сравниваются ветки при очистке.</summary>
    static readonly string[] MainlineNames = ["main", "master", "develop"];

    /// <summary>Журнал удалённых при очистке веток в каталоге Git: имя и хеш для восстановления через <c>git branch имя хеш</c>.</summary>
    public string DeletedBranchesLog => System.IO.Path.Combine(GitDir, "clockwork-deleted-branches.log");

    /// <summary>
    /// Находит локальные ветки с upstream в состоянии [gone], кроме текущей и открытых в других worktree, и для каждой проверяет,
    /// есть ли все её изменения в основной ветке её remote (main, master, develop).
    /// </summary>
    /// <remarks>
    /// Проверка идёт по содержимому, а не по истории: слияние ветки в основную через <c>git merge-tree</c> не должно ничего менять.
    /// Так распознаются и squash-merge, и rebase-merge на GitHub. Конфликт или любые изменения считаются несохранённой работой.
    /// </remarks>
    public async Task<List<GoneBranch>> GoneBranches()
    {
        var refs = await Refs();
        var current = await CurrentBranch();
        var inWorktrees = await WorktreeBranches();
        var result = new List<GoneBranch>();
        foreach (var r in refs.Where(r => r.Kind == RefKind.Local && r.IsGone))
        {
            var name = r.ShortName;
            if (name == current || r.IsHead || inWorktrees.Contains(r.FullName)) continue;
            var hash = await RevParse(r.FullName + "^{commit}");
            if (hash == null) continue;

            var bases = Mainlines(refs, r.UpstreamRemote);
            string? mergedInto = null;
            foreach (var b in bases)
                if (await ContainsChanges(b, hash)) { mergedInto = b; break; }

            var count = await Run("rev-list", "--count", hash, "--not", "--remotes");
            var info = (await Run("log", "-1", "--format=%s%x1f%cr", hash)).Output.TrimEnd('\r', '\n').Split('\x1f');
            result.Add(new GoneBranch(name, hash, r.UpstreamShort, mergedInto, bases,
                int.TryParse(count.Output.Trim(), out var n) ? n : 0,
                info.ElementAtOrDefault(0) ?? "", info.ElementAtOrDefault(1) ?? ""));
        }
        return result;
    }

    /// <summary>
    /// Удаляет выбранные ветки через <c>git branch -D</c>, но только если ветка всё ещё указывает на проверенный хеш.
    /// Каждая удалённая ветка дописывается в <see cref="DeletedBranchesLog"/>.
    /// </summary>
    /// <returns>Для каждой ветки: null при успехе или текст ошибки.</returns>
    public Task<List<(GoneBranch Branch, string? Error)>> DeleteBranchesAsync(IReadOnlyList<GoneBranch> branches) =>
        GitRunner.WithRepositoryLockAsync(Path, async scope =>
        {
            var results = new List<(GoneBranch, string?)>();
            foreach (var b in branches)
            {
                var now = await scope.Run("rev-parse", "--verify", "--quiet", "refs/heads/" + b.Name + "^{commit}");
                if (!now.Ok || now.Output.Trim() != b.Hash)
                {
                    results.Add((b, "the branch changed after the check; skipped"));
                    continue;
                }
                var r = await scope.Run("branch", "-D", b.Name);
                if (!r.Ok)
                {
                    results.Add((b, r.LastLine ?? "git branch -D failed"));
                    continue;
                }
                try
                {
                    await File.AppendAllTextAsync(DeletedBranchesLog,
                        $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}\t{b.Name}\t{b.Hash}\t{(b.IsMerged ? "merged into " + b.MergedInto : "NOT merged")}\n");
                }
                catch { /* журнал — подсказка для восстановления, его сбой не отменяет удаление */ }
                results.Add((b, null));
            }
            return results;
        });

    /// <summary>Полные имена веток (refs/heads/…), открытых в каком-либо worktree этого репозитория.</summary>
    async Task<HashSet<string>> WorktreeBranches()
    {
        var r = await Run("worktree", "list", "--porcelain");
        return r.Output.Split('\n')
            .Select(l => l.TrimEnd('\r'))
            .Where(l => l.StartsWith("branch "))
            .Select(l => l["branch ".Length..])
            .ToHashSet();
    }

    /// <summary>Основные ветки remote, которые есть локально: main, master, develop.</summary>
    static List<string> Mainlines(List<RefInfo> refs, string remote)
    {
        if (string.IsNullOrEmpty(remote)) remote = "origin";
        var remoteBranches = refs.Where(x => x.Kind == RefKind.Remote).Select(x => x.ShortName).ToHashSet();
        return MainlineNames.Select(n => remote + "/" + n).Where(remoteBranches.Contains).ToList();
    }

    /// <summary>Проверяет, что слияние <paramref name="commit"/> в <paramref name="mainline"/> не изменило бы дерево основной ветки.</summary>
    async Task<bool> ContainsChanges(string mainline, string commit)
    {
        var ancestor = await Run("merge-base", "--is-ancestor", commit, "refs/remotes/" + mainline);
        if (ancestor.Ok) return true;
        var merged = await Run("merge-tree", "--write-tree", "--no-messages", "refs/remotes/" + mainline, commit);
        if (!merged.Ok) return false; // конфликт или ошибка: считаем, что изменения не влиты
        var tree = merged.Output.Split('\n').FirstOrDefault()?.Trim();
        var mainTree = await RevParse("refs/remotes/" + mainline + "^{tree}");
        return tree != null && tree == mainTree;
    }

    async Task<string?> RevParse(string rev)
    {
        var r = await Run("rev-parse", "--verify", "--quiet", rev);
        return r.Ok ? r.Output.Trim() : null;
    }
}
