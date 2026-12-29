using System.IO;

namespace UnZipTool.Core.Organizing;

/// <summary>阻止执行整份计划的原因分类（界面按这个分类给出本地化文案）。</summary>
public enum OrganizeBlockerKind
{
    /// <summary>计划本身不允许移动（含"预览后又换了目录"这类情况）。</summary>
    PlanNotMovable,

    /// <summary>解压目录不可用（不存在 / 是盘根 / 是目录链接）。</summary>
    RootUnusable,

    /// <summary>待移动的文件不能确认"就是本次从这个压缩包解出来的"。</summary>
    SourceNotFromArchive,

    /// <summary>目标位置本身不合规（形状不对或落在解压目录之外）。</summary>
    TargetUnsafe,

    /// <summary>目标位置已经有同名文件或文件夹 —— 绝不覆盖。</summary>
    TargetExists,
}

/// <summary>一条阻止原因。</summary>
/// <param name="Kind">原因分类。</param>
/// <param name="Detail">具体对象（条目名 / 目标相对路径 / 说明片段）。</param>
public sealed record OrganizeBlocker(OrganizeBlockerKind Kind, string Detail);

/// <summary>单个条目在真正移动时失败。</summary>
/// <param name="EntryName">条目名。</param>
/// <param name="Reason">底层异常信息（供排查）。</param>
public sealed record OrganizeMoveFailure(string EntryName, string Reason);

/// <summary>一次整理执行的结果。</summary>
/// <param name="Executed">是否真的进入了移动阶段（false 表示被前置校验整体拦下）。</param>
/// <param name="Blockers">整体拦截原因；非空时一个文件都没动。</param>
/// <param name="MovedFiles">已移动到位的条目名。</param>
/// <param name="Failures">移动过程中失败的条目。</param>
public sealed record OrganizeExecutionResult(
    bool Executed,
    IReadOnlyList<OrganizeBlocker> Blockers,
    IReadOnlyList<string> MovedFiles,
    IReadOnlyList<OrganizeMoveFailure> Failures)
{
    public SmartOrganizeUndoJournal? UndoJournal { get; init; }
}

/// <summary>
/// 安全移动执行器。
///
/// ## 设计取舍：先全量校验，再动手
///
/// 只要有一条不通过前置校验，就**一个文件都不移动**并把原因全部列出来。
/// 理由是：用户在预览里确认的是"这一整份计划"，移动一半会得到一份谁都没确认过的
/// 目录状态；而且一旦移动了一半再发现问题，回滚同样要写一堆代码，回滚本身也会出错。
///
/// ## 五道闸门
///
/// 1. **只对允许移动的计划动手**：<see cref="SmartOrganizePlan.IsMovable"/> 为 false 直接拒绝，
///    并且要求计划里的解压目录与本次传入的目录一致（防止"预览 A 目录、执行 B 目录"）；
/// 2. **不越界**：目标路径必须严格落在解压目录之内，且形状必须是
///    <c>分类目录/文件名</c> 两段（分类目录名由本程序自己算，不接受计划里带来的任意路径）；
/// 3. **不覆盖**：目标已存在（文件或目录）一律拒绝，绝不 <c>overwrite: true</c>；
/// 4. **只动"本次解压出来的那些文件"**：条目必须出现在压缩包的条目表里、
///    源文件必须存在、**字节数必须与压缩包里记录的一致**、不能是链接；
/// 5. **不碰链接**：解压目录、分类目录、源文件任一层是重解析点（符号链接 / junction）
///    都不执行 —— 否则"在目录内"这句话就没有意义了。
/// </summary>
public sealed class SmartOrganizeExecutor
{
    private readonly Func<OrganizeCategory, string> _folderName;

    /// <summary>构造函数。</summary>
    /// <param name="folderName">分类 → 目标文件夹名；必须与生成计划时用的一致。</param>
    public SmartOrganizeExecutor(Func<OrganizeCategory, string>? folderName = null)
        => _folderName = folderName ?? OrganizeCategories.DefaultFolderName;

    /// <summary>
    /// 执行整理。
    /// </summary>
    /// <param name="plan">要执行的计划。</param>
    /// <param name="rootDirectory">解压目录（本次实际解压到的目录）。</param>
    /// <param name="archiveEntryNames">
    /// 压缩包当前的条目名清单（来自 <c>OpenArchive</c>）。
    /// 只有在这个集合里的条目才允许被移动。
    /// </param>
    public OrganizeExecutionResult Execute(
        SmartOrganizePlan plan,
        string rootDirectory,
        IReadOnlyCollection<string> archiveEntryNames,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(archiveEntryNames);

        cancellationToken.ThrowIfCancellationRequested();
        var blockers = new List<OrganizeBlocker>();

        if (!plan.IsMovable || plan.Suggestions.Count == 0)
        {
            blockers.Add(new OrganizeBlocker(OrganizeBlockerKind.PlanNotMovable, plan.Reason.ToString()));
            return new OrganizeExecutionResult(false, blockers, [], []);
        }

        if (!TryResolveRoot(rootDirectory, out var root, out var rootProblem))
        {
            blockers.Add(new OrganizeBlocker(OrganizeBlockerKind.RootUnusable, rootProblem));
            return new OrganizeExecutionResult(false, blockers, [], []);
        }

        // 预览之后用户可能改了「解压到」路径：计划与执行目录不一致时拒绝执行
        if (plan.RootDirectory is { Length: > 0 } plannedRoot
            && (!TryResolveRoot(plannedRoot, out var expectedRoot, out _)
                || !string.Equals(expectedRoot, root, StringComparison.OrdinalIgnoreCase)))
        {
            blockers.Add(new OrganizeBlocker(OrganizeBlockerKind.PlanNotMovable, "root-changed"));
            return new OrganizeExecutionResult(false, blockers, [], []);
        }

        var entries = new HashSet<string>(archiveEntryNames, StringComparer.Ordinal);
        var uniqueNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var sources = new string[plan.Suggestions.Count];
        var targets = new string[plan.Suggestions.Count];

        for (var i = 0; i < plan.Suggestions.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var suggestion = plan.Suggestions[i];

            // ① 条目必须来自这个压缩包，且是"扁平"的单段文件名
            if (!IsFlatEntryName(suggestion.EntryName) || !entries.Contains(suggestion.EntryName)
                || !uniqueNames.Add(suggestion.EntryName))
            {
                blockers.Add(new OrganizeBlocker(OrganizeBlockerKind.SourceNotFromArchive, suggestion.EntryName));
                continue;
            }

            // ② 源文件必须真的存在，且与压缩包里记录的大小一致
            var source = Path.Combine(root, suggestion.EntryName);
            if (!IsInside(root, source) || !IsSourceSafe(source, suggestion.Size))
            {
                blockers.Add(new OrganizeBlocker(OrganizeBlockerKind.SourceNotFromArchive, suggestion.EntryName));
                continue;
            }

            // ③ 目标形状必须是 分类目录/文件名，且分类目录由本程序自己算出来
            var folderName = _folderName(suggestion.Category);
            var expectedTarget = folderName + "/" + suggestion.EntryName;
            if (suggestion.Category == OrganizeCategory.Other || !IsFlatEntryName(folderName)
                || !string.Equals(
                    suggestion.TargetRelativePath.Replace('\\', '/'),
                    expectedTarget,
                    StringComparison.Ordinal))
            {
                blockers.Add(new OrganizeBlocker(OrganizeBlockerKind.TargetUnsafe, suggestion.TargetRelativePath));
                continue;
            }

            var target = Path.Combine(root, expectedTarget.Replace('/', Path.DirectorySeparatorChar));
            if (!IsInside(root, target))
            {
                blockers.Add(new OrganizeBlocker(OrganizeBlockerKind.TargetUnsafe, suggestion.TargetRelativePath));
                continue;
            }

            // ④ 目标已存在 → 拒绝（文件、目录都算）
            if (File.Exists(target) || Directory.Exists(target))
            {
                blockers.Add(new OrganizeBlocker(OrganizeBlockerKind.TargetExists, suggestion.TargetRelativePath));
                continue;
            }

            // ⑤ 分类目录若已存在，必须是普通目录
            var categoryDirectory = Path.GetDirectoryName(target)!;
            if (File.Exists(categoryDirectory) || IsLinkedDirectory(categoryDirectory))
            {
                blockers.Add(new OrganizeBlocker(OrganizeBlockerKind.TargetUnsafe, suggestion.TargetRelativePath));
                continue;
            }

            sources[i] = source;
            targets[i] = target;
        }

        if (blockers.Count > 0)
        {
            return new OrganizeExecutionResult(false, blockers, [], []);
        }

        var moved = new List<string>(plan.Suggestions.Count);
        var failures = new List<OrganizeMoveFailure>();
        var receipts = new List<OrganizeMoveReceipt>();

        void CheckCancellation()
        {
            if (!cancellationToken.IsCancellationRequested) return;
            if (receipts.Count > 0)
            {
                var rollback = new SmartOrganizeUndoJournal(root, receipts).Undo();
                if (!rollback.Executed || rollback.Failures.Count > 0)
                    throw new InvalidOperationException("整理已中止，部分文件无法自动还原，请检查分类目录。");
            }
            cancellationToken.ThrowIfCancellationRequested();
        }

        for (var i = 0; i < plan.Suggestions.Count; i++)
        {
            CheckCancellation();
            var suggestion = plan.Suggestions[i];

            try
            {
                var categoryDirectory = Path.GetDirectoryName(targets[i])!;
                if (SmartOrganizeUndoJournal.UnsafeChain(root) || IsLinkedDirectory(categoryDirectory))
                    throw new IOException("整理目录已改变。");

                if (!Directory.Exists(categoryDirectory))
                {
                    Directory.CreateDirectory(categoryDirectory);
                }

                // overwrite: false —— 万一在预检和执行之间冒出了同名文件，这里会抛异常而不是覆盖
                if (!IsSourceSafe(sources[i], suggestion.Size)
                    || SmartOrganizeUndoJournal.UnsafeChain(categoryDirectory))
                    throw new IOException("文件或目录在检查后发生变化。");

                var fingerprint = SmartOrganizeUndoJournal.Fingerprint(sources[i]);
                CheckCancellation();
                if (SmartOrganizeUndoJournal.UnsafeChain(categoryDirectory) || !IsSourceSafe(sources[i], suggestion.Size))
                    throw new IOException("文件或目录在检查后发生变化。");
                File.Move(sources[i], targets[i], overwrite: false);
                moved.Add(suggestion.EntryName);
                receipts.Add(new OrganizeMoveReceipt(suggestion.EntryName, sources[i], targets[i], fingerprint));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                failures.Add(new OrganizeMoveFailure(suggestion.EntryName, ex.Message));
            }
        }

        return new OrganizeExecutionResult(true, [], moved, failures)
        {
            UndoJournal = new SmartOrganizeUndoJournal(root, receipts),
        };
    }

    /// <summary>解压目录必须存在、不是盘根、不是重解析点。</summary>
    private static bool TryResolveRoot(string? rootDirectory, out string root, out string problem)
    {
        root = string.Empty;
        problem = "invalid-root";

        if (string.IsNullOrWhiteSpace(rootDirectory))
        {
            return false;
        }

        try
        {
            root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootDirectory));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            problem = "invalid-root";
            return false;
        }

        if (!Directory.Exists(root))
        {
            problem = "root-missing";
            return false;
        }

        var pathRoot = Path.GetPathRoot(root);
        if (!string.IsNullOrEmpty(pathRoot)
            && string.Equals(Path.TrimEndingDirectorySeparator(pathRoot), root, StringComparison.OrdinalIgnoreCase))
        {
            problem = "root-is-drive-root";
            return false;
        }

        if (SmartOrganizeUndoJournal.UnsafeChain(root))
        {
            problem = "root-is-link";
            return false;
        }

        problem = string.Empty;
        return true;
    }

    /// <summary>名字必须是单段、非绝对、不含冒号的纯文件名。</summary>
    private static bool IsFlatEntryName(string? entryName)
    {
        if (string.IsNullOrWhiteSpace(entryName))
        {
            return false;
        }

        if (Path.IsPathRooted(entryName) || entryName.Contains(':') || entryName.EndsWith('.')
            || entryName.EndsWith(' ') || entryName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            return false;
        }

        return !entryName.Replace('\\', '/').Contains('/');
    }

    /// <summary>目标是否在解压目录之内（前缀比较，防止 <c>..</c> 之类的越界）。</summary>
    private static bool IsInside(string root, string path)
    {
        var full = Path.GetFullPath(path);
        var prefix = root + Path.DirectorySeparatorChar;

        return full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsLinkedDirectory(string path)
    {
        try
        {
            // 失效的目录链接也必须阻止，Directory.Exists 在某些文件系统下会返回 false。
            return new DirectoryInfo(path).LinkTarget is not null
                   || (Directory.Exists(path) && SmartOrganizeUndoJournal.UnsafeChain(path));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    private static bool IsSourceSafe(string path, long expectedLength)
    {
        try
        {
            return File.Exists(path) && !SmartOrganizeUndoJournal.UnsafeChain(path)
                   && new FileInfo(path).Length == expectedLength;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
