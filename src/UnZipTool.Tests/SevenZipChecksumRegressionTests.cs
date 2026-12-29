using System.Buffers.Binary;
using System.Security.Cryptography;
using ICSharpCode.SharpZipLib.Checksum;
using UnZipTool.Core.Models;
using UnZipTool.Core.Services;
using Xunit;

namespace UnZipTool.Tests;

public sealed class SevenZipChecksumRegressionTests
{
    [Fact]
    public async Task CreatedArchive_HasStandardIndependentHeaderChecksumsAndExactPayloads()
    {
        var root=Path.Combine(Path.GetTempPath(),"filebox-7z-checksum-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var source=Path.Combine(root,"source");
            Directory.CreateDirectory(source);
            var payload=new byte[128*1024+7];
            new Random(731).NextBytes(payload);
            await File.WriteAllBytesAsync(Path.Combine(source,"档案.bin"),payload);
            await File.WriteAllBytesAsync(Path.Combine(source,"empty.txt"),[]);
            var archive=Path.Combine(root,"created.7z");
            await new ArchiveCreateService().CreateAsync(new ArchiveCreateOptions(
                [source],archive,Format:ArchiveWriteFormat.SevenZip,IncludeRootFolder:false));

            var encoded=await File.ReadAllBytesAsync(archive);
            Assert.True(encoded.Length>=32);
            Assert.Equal(new byte[]{0x37,0x7A,0xBC,0xAF,0x27,0x1C},encoded[..6]);
            // Independent checksum implementation already used by the product.
            var checksum=new Crc32();
            checksum.Update(new ArraySegment<byte>(encoded,12,20));
            Assert.Equal(BinaryPrimitives.ReadUInt32LittleEndian(encoded.AsSpan(8,4)),(uint)checksum.Value);

            var headerOffset=BinaryPrimitives.ReadUInt64LittleEndian(encoded.AsSpan(12,8));
            var headerSize=BinaryPrimitives.ReadUInt64LittleEndian(encoded.AsSpan(20,8));
            Assert.True(headerSize>0);
            Assert.Equal((ulong)encoded.Length,checked(32UL+headerOffset+headerSize));
            checksum.Reset();
            checksum.Update(new ArraySegment<byte>(encoded,checked((int)(32+headerOffset)),checked((int)headerSize)));
            Assert.Equal(BinaryPrimitives.ReadUInt32LittleEndian(encoded.AsSpan(28,4)),(uint)checksum.Value);

            var output=Path.Combine(root,"output");
            await new ArchiveService().ExtractToDirectoryAsync(archive,output);
            Assert.Equal(2,Directory.GetFiles(output,"*",SearchOption.AllDirectories).Length);
            Assert.Equal(SHA256.HashData(payload),SHA256.HashData(await File.ReadAllBytesAsync(Path.Combine(output,"档案.bin"))));
            Assert.Empty(await File.ReadAllBytesAsync(Path.Combine(output,"empty.txt")));
        }
        finally
        {
            // The only recursively deleted tree is the unique root created above.
            Directory.Delete(root,recursive:true);
        }
    }
}
