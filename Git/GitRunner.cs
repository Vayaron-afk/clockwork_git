using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;

namespace ClockworkGit.Git;

/// <summary>Запускает CLI Git с перенаправленными потоками, отключёнными запросами в терминале и редакторами Git.</summary>
/// <remarks>Графический вход через Git Credential Manager отключается отдельно, через <see cref="NoLoginPrompt"/>.</remarks>
public static class GitRunner
{
    static readonly ConcurrentDictionary<string, SemaphoreSlim> Gates = new(OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    /// <summary>Выполняет последовательность команд или обслуживание индекса без параллельных команд клиента в этом репозитории.</summary>
    internal static async Task<T> WithRepositoryLockAsync<T>(string repo, Func<GitCommandScope, Task<T>> action)
    {
        var key = Path.TrimEndingDirectorySeparator(Path.GetFullPath(repo));
        var gate = Gates.GetOrAdd(key, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync();
        try { return await action(new GitCommandScope(repo)); }
        finally { gate.Release(); }
    }

    /// <summary>Для фоновых запросов к серверу: завершаться с ошибкой вместо открытия входа через Git Credential Manager.</summary>
    public static readonly IReadOnlyDictionary<string, string> NoLoginPrompt = new Dictionary<string, string> { ["GCM_INTERACTIVE"] = "never" };

    /// <summary>Настраивает аргументы процесса без shell, текстовые потоки UTF-8 и переменные среды Git; переданные значения среды имеют приоритет.</summary>
    static ProcessStartInfo CreateStartInfo(string repo, IEnumerable<string> args, IReadOnlyDictionary<string, string>? env = null)
    {
        var psi = new ProcessStartInfo("git")
        {
            WorkingDirectory = repo,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            StandardInputEncoding = new UTF8Encoding(false),
        };
        foreach (var opt in new[] { "core.quotepath=off", "i18n.logOutputEncoding=UTF-8", "color.ui=never" })
        {
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add(opt);
        }
        foreach (var a in args) psi.ArgumentList.Add(a);
        psi.Environment["GIT_TERMINAL_PROMPT"] = "0";
        psi.Environment["GIT_EDITOR"] = "true";
        psi.Environment["GIT_SEQUENCE_EDITOR"] = "true";
        psi.Environment["GIT_MERGE_AUTOEDIT"] = "no";
        psi.Environment["GIT_OPTIONAL_LOCKS"] = "0";
        if (env != null)
            foreach (var (name, value) in env) psi.Environment[name] = value;
        return psi;
    }

    /// <summary>Запускает команду Git в указанном рабочем каталоге без передачи данных в стандартный ввод.</summary>
    public static Task<GitResult> RunAsync(string repo, params string[] args) => RunWithInputAsync(repo, null, args);

    /// <summary>Запускает команду Git и при необходимости передаёт текст в стандартный ввод.</summary>
    public static Task<GitResult> RunWithInputAsync(string repo, string? input, params string[] args) =>
        WithRepositoryLockAsync(repo, _ => RunCoreAsync(repo, input, null, args));

    /// <summary>Запускает команду с дополнительными переменными среды, например скриптовым GIT_SEQUENCE_EDITOR для интерактивного rebase.</summary>
    public static Task<GitResult> RunWithEnvAsync(string repo, IReadOnlyDictionary<string, string> env, params string[] args) =>
        WithRepositoryLockAsync(repo, _ => RunCoreAsync(repo, null, env, args));

    /// <summary>
    /// Фоновая сетевая команда (fetch, lfs locks): выполняется без блокировки клиента, чтобы медленный или зависший сервер
    /// не задерживал чтение статуса и diff, без окна входа GCM и с ограничением времени.
    /// </summary>
    /// <remarks>
    /// Не используйте для команд, меняющих индекс, HEAD или рабочие файлы: они должны идти через блокировку репозитория.
    /// По таймауту или отмене процесс Git завершается вместе с дочерними процессами (git-remote-https, ssh, sh).
    /// </remarks>
    public static Task<GitResult> RunBackgroundAsync(string repo, TimeSpan timeout, CancellationToken cancel, params string[] args) =>
        RunCoreAsync(repo, null, NoLoginPrompt, args, timeout, cancel);

    /// <summary>Запускает Git, считывает оба потока вывода, при необходимости передаёт ввод и возвращает результат выполнения.</summary>
    /// <remarks>
    /// Без <paramref name="timeout"/> и <paramref name="cancel"/> ожидание не ограничено. По таймауту или отмене дерево процессов
    /// завершается, а результат получает код -1 и признак <see cref="GitResult.TimedOut"/> или <see cref="GitResult.Canceled"/>.
    /// Исключение преобразуется в результат с кодом -1 и текстом ошибки.
    /// </remarks>
    internal static async Task<GitResult> RunCoreAsync(string repo, string? input, IReadOnlyDictionary<string, string>? env, string[] args,
        TimeSpan? timeout = null, CancellationToken cancel = default)
    {
        Process p;
        try { p = Process.Start(CreateStartInfo(repo, args, env))!; }
        catch (Exception ex) { return new GitResult(-1, "", ex.Message); }

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        if (timeout is { } t) limit.CancelAfter(t);
        using (p)
        {
            var output = p.StandardOutput.ReadToEndAsync();
            var error = p.StandardError.ReadToEndAsync();
            try
            {
                if (input != null) await p.StandardInput.WriteAsync(input.AsMemory(), limit.Token);
                p.StandardInput.Close();
                await p.WaitForExitAsync(limit.Token);
                return new GitResult(p.ExitCode, await output, await error);
            }
            catch (OperationCanceledException) when (limit.IsCancellationRequested)
            {
                await StopAsync(p);
                var timedOut = !cancel.IsCancellationRequested;
                var command = "git " + (args.FirstOrDefault() ?? "");
                var reason = timedOut ? $"{command} timed out after {FormatDuration(timeout!.Value)}" : $"{command} was cancelled";
                var drain = Task.Delay(DrainTimeout);
                var stderr = await DrainAsync(error, drain);
                return new GitResult(-1, await DrainAsync(output, drain), string.IsNullOrWhiteSpace(stderr) ? reason : stderr.TrimEnd() + "\n" + reason)
                {
                    TimedOut = timedOut,
                    Canceled = !timedOut,
                };
            }
            catch (Exception ex)
            {
                await StopAsync(p);
                return new GitResult(-1, "", ex.Message);
            }
        }
    }

    /// <summary>Завершает Git вместе с дочерними процессами и ждёт выхода не дольше пары секунд.</summary>
    static async Task StopAsync(Process p)
    {
        try { if (!p.HasExited) p.Kill(entireProcessTree: true); }
        catch { /* процесс уже завершился или недоступен */ }
        try
        {
            using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await p.WaitForExitAsync(wait.Token);
        }
        catch { /* не ждём бесконечно процесс, который не удалось завершить */ }
    }

    /// <summary>Сколько ждать закрытия потоков вывода после принудительного завершения Git.</summary>
    /// <remarks>
    /// На Windows процессы MSYS (sh, ssh, sleep из алиасов и хуков) могут не попасть в дерево процессов Git, пережить
    /// <c>Kill</c> и держать унаследованный канал вывода открытым, поэтому вывод дочитывается только в пределах этого времени.
    /// </remarks>
    static readonly TimeSpan DrainTimeout = TimeSpan.FromMilliseconds(500);

    /// <summary>Дочитывает поток после завершения процесса; если поток не закрылся до <paramref name="deadline"/>, возвращает пустую строку.</summary>
    static async Task<string> DrainAsync(Task<string> read, Task deadline)
    {
        if (await Task.WhenAny(read, deadline) != read) return "";
        try { return await read; }
        catch { return ""; }
    }

    static string FormatDuration(TimeSpan t) =>
        t.TotalSeconds < 60 ? $"{t.TotalSeconds:0.#} s" : $"{t.TotalMinutes:0.#} min";

    /// <summary>Запускает Git и возвращает исходный стандартный вывод при успехе или null при ошибке.</summary>
    public static Task<byte[]?> ReadBytesAsync(string repo, params string[] args) =>
        WithRepositoryLockAsync(repo, _ => ReadBytesCoreAsync(repo, args));

    static async Task<byte[]?> ReadBytesCoreAsync(string repo, string[] args)
    {
        try
        {
            using var p = Process.Start(CreateStartInfo(repo, args))!;
            p.StandardInput.Close();
            using var ms = new MemoryStream();
            var copy = p.StandardOutput.BaseStream.CopyToAsync(ms);
            var error = p.StandardError.ReadToEndAsync();
            await p.WaitForExitAsync();
            await copy;
            await error;
            return p.ExitCode == 0 ? ms.ToArray() : null;
        }
        catch
        {
            return null;
        }
    }
}
