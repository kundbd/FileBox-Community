using System;
using System.Collections.Generic;
using System.IO;

using UnZipTool.Core.Exceptions;
using UnZipTool.Core.Models;

namespace UnZipTool.Core.Services;

/// <summary>
/// 转换引擎注册表：探测本机有哪些引擎，并按「要转的文档类型」择优选用。
///
/// 择优规则（不是简单的"谁先注册用谁"）：
///   · 微软 Office 格式（.doc/.xls/.ppt）且装了 Office → 优先用 Office，
///     因为它对自家格式的排版还原最准；
///   · 其余情况 → 用 LibreOffice（格式覆盖更广）。
///
/// 这样客户装了 Office 就用 Office，没装也能靠 LibreOffice 干活，
/// 而不是"必须先装某一个才能用"。
/// </summary>
public sealed class ConverterEngineRegistry
{
    private readonly IReadOnlyList<IConverterEngine> _engines;

    /// <summary>默认注册表：LibreOffice + Microsoft Office。</summary>
    public ConverterEngineRegistry()
        : this([new LibreOfficeConverterEngine(), new MicrosoftOfficeConverterEngine()])
    {
    }

    /// <summary>可注入引擎列表（便于测试）。</summary>
    public ConverterEngineRegistry(IReadOnlyList<IConverterEngine> engines)
        => _engines = engines ?? throw new ArgumentNullException(nameof(engines));

    /// <summary>本机可用的引擎。</summary>
    public IReadOnlyList<IConverterEngine> AvailableEngines
        => _engines.Where(e => e.IsAvailable).ToList();

    /// <summary>全部已注册引擎（含不可用的），供界面列出安装指引。</summary>
    public IReadOnlyList<IConverterEngine> AllEngines => _engines;

    /// <summary>本机是否具备任何转换能力。</summary>
    public bool HasAnyEngine => _engines.Any(e => e.IsAvailable);

    /// <summary>
    /// 为指定文件挑一个可用引擎。
    /// </summary>
    /// <returns>可处理该文件的引擎；没有则返回 <see langword="null"/>。</returns>
    public IConverterEngine? SelectFor(string sourcePath, DocumentTargetFormat? target = null)
    {
        var kind = DocumentKinds.Detect(sourcePath);

        if (kind == DocumentKind.Unknown || kind == DocumentKind.Pdf)
        {
            return null;
        }

        var usable = _engines
            .Where(e => e.SupportsSource(sourcePath)
                        && (!target.HasValue || DocumentTargets.CanConvert(e.Kind, kind, target.Value)))
            .ToList();

        if (usable.Count == 0)
        {
            return null;
        }

        // 微软自家格式优先交给 Office：对 .docx 的排版还原通常好于 LibreOffice
        if (IsMicrosoftFormat(sourcePath))
        {
            var office = usable.FirstOrDefault(e => e.Kind == ConverterEngine.MicrosoftOffice);
            if (office is not null)
            {
                return office;
            }
        }

        return usable[0];
    }

    /// <summary>微软 Office 原生扩展名。</summary>
    private static bool IsMicrosoftFormat(string path)
        => Path.GetExtension(path).ToLowerInvariant()
            is ".doc" or ".docx" or ".xls" or ".xlsx" or ".ppt" or ".pptx";
}

/// <summary>
/// 文档转换门面：对外只暴露"能不能转、转一下"，内部自动挑引擎。
/// </summary>
public sealed class DocumentConverter : IDocumentConverter
{
    private readonly ConverterEngineRegistry _registry;

    /// <summary>用默认注册表构造。</summary>
    public DocumentConverter() : this(new ConverterEngineRegistry())
    {
    }

    /// <summary>注入注册表（便于测试）。</summary>
    public DocumentConverter(ConverterEngineRegistry registry)
        => _registry = registry ?? throw new ArgumentNullException(nameof(registry));

    /// <summary>注册表（供界面查询有哪些引擎）。</summary>
    public ConverterEngineRegistry Registry => _registry;

    /// <inheritdoc />
    public ConverterEngine ActiveEngine
        => _registry.AvailableEngines.FirstOrDefault()?.Kind ?? ConverterEngine.None;

    /// <inheritdoc />
    public System.Collections.Generic.IReadOnlyList<ConverterEngine> AvailableEngineKinds
        => _registry.AvailableEngines.Select(e => e.Kind).ToList();

    /// <inheritdoc />
    public bool IsAvailable => _registry.HasAnyEngine;

    /// <inheritdoc />
    public string UnavailableReason
    {
        get
        {
            if (_registry.HasAnyEngine)
            {
                return string.Empty;
            }

            // 把所有引擎的安装指引拼起来，让用户自己选装哪个
            var lines = new List<string> { "未检测到可用的文档转换引擎。请任装其一：" };
            lines.AddRange(_registry.AllEngines.Select(e => "· " + e.UnavailableReason));

            return string.Join("\n", lines);
        }
    }

    /// <inheritdoc />
    public string CapabilitySummary
    {
        get
        {
            var available = _registry.AvailableEngines;
            if (available.Count == 0)
            {
                return "当前不可用";
            }

            return string.Join("、", available.Select(e => ConvertResult.EngineName(e.Kind)));
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<ConverterEngine> AvailableEngineKindsFor(string sourcePath)
        => _registry.AllEngines.Where(e => e.SupportsSource(sourcePath)).Select(e => e.Kind).ToArray();

    /// <inheritdoc />
    public IConverterEngine? TrySelectEngine(string sourcePath)
        => _registry.SelectFor(sourcePath);

    /// <inheritdoc />
    public async Task<ConvertResult> ConvertAsync(
        ConvertOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);

        cancellationToken.ThrowIfCancellationRequested();
        var target = DocumentTargets.FromExtension(Path.GetExtension(options.DestinationPath))
            ?? throw new ArchiveServiceException("无法识别文档输出格式，请重新选择文件扩展名。");
        var engine = _registry.SelectFor(options.SourcePath, target);

        if (engine is null)
        {
            // 分情况给出可操作的提示，而不是笼统的"不支持"
            if (!_registry.HasAnyEngine)
            {
                throw new ArchiveServiceException(UnavailableReason);
            }

            if (_registry.SelectFor(options.SourcePath) is not null)
                throw new ArchiveServiceException($"当前引擎不支持将此文件转为{DocumentTargets.DisplayName(target)}。");

            var kind = DocumentKinds.Detect(options.SourcePath);
            var extension = Path.GetExtension(options.SourcePath);

            throw kind switch
            {
                DocumentKind.Pdf => new ArchiveServiceException(
                    "这已经是 PDF 了，无需转换。"),
                DocumentKind.Unknown => new ArchiveServiceException(
                    $"无法识别「{extension}」是什么类型的文档，暂不支持转换。"),
                _ => new ArchiveServiceException(
                    $"当前可用的引擎（{CapabilitySummary}）不支持转换{DocumentKinds.DisplayName(kind)}"
                    + $"（{extension}）。装一个 LibreOffice 可以覆盖更多格式。"),
            };
        }

        var timer = System.Diagnostics.Stopwatch.StartNew();
        await engine.ConvertAsync(options, cancellationToken).ConfigureAwait(false);

        return new ConvertResult(options.DestinationPath, engine.Kind, timer.Elapsed);
    }
}
