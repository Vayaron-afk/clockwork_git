using Avalonia.Interactivity;

namespace ClockworkGit.Views;

// Cleaning up local branches whose upstream was deleted on the server.
public partial class MainWindow
{
    /// <summary>Показывает на кнопке Clean up число локальных веток с исчезнувшим upstream, кроме текущей.</summary>
    void UpdateCleanupLabel()
    {
        var gone = _refs.Count(r => r.Kind == RefKind.Local && r.IsGone && !r.IsHead);
        CleanupLabel.Text = gone > 0 ? $"Clean up ({gone})" : "Clean up";
    }

    /// <summary>Проверяет ветки с исчезнувшим upstream, показывает окно выбора и удаляет выбранные одной операцией.</summary>
    async void OnCleanupBranches(object? sender, RoutedEventArgs e) => await Do(async () =>
    {
        var repo = _repo!;
        SetStatus("Checking branches with a deleted remote branch…");
        var gone = await repo.GoneBranches();
        if (gone.Count == 0)
        {
            SetStatus("No local branches to clean up");
            await Dialogs.ShowMessage(this, "Clean up branches",
                "No local branches whose remote branch was deleted.\n\nFetch prunes deleted remote branches; run it first if the list looks out of date.");
            return;
        }
        SetStatus("");
        var chosen = await new BranchCleanupWindow(gone).ShowDialog<List<GoneBranch>?>(this);
        if (chosen is not { Count: > 0 }) return;

        var results = await repo.DeleteBranchesAsync(chosen);
        var deleted = results.Where(r => r.Error == null).Select(r => r.Branch).ToList();
        var failed = results.Where(r => r.Error != null).ToList();
        SetStatus(deleted.Count == 0 ? "No branches deleted"
            : $"Deleted {deleted.Count} branch(es): " + string.Join(", ", deleted.Select(b => $"{b.Name} {b.Hash[..8]}"))
              + "  (restore: git branch <name> <hash>; log: .git/clockwork-deleted-branches.log)");
        if (failed.Count > 0)
            await Dialogs.ShowMessage(this, "Some branches were not deleted",
                string.Join("\n", failed.Select(f => $"{f.Branch.Name}: {f.Error}")));
    });
}
