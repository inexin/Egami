using System.Security.Cryptography;

using Egami.FrameThreads;
using Egami.Heic.Hevc;
using Egami.Nal;
using Egami.Pixels;

namespace Egami.Heic.Tests;

/// <summary>Frame threads give the same frames as one thread, however far ahead of their references the pictures in flight get.</summary>
public class HevcFrameThreadTests
{
    /// <summary>A block whose vector points above the picture reads the reference's top row, so it waits for it.</summary>
    [Fact]
    public void PredictionFromAboveThePictureWaitsForTheReference()
    {
        HevcParameterSetStore store = new();
        HevcSliceHeader? header = null;
        foreach (ReadOnlyMemory<byte> unit in NalFraming.SplitAnnexB(File.ReadAllBytes(Path.Combine(HevcTestFiles.Corpus, "video", "hevc-inter-kvazaar.h265"))))
        {
            header = store.Parse(HevcNal.Parse(unit.Span), out _);
            if (header is not null)
            {
                break;
            }
        }

        (HevcSps sps, HevcPps pps) = store.Active(header!.PpsId);
        HevcPicture reference = new(sps, pps) { Progress = new FrameProgress() };
        reference.Progress.Reset(sps.Height, sps.Height);
        HevcPicture current = new(sps, pps);
        HevcSliceRefs refs = new([new HevcDpbPicture(reference, 0, 0)], [], [false], [], 1);

        // 128 luma rows up, in quarter samples in the high half: the whole block is above the picture.
        const int Mv = -128 * 4 << 16;
        Thread prediction = new(() => new HevcInter().Predict(current, refs, header, 0, 0, 8, 8, 1, 0, -1, Mv, 0)) { IsBackground = true };
        prediction.Start();
        bool early = prediction.Join(TimeSpan.FromMilliseconds(500));

        foreach (ushort[] plane in reference.Planes)
        {
            Array.Fill(plane, (ushort)200);
        }

        reference.Progress.Release();
        prediction.Join();

        Assert.False(early, "The prediction did not wait for the reference's top row.");
        Assert.Equal(200, current.Planes[0][0]);
    }

    /// <summary>
    /// With EGAMI_CORPUS=heic: conformance streams sent whole, so as many pictures are in flight as may be (taking each picture
    /// as soon as it is out would hold the decoder back), give the frames of one thread every time.
    /// </summary>
    [Theory]
    [InlineData("RPS_B")]
    [InlineData("RPS_E")]
    [InlineData("RPLM_B")]
    [InlineData("RPS_A")]
    [InlineData("RPS_C")]
    [InlineData("RPLM_A")]
    [Trait("Category", "Slow")]
    public void ConformanceStreamsSentWholeGiveTheFramesOfOneThread(string name)
    {
        if (HevcTestFiles.Cache() is not string cache)
        {
            return;
        }

        string path = Directory.GetFiles(Path.Combine(cache, "hevc", "HEVC_v1"), name + "_*", SearchOption.AllDirectories)[0];
        byte[] stream = File.ReadAllBytes(path);
        List<string> one = Decode(stream, 1);
        foreach (int threads in new[] { 8, 24, Environment.ProcessorCount * 2 })
        {
            for (int repeat = 0; repeat < 10; repeat++)
            {
                Assert.Equal(one, Decode(stream, threads));
            }
        }
    }

    private static List<string> Decode(byte[] stream, int threads)
    {
        using HevcStreamDecoder decoder = new(new HevcDecoderOptions { FrameThreads = true }, EgamiContext.Default with { MaxParallelism = threads });
        decoder.Send(stream);
        decoder.Flush();
        List<string> frames = [];
        while (decoder.NextFrame is { } info)
        {
            YuvRaster<byte> raster = YuvRaster.Create(info.Width, info.Height, info.Chroma, YuvColor.Bt709Limited);
            Assert.True(decoder.TryReceiveFrame(raster, out _));
            using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
            foreach (YuvPlane<byte> plane in new[] { raster.Y, raster.U!, raster.V! })
            {
                for (int y = 0; y < plane.Height; y++)
                {
                    hash.AppendData(plane.Row(y));
                }
            }

            frames.Add(Convert.ToHexString(hash.GetHashAndReset()));
        }

        return frames;
    }
}
