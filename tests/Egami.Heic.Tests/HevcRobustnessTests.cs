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

    // cprms_present_flag 0: the second hrd_parameters() has the first's common fields, so its sub-layer has NAL parameters.
    [Fact]
    public void AVpsHrdWithoutCommonFieldsTakesThoseOfTheOneBefore()
    {
        NalBitWriter w = new();
        w.U(16, (HevcNal.Vps << 9) | 1);
        w.U(4, 0); // vps_video_parameter_set_id
        w.U(2, 3);
        w.U(6, 0);
        w.U(3, 0); // vps_max_sub_layers_minus1
        w.Flag(true);
        w.U(16, 0xFFFF);
        w.U(32, 0x01000000); // profile_tier_level, Main
        w.U(32, 0);
        w.U(32, 0);
        w.Flag(true); // vps_sub_layer_ordering_info_present_flag
        w.Ue(0);
        w.Ue(0);
        w.Ue(0);
        w.U(6, 0); // vps_max_layer_id
        w.Ue(0);
        w.Flag(true); // vps_timing_info_present_flag
        w.U(32, 1);
        w.U(32, 30);
        w.Flag(false);
        w.Ue(2); // vps_num_hrd_parameters
        for (int i = 0; i < 2; i++)
        {
            w.Ue(0); // hrd_layer_set_idx
            if (i == 0)
            {
                w.Flag(true); // nal_hrd_parameters_present_flag
                w.Flag(false); // vcl_hrd_parameters_present_flag
                w.Flag(false); // sub_pic_hrd_params_present_flag
                w.U(8, 0);
                w.U(15, 0);
            }
            else
            {
                w.Flag(false); // cprms_present_flag
            }

            w.Flag(true); // fixed_pic_rate_general_flag
            w.Ue(0);
            w.Ue(0); // cpb_cnt_minus1
            w.Ue(100);
            w.Ue(100);
            w.Flag(true);
        }

        w.Flag(false); // vps_extension_flag
        w.TrailingBits();

        new HevcParameterSetStore().Parse(HevcNal.Parse(NalFraming.Escape(w.ToArray())), out _);
    }

    [Theory]
    [InlineData(false, 2, false, false, false)] // sps_curr_pic_ref_enabled_flag 0, palette_mode_enabled_flag 0, then nothing on
    [InlineData(true, 2, false, false, false)] // sps_curr_pic_ref_enabled_flag
    [InlineData(false, 2, true, false, false)] // palette_mode_enabled_flag
    [InlineData(false, 2, false, true, false)] // motion_vector_resolution_control_idc
    [InlineData(false, 2, false, false, true)] // intra_boundary_filtering_disabled_flag
    public void ScreenContentCodingToolsOfTheSpsAreUnsupported(bool currentPictureReferencing, int idcBits, bool palette, bool resolution, bool noFilter)
    {
        List<bool> fields = [currentPictureReferencing, palette];
        if (palette)
        {
            fields.AddRange([true, true, true]); // the palette sizes, as far as the decoder reads them or not
        }

        fields.AddRange(Enumerable.Range(0, idcBits).Select(i => resolution && i == idcBits - 1));
        fields.Add(noFilter);
        Screen(currentPictureReferencing || palette || resolution || noFilter, sps: true, [.. fields]);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)] // pps_curr_pic_ref_enabled_flag
    [InlineData(false, true)] // residual_adaptive_colour_transform_enabled_flag
    public void ScreenContentCodingToolsOfThePpsAreUnsupported(bool currentPictureReferencing, bool colourTransform) =>
        Screen(currentPictureReferencing || colourTransform, sps: false, [currentPictureReferencing, colourTransform, false]);

    private static void Screen(bool unsupported, bool sps, bool[] fields)
    {
        HevcEncoderSettings s = new() { Width = 64, Height = 64 };
        (ushort[][] planes, int[] strides) = HevcEncoderTests.Synthetic(s, 1);
        HevcEncodedPicture encoded = HevcEncoder.Encode(s, planes, strides, TestContext.Current.CancellationToken);
        HevcNal[] nals =
        [
            HevcNal.Parse(encoded.Vps),
            HevcNal.Parse(sps ? HevcBits.WithScreenContentExtension(encoded.Sps, fields) : encoded.Sps),
            HevcNal.Parse(sps ? encoded.Pps : HevcBits.WithScreenContentExtension(encoded.Pps, fields)),
            HevcNal.Parse(encoded.Slice),
        ];

        void Decode() => HevcDecoder.Decode(nals, SafetyLimits.Default, out _, cancellationToken: TestContext.Current.CancellationToken);
        if (unsupported)
        {
            Assert.Throws<UnsupportedFormatException>(Decode);
        }
        else
        {
            Decode();
        }
    }

    // A decoder keeps the CU chroma QP offset of a slice that codes one; a slice that does not must not take it.
    [Fact]
    public void ASliceWithoutCuChromaQpOffsetsTakesNoneFromTheSliceBefore()
    {
        List<HevcNal> nals = HevcTestFiles.ItemNals("hm-small.heic", 1);
        HevcPicture clean = HevcDecoder.Decode(nals, SafetyLimits.Default, out _, 1, TestContext.Current.CancellationToken);

        HevcParameterSetStore store = new();
        List<HevcSegment> segments = [];
        HevcPicture? picture = null;
        foreach (HevcNal nal in nals)
        {
            if (store.Parse(nal, out _) is HevcSliceHeader header)
            {
                (HevcSps sps, HevcPps pps) = store.Active(header.PpsId);
                picture ??= new HevcPicture(sps, pps);
                segments.Add(new HevcSegment(nal, header, header, header.SegmentAddress, HevcSliceDecoder.SubstreamStarts(nal, header), 0));
            }
        }

        Assert.Single(segments);
        segments[0].EndTs = picture!.Layout.TsToRs.Length;
        HevcSliceDecoder decoder = new(picture);
        foreach (string field in (string[])["_cuQpOffsetCb", "_cuQpOffsetCr"])
        {
            typeof(HevcSliceDecoder).GetField(field, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(decoder, 6);
        }

        HevcChainSet set = new(HevcDecoder.Chains(picture, segments), 1, TestContext.Current.CancellationToken);
        foreach (HevcChain chain in set.Chains)
        {
            decoder.DecodeChain(chain, set);
        }

        HevcLoopFilter.Apply(picture, 1, TestContext.Current.CancellationToken);
        Assert.Equal(HevcDecodeTests.Md5(clean), HevcDecodeTests.Md5(picture));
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
