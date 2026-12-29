using System.Formats.Tar;
using System.Reflection;
using System.Text;
using UnZipTool.Core.Services;

namespace UnZipTool.Tests;

public sealed class EngineTarMetadataFramingTests
{
    private static Stream Wrap(Stream input) => (Stream)Activator.CreateInstance(
        typeof(ArchiveService).Assembly.GetType("UnZipTool.Core.IO.TarMetadataValidationStream", true)!, input)!;

    [Theory]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(511)]
    [InlineData(4096)]
    public void ValidUtf8RecordsSurviveArbitraryShortReads(int chunk)
    {
        var bytes = Fixture(Record("path=中文/内容.txt") + Record("comment=value=with=equals") + Record("comment=") + Record("comment=line1\nline2"));
        using var source = new MemoryStream(bytes);
        using var validated = Wrap(source);
        var buffer = new byte[chunk];
        using var output = new MemoryStream();
        int received;
        while ((received = validated.Read(buffer)) > 0) output.Write(buffer, 0, received);
        Assert.Equal(bytes, output.ToArray());
        Assert.True(source.CanRead); // Wrapper does not own the input.
    }

    [Theory]
    [InlineData("X3 path=a\n")]
    [InlineData("999 path=a\n")]
    [InlineData("9999999999999999999999999 path=a\n")]
    [InlineData("0 path=a\n")]
    [InlineData("9 =value\n")]
    [InlineData("9 key=abX")]
    [InlineData("11 key=ab\n")]
    [InlineData("10 key=\0b\n")]
    public void InvalidRecordBoundariesFailClosed(string record)
    {
        using var input = new MemoryStream(Fixture(record));
        using var validated = Wrap(input);
        Assert.Throws<System.IO.InvalidDataException>(() => validated.CopyTo(Stream.Null));
    }

    [Fact]
    public void OversizedMetadataFailsFromHeaderBeforeBodyAllocation()
    {
        var bytes = Fixture(Record("path=a"));
        WriteSize(bytes, 8 * 1024 * 1024 + 1);
        using var input = new MemoryStream(bytes);
        using var validated = Wrap(input);
        Assert.Throws<System.IO.InvalidDataException>(() => validated.Read(new byte[512]));
        Assert.Equal(512, input.Position);
    }

    [Fact]
    public void MetadataCannotBeSkippedBySeekingButOrdinaryPayloadCan()
    {
        using var input = new MemoryStream(Fixture(Record("path=a")));
        using var validated = Wrap(input);
        validated.ReadExactly(new byte[512]);
        Assert.Throws<System.IO.IOException>(() => validated.Position = 1024);
        var ordinary = Fixture("not metadata");
        ordinary[156] = (byte)'0';
        using var normalInput = new MemoryStream(ordinary);
        using var normal = Wrap(normalInput);
        normal.ReadExactly(new byte[512]);
        normal.Position = 1024;
        Assert.Equal(1024, normal.Position);
    }

    [Fact]
    public void NegativeAndOverflowingBase256SizeFailBeforeBody()
    {
        foreach (bool negative in new[] { false, true })
        {
            var bytes = Fixture(Record("path=a"));
            Array.Fill(bytes, (byte)255, 124, 12);
            bytes[124] = negative ? (byte)255 : (byte)128;
            using var input = new MemoryStream(bytes);
            using var validated = Wrap(input);
            Assert.Throws<System.IO.InvalidDataException>(() => validated.Read(new byte[512]));
        }
    }

    [Fact]
    public void PositiveBase256MetadataSizeRemainsReadable()
    {
        var record = Record("path=a");
        var bytes = Fixture(record);
        Array.Clear(bytes, 124, 12);
        bytes[124] = 128;
        bytes[135] = (byte)Encoding.UTF8.GetByteCount(record);
        using var input = new MemoryStream(bytes);
        using var validated = Wrap(input);
        validated.CopyTo(Stream.Null);
        Assert.Equal(bytes.Length, validated.Position);
    }

    private static string Record(string value)
    {
        int count = Encoding.UTF8.GetByteCount(value) + 3;
        while (true)
        {
            int adjusted = Encoding.UTF8.GetByteCount(value) + count.ToString().Length + 2;
            if (adjusted == count) return count + " " + value + "\n";
            count = adjusted;
        }
    }
    private static byte[] Fixture(string records)
    {
        using var memory = new MemoryStream();
        using (var writer = new TarWriter(memory, TarEntryFormat.Pax, true))
            writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "a") { DataStream = new MemoryStream() });
        byte[] payload = Encoding.UTF8.GetBytes(records);
        var bytes = new byte[512 + (payload.Length + 511) / 512 * 512 + 1024];
        memory.ToArray().AsSpan(0, 512).CopyTo(bytes);
        payload.CopyTo(bytes, 512);
        WriteSize(bytes, payload.Length);
        return bytes;
    }
    private static void WriteSize(byte[] bytes, long size)
    {
        Encoding.ASCII.GetBytes(Convert.ToString(size, 8).PadLeft(11, '0') + "\0").CopyTo(bytes, 124);
        Array.Fill(bytes, (byte)' ', 148, 8);
        Encoding.ASCII.GetBytes(Convert.ToString(bytes.Take(512).Sum(b => (int)b), 8).PadLeft(6, '0') + "\0 ").CopyTo(bytes, 148);
    }
}
