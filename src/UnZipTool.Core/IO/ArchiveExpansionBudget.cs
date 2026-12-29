using System.IO;

namespace UnZipTool.Core.IO;

/// <summary>Optional local policy for pre-reading and extracting an archive. Nested scopes only tighten it.</summary>
public static class ArchiveReadLimits
{
    private static readonly AsyncLocal<Scope?> Ambient = new();
    internal static long MaximumBytes => Ambient.Value?.MaximumBytes ?? long.MaxValue;
    internal static CancellationToken Token => Ambient.Value?.Token ?? default;

    public static IDisposable Begin(long maximumBytes, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maximumBytes);
        var scope = new Scope(Ambient.Value, maximumBytes, cancellationToken);
        Ambient.Value = scope;
        return scope;
    }

    private sealed class Scope : IDisposable
    {
        private readonly Scope? _parent;
        private readonly CancellationTokenSource? _linked;
        private bool _disposed;
        public long MaximumBytes { get; }
        public CancellationToken Token { get; }

        public Scope(Scope? parent, long maximumBytes, CancellationToken token)
        {
            _parent = parent;
            MaximumBytes = Math.Min(maximumBytes, parent?.MaximumBytes ?? long.MaxValue);
            var outer = parent?.Token ?? default;
            if (outer.CanBeCanceled && token.CanBeCanceled && outer != token)
                _linked = CancellationTokenSource.CreateLinkedTokenSource(outer, token);
            Token = _linked?.Token ?? (token.CanBeCanceled ? token : outer);
        }

        public void Dispose()
        {
            if (_disposed) return;
            if (Ambient.Value != this) throw new InvalidOperationException("请按创建的相反顺序关闭解压范围。");
            _disposed = true;
            Ambient.Value = _parent;
            _linked?.Dispose();
        }
    }
}

/// <summary>Per-operation limits include all written entries.</summary>
internal sealed class ArchiveExpansionBudget
{
    private const long DefaultMaximumBytes = 1L << 40;
    private const long DefaultMaximumRatio = 10_000;
    private static readonly AsyncLocal<ArchiveExpansionBudget?> Ambient = new();
    public static ArchiveExpansionBudget? Current => Ambient.Value;
    private readonly long _maximumBytes;
    private readonly long _ratioBytes;
    private readonly long _localLimit = ArchiveReadLimits.MaximumBytes;
    private readonly CancellationToken _token = ArchiveReadLimits.Token;
    private long _written;

    public ArchiveExpansionBudget(long compressedBytes, long maximumBytes, long maximumRatio)
    {
        if (compressedBytes < 0 || maximumBytes < 0 || maximumRatio <= 0) throw new ArgumentOutOfRangeException();
        _maximumBytes = maximumBytes;
        _ratioBytes = compressedBytes > long.MaxValue / maximumRatio ? long.MaxValue : compressedBytes * maximumRatio;
    }

    public static ArchiveExpansionBudget ForLength(long compressedBytes) =>
        new(compressedBytes, DefaultMaximumBytes, DefaultMaximumRatio);

    public static IDisposable Begin(string archivePath)
    {
        ArchiveReadLimits.Token.ThrowIfCancellationRequested();
        using var input = ArchiveInput.OpenRead(archivePath);
        var previous = Ambient.Value;
        Ambient.Value = ForLength(ArchiveInput.CompressedLength(archivePath, input));
        return new Scope(previous);
    }

    public void CheckDeclared(long bytes)
    {
        _token.ThrowIfCancellationRequested();
        if (bytes > _localLimit) throw new Exceptions.ArchiveExpansionLimitException(_localLimit);
        CheckDecodedLength(bytes);
    }

    // TAR headers and alignment bytes consume decoder resources, but they are
    // not files on disk. Apply the hard technical guard to those bytes too.
    public void CheckDecodedLength(long bytes)
    {
        _token.ThrowIfCancellationRequested();
        if (bytes < 0) return;
        if (bytes > _maximumBytes) throw new IOException("解压总大小超过安全上限，已停止解压。");
        if (bytes > _ratioBytes) throw new IOException("解压内容超过压缩比上限，已停止解压。");
    }

    public void Consume(long bytes)
    {
        if (bytes < 0) throw new ArgumentOutOfRangeException(nameof(bytes));
        if (bytes > long.MaxValue - _written) throw new IOException("解压大小溢出，已停止解压。");
        CheckDeclared(_written + bytes);
        _written += bytes;
    }

    private sealed class Scope(ArchiveExpansionBudget? previous) : IDisposable
    {
        public void Dispose() => Ambient.Value = previous;
    }
}
