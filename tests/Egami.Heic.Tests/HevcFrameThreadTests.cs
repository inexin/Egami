using System.Collections.Concurrent;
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
    /// Lines a frame worker says are final do not change afterwards, without SAO and with a last CTB row shorter than the rest.
    /// </summary>
    [Theory]
    [InlineData(72)]
    [InlineData(80)]
    [InlineData(96)]
    [InlineData(128)]
    [InlineData(144)]
    public void PublishedRowsDoNotChangeWithoutSao(int height)
    {
        HevcEncoderSettings settings = new() { Width = 128, Height = height, Qp = 37, Effort = 4, Sao = false };
        (ushort[][] planes, int[] strides) = HevcEncoderTests.Synthetic(settings, 1);
        HevcEncodedPicture encoded = HevcEncoder.Encode(settings, planes, strides, TestContext.Current.CancellationToken);

        int pictures = AssertPublishedRowsStay([HevcNal.Parse(encoded.Vps), HevcNal.Parse(encoded.Sps), HevcNal.Parse(encoded.Pps), HevcNal.Parse(encoded.Slice)]);
        Assert.Equal(1, pictures);
    }

    /// <summary>With EGAMI_CORPUS=heic: no conformance stream's frame workers change a line after saying it is final.</summary>
    [Fact]
    [Trait("Category", "Slow")]
    public void ConformanceStreamsPublishOnlyFinalRows()
    {
        if (HevcTestFiles.Cache() is not string cache)
        {
            return;
        }

        int pictures = 0;
        foreach (string path in Directory.GetFiles(Path.Combine(cache, "hevc"), "*.bi*", SearchOption.AllDirectories))
        {
            if (Path.GetFileName(path).StartsWith('.'))
            {
                continue;
            }

            try
            {
                pictures += AssertPublishedRowsStay([.. NalFraming.SplitAnnexB(File.ReadAllBytes(path)).Select(u => HevcNal.Parse(u.Span))]);
            }
            catch (UnsupportedFormatException)
            {
                // The 16-bit and High Throughput streams.
            }
        }

        Assert.True(pictures > 1000, $"Only {pictures} pictures published rows before they were done.");
    }

    /// <summary>Decodes on frame workers and checks each published line; returns how many pictures published some early.</summary>
    private static int AssertPublishedRowsStay(List<HevcNal> nals)
    {
        // Per picture, its planes as they were when their lines were published, and how many luma lines that is. A picture's
        // planes are checked before they are decoded into again, and at the end.
        ConcurrentDictionary<HevcPicture, (ushort[][] Planes, int[] Lines, int Poc)> published = new();
        ConcurrentDictionary<HevcPicture, int> pocs = new();
        int pictures = 0;
        HevcSequenceDecoder decoder = new(SafetyLimits.Default) { FrameThreads = 2 };

        void Check(HevcPicture picture)
        {
            if (!published.TryRemove(picture, out (ushort[][] Planes, int[] Lines, int Poc) then))
            {
                return;
            }

            pictures++;
            for (int c = 0; c < then.Planes.Length; c++)
            {
                ushort[] samples = picture.Copy(c);
                int stride = picture.Widths[c], sub = c == 0 ? 1 : picture.Sps.SubHeightC;
                int length = then.Lines[0] / sub * stride;
                int same = then.Planes[c].AsSpan(0, length).CommonPrefixLength(samples.AsSpan(0, length));
                Assert.True(same == length, $"Order count {then.Poc}: component {c} changed at ({same % stride}, {same / stride}) after {then.Lines[0]} luma lines were published.");
            }
        }

        // On the caller's thread, before the picture's samples are touched again.
        decoder.PictureStarted = p =>
        {
            Check(p.Picture);
            pocs[p.Picture] = p.Poc;
        };
        decoder.RowsPublished = (picture, rows) =>
        {
            (ushort[][] planes, int[] lines, _) = published.GetOrAdd(picture, p => ([.. Enumerable.Range(0, p.Components).Select(c => new ushort[p.Widths[c] * p.Heights[c]])], [0], pocs[p]));
            for (int c = 0; c < planes.Length; c++)
            {
                int stride = picture.Widths[c], sub = c == 0 ? 1 : picture.Sps.SubHeightC;
                int from = lines[0] / sub * stride, to = rows / sub * stride;
                if (to > from)
                {
                    picture.Copy(c).AsSpan(from, to - from).CopyTo(planes[c].AsSpan(from));
                }
            }

            lines[0] = Math.Max(lines[0], rows);
        };

        List<(HevcDpbPicture Picture, int Poc)> output = [];
        void Take()
        {
            foreach ((HevcDpbPicture picture, _) in output)
            {
                picture.Picture.Progress?.WaitComplete();
                HevcSequenceDecoder.Release(picture);
            }

            output.Clear();
        }

        foreach (HevcNal nal in nals)
        {
            decoder.Send(nal, output, TestContext.Current.CancellationToken);
            Take();
        }

        decoder.Flush(output, TestContext.Current.CancellationToken);
        Take();
        decoder.Close();
        foreach (HevcPicture picture in published.Keys)
        {
            Check(picture);
        }

        return pictures;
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
    [InlineData("PICSIZE_D")]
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
