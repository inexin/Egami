using System.Diagnostics;

using Egami.Heic.Hevc;
using Egami.Nal;

namespace Egami.Heic.Tests;

/// <summary>Parameter sets that change within a picture, reference pictures that are missing, and large slice units.</summary>
public class HevcRobustnessTests
{
    private static HevcEncoderSettings Settings(int size) => new()
    {
        Width = size,
        Height = size,
        Wavefronts = false,
        MaxDecPicBufferingMinus1 = 15,
        MaxNumReorderPics = 1,
    };

    private static HevcNal[] ParameterSets(HevcEncoderSettings s) =>
        [HevcNal.Parse(HevcParameterWriter.Vps(s)), HevcNal.Parse(HevcParameterWriter.Sps(s)), HevcNal.Parse(HevcParameterWriter.Pps(s))];

    // A CRA picture's one I slice; only its header is read without sample decoding.
    private static HevcNal Cra(HevcEncoderSettings s, int poc, params (int Delta, bool Used)[] before) =>
        HevcNal.Parse(HevcParameterWriter.SliceNal(s, false, [[0x80]], new HevcSliceInfo { NalType = HevcNal.CraNut, Poc = poc, Before = before }));

    [Fact]
    public void MissingReferencesShareTheirSamples()
    {
        HevcEncoderSettings s = Settings(64);
        HevcSequenceDecoder decoder = new(SafetyLimits.Default) { DecodeSamples = false };
        List<HevcPicture> generated = [];
        decoder.PictureStarted = _ => generated.AddRange(decoder.Dpb.Pictures.Where(p => p.Generated).Select(p => p.Picture));
        List<(HevcDpbPicture Picture, int Poc)> output = [];
        foreach (HevcNal nal in (HevcNal[])[.. ParameterSets(s), Cra(s, 8, [.. Enumerable.Range(1, 8).Select(i => (-i, true))])])
        {
            decoder.Send(nal, output, TestContext.Current.CancellationToken);
        }

        decoder.Flush(output, TestContext.Current.CancellationToken);
        Assert.Equal(8, generated.Count);
        Assert.All(generated, p => Assert.Same(generated[0], p));
    }

    [Fact]
    public void PicturesDroppedBeforeOutputAreUsedAgain()
    {
        HevcEncoderSettings s = Settings(64);
        HevcSequenceDecoder decoder = new(SafetyLimits.Default) { DecodeSamples = false };
        HashSet<HevcPicture> pictures = [];
        decoder.PictureStarted = p => pictures.Add(p.Picture);
        List<(HevcDpbPicture Picture, int Poc)> output = [];
        foreach (HevcNal nal in ParameterSets(s))
        {
            decoder.Send(nal, output, TestContext.Current.CancellationToken);
        }

        // Each CRA picture after an end of sequence drops the one that waits for output.
        for (int i = 0; i < 20; i++)
        {
            decoder.Send(Cra(s, 0), output, TestContext.Current.CancellationToken);
            decoder.Send(HevcNal.Parse([HevcNal.Eos << 1, 1]), output, TestContext.Current.CancellationToken);
        }

        decoder.Flush(output, TestContext.Current.CancellationToken);
        Assert.InRange(pictures.Count, 1, 3);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SlicesOfOnePictureMustNameTheSameParameterSets(bool sequence)
    {
        // A 64x64 picture's first slice, then a second slice that names the parameter sets of a 512x512 one.
        HevcEncoderSettings small = Settings(64), large = Settings(512);
        HevcNal[] other = ParameterSets(large);
        HevcNal[] nals =
        [
            .. ParameterSets(small),
            Renumber(other[1], HevcNal.Sps, 16 + 8 + 96),
            Renumber(Renumber(other[2], HevcNal.Pps, 16), HevcNal.Pps, 16 + 3),
            HevcNal.Parse(HevcParameterWriter.SliceNal(small, false, [[0x80]])),
            SecondSlice(20, 64),
        ];

        Assert.Throws<CorruptDataException>(() =>
        {
            if (!sequence)
            {
                HevcDecoder.Decode(nals, SafetyLimits.Default, out _, cancellationToken: TestContext.Current.CancellationToken);
                return;
            }

            HevcSequenceDecoder decoder = new(SafetyLimits.Default) { DecodeSamples = false };
            List<(HevcDpbPicture Picture, int Poc)> output = [];
            foreach (HevcNal nal in nals)
            {
                decoder.Send(nal, output, TestContext.Current.CancellationToken);
            }
        });
    }

    // Replaces the ue(v) of 0 at a bit of the unit's RBSP (an id) with 1.
    private static HevcNal Renumber(HevcNal nal, int type, int at)
    {
        NalBitReader r = new(nal.Rbsp, 2);
        NalBitWriter w = new();
        int last = nal.Rbsp.Length - 1;
        while (nal.Rbsp[last] == 0)
        {
            last--;
        }

        long stop = (last * 8L) + 7 - System.Numerics.BitOperations.TrailingZeroCount(nal.Rbsp[last]);
        while (r.BitPosition < stop)
        {
            if (r.BitPosition == at)
            {
                Assert.Equal(0u, r.Ue("id"));
                w.Ue(1);
                continue;
            }

            w.Flag(r.Flag("bit"));
        }

        w.TrailingBits();
        return HevcNal.Parse([(byte)(type << 1), 1, .. NalFraming.Escape(w.ToArray())]);
    }

    // An IDR picture's second slice segment header, naming PPS 1, at a coding tree block address of addressBits bits' range.
    private static HevcNal SecondSlice(uint address, int ctbs)
    {
        NalBitWriter w = new();
        w.U(16, (HevcNal.IdrNLp << 9) | 1);
        w.Flag(false); // first_slice_segment_in_pic_flag
        w.Flag(false); // no_output_of_prior_pics_flag
        w.Ue(1); // slice_pic_parameter_set_id
        w.U(System.Numerics.BitOperations.Log2((uint)ctbs), address);
        w.Ue(HevcSliceHeader.I);
        w.Flag(false); // slice_sao_luma_flag
        w.Flag(false); // slice_sao_chroma_flag
        w.Se(0); // slice_qp_delta
        w.ByteAlignment();
        w.U(8, 0x80);
        return HevcNal.Parse(NalFraming.Escape(w.ToArray()));
    }

    // A slice whose first substream is zeros, so half its bytes are followed by an emulation prevention byte.
    private static (HevcNal Nal, HevcSliceHeader Header) TwoSubstreams(int zeros)
    {
        HevcEncoderSettings s = Settings(128) with { Wavefronts = true };
        HevcParameterSetStore store = new();
        foreach (HevcNal nal in ParameterSets(s))
        {
            store.Parse(nal, out _);
        }

        HevcNal slice = HevcNal.Parse(HevcParameterWriter.SliceNal(s, false, [new byte[zeros], [0x80]]));
        return (slice, store.Parse(slice, out _)!);
    }

    [Fact]
    public void EntryPointsCountEmulationPreventionBytes()
    {
        (HevcNal nal, HevcSliceHeader header) = TwoSubstreams(1001);
        Assert.Equal([header.DataStart, header.DataStart + 1001], HevcSliceDecoder.SubstreamStarts(nal, header));
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void SubstreamStartsTakeOnePassOverTheRemovedBytes()
    {
        (HevcNal nal, HevcSliceHeader header) = TwoSubstreams(100_000);
        var watch = Stopwatch.StartNew();
        int[] starts = HevcSliceDecoder.SubstreamStarts(nal, header);
        Assert.InRange(watch.Elapsed.TotalSeconds, 0, 1);
        Assert.Equal(header.DataStart + 100_000, starts[1]);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    public void APictureWhoseFirstSliceFailsIsDropped(int frameThreads)
    {
        // An IDR picture whose one slice is a P slice has nothing to predict from.
        HevcEncoderSettings s = Settings(64);
        HevcSequenceDecoder decoder = new(SafetyLimits.Default, 4) { FrameThreads = frameThreads };
        List<(HevcDpbPicture Picture, int Poc)> output = [];
        foreach (HevcNal nal in ParameterSets(s))
        {
            decoder.Send(nal, output, TestContext.Current.CancellationToken);
        }

        HevcNal slice = HevcNal.Parse(HevcParameterWriter.SliceNal(s, false, [[0x80]], new HevcSliceInfo { NalType = HevcNal.IdrNLp, SliceType = HevcSliceHeader.P }));
        for (int i = 0; i < 2; i++)
        {
            Assert.Throws<CorruptDataException>(() => decoder.Send(slice, output, TestContext.Current.CancellationToken));
        }

        decoder.Flush(output, TestContext.Current.CancellationToken);
        decoder.Close();
        Assert.Empty(output);
    }

    [Fact]
    public void ADecoderStartsWithAClearCoefficientBuffer()
    {
        List<HevcNal> nals = HevcTestFiles.ItemNals("hm-small.heic", 1);
        string clean = HevcDecodeTests.Md5(HevcDecoder.Decode(nals, SafetyLimits.Default, out _, 1, TestContext.Current.CancellationToken));

        // What a decode that stopped at damaged data can leave behind on this thread.
        HevcScratch.Current.Coefficients.AsSpan().Fill(1000);

        Assert.Equal(clean, HevcDecodeTests.Md5(HevcDecoder.Decode(nals, SafetyLimits.Default, out _, 1, TestContext.Current.CancellationToken)));
    }
}
