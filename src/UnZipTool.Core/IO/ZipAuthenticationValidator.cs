using System.Buffers;
using ICSharpCode.SharpZipLib.Zip;
using UnZipTool.Core.Exceptions;

using System.IO;

namespace UnZipTool.Core.IO;

/// <summary>Verify encrypted ZIP authentication before the existing decoder publishes any files.</summary>
internal static class ZipAuthenticationValidator
{
    public static void Validate(string path, string? password, CancellationToken token)
    {
        if (string.IsNullOrEmpty(password)) throw new ArchiveEncryptedException(path);
        try
        {
            using var input = ArchiveInput.OpenRead(path);
            using var zip = new ZipFile(input) { IsStreamOwner = false, Password = password };
            using var scope = ArchiveExpansionBudget.Begin(path);
            var buffer = ArrayPool<byte>.Shared.Rent(256 * 1024);
            try
            {
                for (var index = 0; index < zip.Count; index++)
                {
                    token.ThrowIfCancellationRequested();
                    var entry = zip[index];
                    ArchiveExpansionBudget.Current?.CheckDeclared(entry.Size);
                    if (!entry.IsFile || !entry.IsCrypted) continue;
                    using var decoder = zip.GetInputStream(index);
                    var crc = new ICSharpCode.SharpZipLib.Checksum.Crc32();
                    long decoded = 0;
                    int count;
                    while ((count = decoder.Read(buffer, 0, buffer.Length)) != 0)
                    {
                        token.ThrowIfCancellationRequested();
                        ArchiveExpansionBudget.Current?.Consume(count);
                        decoded = checked(decoded + count);
                        crc.Update(new ArraySegment<byte>(buffer, 0, count));
                    }
                    // The final read verifies AES's ten-byte HMAC in SharpZipLib.
                    if (decoded != entry.Size ||
                        (!(entry.AESKeySize > 0 && entry.Crc == 0) && crc.Value != entry.Crc))
                        throw new IOException("ZIP 内容校验失败。");
                }
            }
            finally { ArrayPool<byte>.Shared.Return(buffer); }
        }
        catch (ZipException error) when (error.Message.Contains("password", StringComparison.OrdinalIgnoreCase))
        { throw new ArchiveEncryptedException(path, error); }
        catch (Exception error) when (error is ICSharpCode.SharpZipLib.SharpZipBaseException or IOException or InvalidDataException)
        { throw new CorruptedArchiveException(path, error); }
    }
}
