using System.Diagnostics;

using Egami.Colors;
using Egami.Formats;
using Egami.Formats.Ico;
using Egami.Metadata;
using Egami.Pixels;

namespace Egami.Tests.Formats.Ani;

/// <summary>What an animated cursor's frames say beside their pixels: color, resolution and warnings.</summary>
public class AniMetadataTests
{
    [Fact]
    public void TheFramesProfileAndResolutionCarryOver()
    {
        byte[] data = Build(Frame(ColorProfile.DisplayP3), Frame(ColorProfile.DisplayP3));

        using Raster raster = Raster.Load(data);
        RasterMetadata read = Raster.ReadMetadata(data);

        ReadOnlyMemory<byte> icc = ColorProfile.DisplayP3.ToIcc();
        Assert.Equal(icc.ToArray(), raster.Metadata.IccProfile.ToArray());
        Assert.Equal(icc.ToArray(), read.IccProfile.ToArray());
        Assert.NotNull(raster.Metadata.Resolution);
        Assert.Equal(raster.Metadata.Resolution, read.Resolution);
        Assert.DoesNotContain(raster.Metadata.Warnings, w => w.Id == "Ani.ColorMismatch");
    }

    [Fact]
    public void FramesInDifferentColorsAreWarnedAbout()
    {
        using Raster raster = Raster.Load(Build(Frame(ColorProfile.DisplayP3), Frame(ColorProfile.AdobeRgb)));

        Assert.Contains(raster.Metadata.Warnings, w => w.Id == "Ani.ColorMismatch");
    }

    [Fact]
    public void AFramesDecodeWarningsAreKept()
    {
        // A wholly transparent cursor, whose AND mask is read as its alpha is 0 everywhere.
        using Raster<Rgba8> clear = Raster.Create<Rgba8>(4, 4);
        using MemoryStream stream = new();
        clear.Save(stream, CurFormat.Info);
        byte[] cursor = stream.ToArray();

        // The last 16 bytes are the AND mask's four rows.
        byte[] cut = cursor[..^16];
        BitConverter.TryWriteBytes(cut.AsSpan(14), cut.Length - 22);
        AniBuilder builder = new();
        builder.Frames.Add(cut);

        using Raster raster = Raster.Load(builder.Build());

        Assert.Contains(raster.Metadata.Warnings, w => w.Id == "Ico.MaskMissing");
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void ProbingVeryManySizesIsQuick()
    {
        AniBuilder builder = new();
        for (int frame = 0; frame < 8; frame++)
        {
            builder.Frames.Add(ManySizes(frame, 8000));
        }

        byte[] data = builder.Build();
        Stopwatch watch = Stopwatch.StartNew();

        Assert.Equal(64_000, Raster.Probe(data).ImageCount);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(3), $"{watch.Elapsed}");
    }

    // A cursor whose entries are bare core headers, each of another size.
    private static byte[] ManySizes(int frame, int count)
    {
        byte[] data = new byte[6 + (count * 30)];
        data[2] = 2;
        BitConverter.TryWriteBytes(data.AsSpan(4), (ushort)count);
        for (int i = 0; i < count; i++)
        {
            int offset = 6 + (count * 16) + (i * 14);
            BitConverter.TryWriteBytes(data.AsSpan(6 + (i * 16) + 8), 14);
            BitConverter.TryWriteBytes(data.AsSpan(6 + (i * 16) + 12), offset);
            BitConverter.TryWriteBytes(data.AsSpan(offset), 12);
            BitConverter.TryWriteBytes(data.AsSpan(offset + 4), (ushort)(1 + (i % 200)));
            BitConverter.TryWriteBytes(data.AsSpan(offset + 6), (ushort)(2 * (1 + (frame * 40) + (i / 200))));
            data[offset + 8] = 1;
            data[offset + 10] = 24;
        }

        return data;
    }

    private static byte[] Frame(ColorProfile profile)
    {
        using Raster<Rgba8> raster = AniBuilder.Pattern(8, 8, 1);
        raster.Metadata.IccProfile = profile.ToIcc();
        raster.Metadata.Resolution = new Resolution(96, 96, ResolutionUnit.PerInch);
        using MemoryStream stream = new();
        raster.Save(stream, CurFormat.Info, new IcoWriterOptions { Encoding = IcoEntryEncoding.Png });
        return stream.ToArray();
    }

    private static byte[] Build(params byte[][] frames)
    {
        AniBuilder builder = new();
        builder.Frames.AddRange(frames);
        return builder.Build();
    }
}
