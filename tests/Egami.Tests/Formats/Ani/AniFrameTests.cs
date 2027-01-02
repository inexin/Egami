using System.Buffers.Binary;

using Egami.Colors;
using Egami.Formats;
using Egami.Formats.Ani;
using Egami.Formats.Ico;
using Egami.Metadata;
using Egami.Pixels;

namespace Egami.Tests.Formats.Ani;

/// <summary>Plain bitmap frames, what metadata alone reads, hotspots, cancelling and what a save reports.</summary>
public class AniFrameTests
{
    [Theory]
    [InlineData(-2)]
    [InlineData(1)]
    [InlineData(2)]
    public void APlainBitmapFrameOfAnyHeightLoads(int height)
    {
        AniBuilder builder = new() { Flags = 0 };
        builder.Frames.Add(Dib(2, height, 0x40));

        using Raster<Rgba8> ani = Raster.Load<Rgba8>(builder.Build());

        Assert.Equal((2, Math.Abs(height)), (ani.Width, ani.Height));
        Assert.Equal(new Rgba8(0x40, 0x40, 0x40, 255), ani.Row(0)[0]);
        Assert.Empty(ani.Metadata.Warnings);
    }

    [Fact]
    public void RowsOfImpossibleSidesAreADamagedFrame()
    {
        AniBuilder builder = new() { Flags = 0, RawHeader = (int.MaxValue, int.MaxValue, 32) };
        builder.Frames.Add(AniBuilder.Cursor(1, default, 4));
        builder.Frames.Add([.. Enumerable.Repeat((byte)0xAA, 16)]);

        using Raster ani = Raster.Load(builder.Build());

        Assert.Equal((4, 4, 1), (ani.Width, ani.Height, ani.FrameCount));
        Assert.Contains(ani.Metadata.Warnings, w => w.Id == "Ani.FrameDamaged");
    }

    [Fact]
    public void StepsLeaveOutAFrameThatFailsToDecode()
    {
        AniBuilder builder = new();
        builder.Frames.Add(AniBuilder.Cursor(1, default, 4));
        builder.Frames.Add(PngCursorWithoutData());
        builder.Frames.Add(AniBuilder.Cursor(3, default, 4));

        using Raster ani = Raster.Load(builder.Build());

        Assert.Equal(2, ani.FrameCount);
        Assert.Equal([0, 2], Assert.IsType<AniDetails>(ani.Metadata.FormatDetails).Steps);
    }

    [Fact]
    public void MetadataAloneDecodesNoBitmapPixels()
    {
        byte[] bmp = new byte[14 + 40 + 1024 + 2];
        "BM"u8.CopyTo(bmp);
        BinaryPrimitives.WriteUInt32LittleEndian(bmp.AsSpan(10), 14 + 40 + 1024);
        WriteHeader(bmp.AsSpan(14), 4000, 4000, 8, 1);
        bmp[^1] = 1;
        AniBuilder builder = new() { Flags = 0 };
        builder.Frames.Add(bmp);
        EgamiContext context = EgamiContext.Default with { Limits = SafetyLimits.Default with { MaxTotalBytes = 1 << 20 } };

        Assert.Null(Record.Exception(() => Raster.ReadMetadata(builder.Build(), context)));
    }

    [Fact]
    public void ACoreHeaderFrameHasNoResolution()
    {
        byte[] dib = new byte[12 + (16 * 16 * 3)];
        BinaryPrimitives.WriteUInt32LittleEndian(dib, 12);
        BinaryPrimitives.WriteUInt16LittleEndian(dib.AsSpan(4), 16);
        BinaryPrimitives.WriteUInt16LittleEndian(dib.AsSpan(6), 16);
        BinaryPrimitives.WriteUInt16LittleEndian(dib.AsSpan(8), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(dib.AsSpan(10), 24);
        dib.AsSpan(12).Fill(0x40);
        AniBuilder builder = new() { Flags = 0 };
        builder.Frames.Add(dib);

        Assert.Null(Raster.ReadMetadata(builder.Build()).Resolution);
    }

    [Fact]
    public void ALargeHotspotScalesToTheFarEdge()
    {
        byte[] cursor = AniBuilder.Cursor(1, default, 1);
        BinaryPrimitives.WriteUInt16LittleEndian(cursor.AsSpan(10), ushort.MaxValue);
        AniBuilder builder = new() { Flags = 0 };
        builder.Frames.Add(cursor);
        builder.Frames.Add(Dib(40_000, 1, 0x40));

        using Raster<Rgba8> ani = Raster.Load<Rgba8>(builder.Build());

        Assert.Equal(39_999, Assert.IsType<IcoDetails>(ani.Frames[0].Metadata.FormatDetails).Hotspot!.Value.X);
    }

    [Fact]
    public async Task CancellingStopsTheFrames()
    {
        AniBuilder builder = new();
        builder.Frames.Add(AniBuilder.Cursor(1, default, 32));
        builder.Frames.Add(AniBuilder.Cursor(2, default, 32));
        using CancellationTokenSource source = new();
        using MemoryStream stream = new(builder.Build());
        EgamiContext context = EgamiContext.Default with { Memory = new CancelOnAllocation(source) };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => (await Raster.LoadAsync(stream, context, cancellationToken: source.Token)).Dispose());
    }

    [Theory]
    [InlineData(512, 1)]
    [InlineData(32, 5)]
    public void AProfileLossIsReportedAtMostOnceAndOnlyWhenItHappens(int size, int frames)
    {
        List<EgamiDiagnostic> seen = [];
        using Raster<Rgba8> raster = Raster.Create<Rgba8>(size, size, new EgamiContext { Diagnostics = seen.Add });
        for (int i = 1; i < frames; i++)
        {
            using Raster<Rgba8> next = AniBuilder.Pattern(size, size, i + 1);
            raster.Frames.Add(next.Frames[0]);
        }

        raster.Metadata.IccProfile = ColorProfile.DisplayP3.ToIcc();
        using MemoryStream stream = new();

        raster.Save(stream, AniFormat.Info);

        int reports = seen.Count(d => d.Id == "Save.MetadataDropped" && d.Message.Contains("ICC", StringComparison.Ordinal));
        using Raster loaded = Raster.Load(stream.ToArray());
        Assert.Equal(loaded.Metadata.IccProfile.IsEmpty ? 1 : 0, reports);
    }

    private static void WriteHeader(Span<byte> header, int width, int height, int bits, int compression)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(header, 40);
        BinaryPrimitives.WriteInt32LittleEndian(header[4..], width);
        BinaryPrimitives.WriteInt32LittleEndian(header[8..], height);
        BinaryPrimitives.WriteUInt16LittleEndian(header[12..], 1);
        BinaryPrimitives.WriteUInt16LittleEndian(header[14..], (ushort)bits);
        BinaryPrimitives.WriteUInt32LittleEndian(header[16..], (uint)compression);
    }

    private static byte[] Dib(int width, int height, byte value)
    {
        int stride = ((width * 24) + 31) / 32 * 4;
        byte[] dib = new byte[40 + (stride * Math.Abs(height))];
        WriteHeader(dib, width, height, 24, 0);
        dib.AsSpan(40).Fill(value);
        return dib;
    }

    private static byte[] PngCursorWithoutData()
    {
        using Raster<Rgba8> raster = AniBuilder.Pattern(4, 4, 2);
        using MemoryStream stream = new();
        raster.Save(stream, CurFormat.Info, new IcoWriterOptions { Encoding = Egami.Formats.Ico.IcoEntryEncoding.Png });
        byte[] file = stream.ToArray();
        int data = file.AsSpan().IndexOf("IDAT"u8) - 4;
        int length = BinaryPrimitives.ReadInt32BigEndian(file.AsSpan(data)) + 12;
        byte[] cut = [.. file[..data], .. file[(data + length)..]];
        BinaryPrimitives.WriteInt32LittleEndian(cut.AsSpan(14), cut.Length - 22);
        return cut;
    }
}
