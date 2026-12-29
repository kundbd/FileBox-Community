namespace UnZipTool.Core.Organizing;

/// <summary>分类判断所依据的信息。</summary>
public enum OrganizeBasis
{
    /// <summary>文件扩展名。</summary>
    Extension,

    /// <summary>文件名里的关键词（如「发票」「setup」）。</summary>
    FileName,

    /// <summary>压缩包内的原路径（如「照片/2024/」）。</summary>
    OriginalPath,

    /// <summary>无法判断。</summary>
    Unknown,
}
