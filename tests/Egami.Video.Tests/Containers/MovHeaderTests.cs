using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using System.Text.Json;

using Egami.Video.Audio.Filters;
using Egami.Video.Codecs;
using Egami.Video.Containers;
using Egami.Video.Transcoding;

namespace Egami.Video.Tests.Containers;

/// <summary>Compressed movie headers (cmov) and reference movies (rmra) of the QuickTime File Format.</summary>
public class MovHeaderTests
{
    private static string PathOf(string clip) => Path.Combine(Corpus.Directory, "quicktime", clip);

    [Theory]
    [InlineData("cmov.mov")]
    [InlineData("rmra-fallback.mov")]
    public void CompressedAndFallbackMoviesReadAsTheOriginal(string clip)
    {
        int asked = 0;
        MediaContext context = Following(_ =>
        {
            asked++;
            return null;
        });
        using IDemuxer expected = MediaFile.OpenDemuxer(PathOf("av.mov"));
        using IDemuxer actual = MediaFile.OpenDemuxer(PathOf(clip), context);
        AssertSameMovie(expected, actual);
        Assert.Equal(0, asked);
    }

    [Theory]
    [InlineData("cmov.mov")]
    [InlineData("rmra-fallback.mov")]
    public async Task CompressedAndFallbackMoviesOpenAsynchronously(string clip)
    {
        byte[] file = File.ReadAllBytes(PathOf(clip));
        foreach (Stream stream in (Stream[])[new MemoryStream(file), new AsyncOnlyStream(file, seekable: true), new AsyncOnlyStream(file, seekable: false)])
        {
            using IDemuxer expected = MediaFile.OpenDemuxer(PathOf("av.mov"));
            await using IDemuxer actual = await MediaFile.OpenDemuxerAsync(stream, cancellationToken: TestContext.Current.CancellationToken);
            Assert.Equal(expected.Tracks.Select(t => t.CodecId), actual.Tracks.Select(t => t.CodecId));
            Assert.Empty(actual.Info.ReferenceMovies);
        }
    }

    [Theory]
    [InlineData("copy.mov")]
    [InlineData("copy.mp4")]
    [InlineData("copy.mkv")]
    public void ACompressedMovieRemuxes(string name)
    {
        using TempFolder folder = new();
        string expected = folder.PathOf("expected-" + name);
        string actual = folder.PathOf(name);
        long copied = MediaFile.Remux(PathOf("av.mov"), expected, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(copied, MediaFile.Remux(PathOf("cmov.mov"), actual, cancellationToken: TestContext.Current.CancellationToken));
        using IDemuxer a = MediaFile.OpenDemuxer(expected);
        using IDemuxer b = MediaFile.OpenDemuxer(actual);
        Assert.Equal(Corpus.ReadAll(a), Corpus.ReadAll(b));
    }

    [Fact]
    public void ACompressedMovieIsInflatedOnlyUpToMaxHeaderBytes()
    {
        byte[] movie = Movie();
        byte[] file = Compressed(movie);
        MediaContext exact = MediaContext.Default with { Limits = MediaLimits.Default with { MaxHeaderBytes = movie.Length } };
        Assert.Equal(2, MediaFile.Probe(new MemoryStream(file), exact).Tracks.Count);

        MediaContext less = exact with { Limits = exact.Limits with { MaxHeaderBytes = movie.Length - 1 } };
        LimitExceededException e = Assert.Throws<LimitExceededException>(() => MediaFile.Probe(new MemoryStream(file), less));
        Assert.Equal("MaxHeaderBytes", e.LimitName);
    }

    [Theory]
    [InlineData(64 << 20)] // over MaxHeaderBytes
    [InlineData(uint.MaxValue)]
    public void AnInflateBombIsRefusedByItsStatedSize(uint stated)
    {
        byte[] file = Compressed(Zlib(new byte[64 << 20]), stated);
        Assert.Throws<LimitExceededException>(() => MediaFile.Probe(new MemoryStream(file)));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(1)]
    public void AWrongUncompressedSizeIsCorrupt(int off)
    {
        byte[] movie = Movie();
        byte[] file = Compressed(Zlib(movie), (uint)(movie.Length + off));
        Assert.Throws<CorruptDataException>(() => MediaFile.Probe(new MemoryStream(file)));
    }

    public static TheoryData<string, byte[]> BrokenCompressedMovies()
    {
        byte[] movie = Movie();
        byte[] data = Zlib(movie);
        byte[] size = U32((uint)movie.Length);
        byte[] dcom = Atom("dcom", "zlib"u8.ToArray());
        TheoryData<string, byte[]> cases = new()
        {
            { "a bomb that inflates past its size", Compressed(Zlib(new byte[4 << 20]), 4096) },
            { "a size zlib cannot reach", Compressed(data, 16 << 20) },
            { "a size of nothing", Compressed(data, 0) },
            { "broken data", Compressed([1, 2, 3, 4, 5, 6, 7, 8], (uint)movie.Length) },
            { "cut off data", Compressed(data[..(data.Length / 2)], (uint)movie.Length) },
            { "not a movie atom", Compressed(Zlib(Atom("free", new byte[32])), 40) },
            { "a movie atom longer than the data", Compressed(Zlib(movie[..^4]), (uint)movie.Length - 4) },
            { "no dcom", Head(Atom("moov", Atom("cmov", Atom("cmvd", size, data)))) },
            { "no cmvd", Head(Atom("moov", Atom("cmov", dcom))) },
            { "a cut off cmvd", Head(Atom("moov", Atom("cmov", dcom, Atom("cmvd", [0, 0])))) },
            { "nested", Compressed(Atom("moov", Atom("cmov", dcom, Atom("cmvd", size, data)))) },
        };
        return cases;
    }

    [Theory]
    [MemberData(nameof(BrokenCompressedMovies))]
    public void ABrokenCompressedMovieIsCorrupt(string what, byte[] file)
    {
        Exception? e = Record.Exception(() => MediaFile.Probe(new MemoryStream(file)));
        Assert.True(e is CorruptDataException, $"{what}: {e?.ToString() ?? "no exception"}");
    }

    [Fact]
    public void AnotherCompressionIsUnsupported()
    {
        byte[] file = Head(Atom("moov", Atom("cmov", Atom("dcom", "lzss"u8.ToArray()), Atom("cmvd", U32(100), new byte[20]))));
        UnsupportedFormatException e = Assert.Throws<UnsupportedFormatException>(() => MediaFile.Probe(new MemoryStream(file)));
        Assert.Contains("lzss", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ACompressedAtomBesideTracksIsLeftAlone()
    {
        byte[] movie = Movie();
        byte[] both = Head(Atom("moov", movie[8..], Atom("cmov", new byte[3])));
        Assert.Equal(2, MediaFile.Probe(new MemoryStream(both)).Tracks.Count);
    }

    [Fact]
    public void AReferenceMovieListsItsAlternativesBestFirst()
    {
        using JsonDocument json = JsonDocument.Parse(File.ReadAllText(PathOf("rmra.mov.json")));
        MediaInfo info = MediaFile.Probe(PathOf("rmra.mov"));
        Assert.Equal("QuickTime", info.FormatName);
        Assert.Empty(info.Tracks);
        Assert.Null(info.Duration);
        JsonElement[] expected = [.. json.RootElement.GetProperty("alternatives").EnumerateArray()];
        Assert.Equal(expected.Select(e => (e.GetProperty("url").GetString(), e.GetProperty("quality").GetInt64(), (long?)e.GetProperty("data_rate").GetInt64())),
            info.ReferenceMovies.Select(m => (m.Url, m.Quality, m.DataRate)));
        foreach (ReferenceMovie movie in info.ReferenceMovies)
        {
            Assert.Equal("url ", movie.ReferenceType);
            Assert.Equal(Encoding.UTF8.GetBytes(movie.Url + "\0"), movie.Data.ToArray());
            Assert.Equal(Path.GetFullPath(PathOf(movie.Url!)), movie.ResolvedUri!.LocalPath);
            Assert.Null(movie.CpuSpeed);
        }

        // A stream with no location leaves a relative URL as it is.
        Assert.All(MediaFile.Probe(new MemoryStream(File.ReadAllBytes(PathOf("rmra.mov")))).ReferenceMovies, m => Assert.Null(m.ResolvedUri));
    }

    [Fact]
    public void AlternativesSortByQualityThenDataRateThenCpuSpeed()
    {
        byte[] file = References(
            Reference("slow", quality: 1, rate: 100),
            Reference("cpu", quality: 1, rate: 200, cpu: 500),
            Reference("first", quality: 1, rate: 200),
            Reference("best", quality: 9),
            Reference("second", quality: 1, rate: 200),
            Reference("http://example.com/a.mov"),
            Reference("own", quality: 99, flags: 1),
            Reference(string.Empty),
            Atom("rmda", Atom("rmqu", U32(50))),
            Atom("free", []));
        IReadOnlyList<ReferenceMovie> movies = MediaFile.Probe(new MemoryStream(file)).ReferenceMovies;
        Assert.Equal(["best", "cpu", "first", "second", "slow", "http://example.com/a.mov"], movies.Select(m => m.Url));
        Assert.Equal(new Uri("http://example.com/a.mov"), movies[^1].ResolvedUri);
        Assert.Equal(500, movies[1].CpuSpeed);
    }

    [Fact]
    public void AnAliasReferenceKeepsItsBytes()
    {
        byte[] alias = [0, 0, 0, 0, 0, 0x96, 0, 2, 1, 7];
        byte[] file = References(Atom("rmda", Atom("rdrf", U32(0), "alis"u8.ToArray(), U32((uint)alias.Length), alias)));
        ReferenceMovie movie = Assert.Single(MediaFile.Probe(new MemoryStream(file)).ReferenceMovies);
        Assert.Equal("alis", movie.ReferenceType);
        Assert.Equal(alias, movie.Data.ToArray());
        Assert.Null(movie.Url);
        Assert.Null(movie.ResolvedUri);

        // The resolver is asked for it too: only the caller can tell what an alias names.
        using IDemuxer demuxer = MediaFile.OpenDemuxer(new MemoryStream(file), Following(m => m.ReferenceType == "alis" ? File.OpenRead(PathOf("av.mov")) : null));
        Assert.Equal(2, demuxer.Tracks.Count);
    }

    [Fact]
    public void ADataReferenceLongerThanItsAtomIsCorrupt()
    {
        byte[] file = References(Atom("rmda", Atom("rdrf", U32(0), "url "u8.ToArray(), U32(uint.MaxValue), "a\0"u8.ToArray())));
        Assert.Throws<CorruptDataException>(() => MediaFile.Probe(new MemoryStream(file)));
    }

    [Fact]
    public void TheListIsBounded()
    {
        byte[] file = References([.. Enumerable.Range(0, 100).Select(i => Reference($"{i}.mov"))]);
        List<MediaWarning> warnings = [];
        MediaInfo info = MediaFile.Probe(new MemoryStream(file), MediaContext.Default with { Warnings = warnings.Add });
        Assert.Equal(64, info.ReferenceMovies.Count);
        Assert.Equal("mov-reference-limit", Assert.Single(warnings).Code);
    }

    [Fact]
    public void ACompressedReferenceMovieListsItsAlternatives()
    {
        byte[] movie = Atom("moov", Atom("rmra", Reference("a.mov")));
        Assert.Equal("a.mov", Assert.Single(MediaFile.Probe(new MemoryStream(Compressed(movie))).ReferenceMovies).Url);
    }

    [Fact]
    public void TheResolverOpensTheBestAlternative()
    {
        List<string> asked = [];
        MediaContext context = Following(m =>
        {
            asked.Add(m.Url!);
            return File.OpenRead(m.ResolvedUri!.LocalPath);
        });
        using IDemuxer expected = MediaFile.OpenDemuxer(PathOf("cvid.mov"));
        using IDemuxer actual = MediaFile.OpenDemuxer(PathOf("rmra.mov"), context);
        AssertSameMovie(expected, actual);
        Assert.Equal(["cvid.mov"], asked);
        Assert.Single(MediaFile.Probe(PathOf("rmra.mov"), context).Tracks);
    }

    [Fact]
    public async Task EveryAsynchronousOpenAwaitsTheResolver()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        List<CancellationToken> tokens = [];
        MediaContext context = MediaContext.Default.WithContainer(new MovFormat
        {
            OpenReference = async (movie, cancellation) =>
            {
                tokens.Add(cancellation);
                await Task.Yield();
                return File.OpenRead(PathOf(movie.Url!));
            },
        });
        byte[] file = File.ReadAllBytes(PathOf("rmra.mov"));
        byte[] cvid = MediaFile.Probe(PathOf("cvid.mov")).Tracks[0].CodecPrivate.ToArray();
        Assert.NotEmpty(cvid);
        using CancellationTokenSource source = CancellationTokenSource.CreateLinkedTokenSource(token);
        foreach (Stream stream in (Stream[])[new MemoryStream(file), File.OpenRead(PathOf("rmra.mov")), new AsyncOnlyStream(file, seekable: true), new AsyncOnlyStream(file, seekable: false)])
        {
            await using IDemuxer demuxer = await MediaFile.OpenDemuxerAsync(stream, context, cancellationToken: source.Token);
            Assert.Equal(cvid, Assert.Single(demuxer.Tracks).CodecPrivate.ToArray());
        }

        Assert.Equal(4, tokens.Count);
        Assert.All(tokens, t => Assert.Equal(source.Token, t));

        Assert.Single((await MediaFile.ProbeAsync(new MemoryStream(file), context, token)).Tracks);
        Assert.Single((await MediaFile.ProbeAsync(new AsyncOnlyStream(file, seekable: false), context, token)).Tracks);
        Assert.Single((await MediaFile.ProbeAsync(PathOf("rmra.mov"), context, token)).Tracks);
        Assert.Single((await MediaFile.ProbeAsync(new Uri(Path.GetFullPath(PathOf("rmra.mov"))), context, token)).Tracks);
        await using (IDemuxer demuxer = await MediaFile.OpenDemuxerAsync(PathOf("rmra.mov"), context, token))
        {
            Assert.Single(demuxer.Tracks);
        }

        using TempFolder folder = new();
        Assert.Equal(10, await MediaFile.RemuxAsync(PathOf("rmra.mov"), folder.PathOf("a.mov"), context: context, cancellationToken: token));
        Assert.Equal(10, MediaFile.Remux(PathOf("rmra.mov"), folder.PathOf("b.mov"), context: context, cancellationToken: token));
        using MemoryStream output = new();
        Assert.Equal(10, await MediaFile.RemuxAsync(new AsyncOnlyStream(file, seekable: false), output, "mov", context: context, leaveOpen: true, cancellationToken: token));
    }

    [Fact]
    public async Task VideoReaderReadsThroughAReferenceMovie()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        MediaContext context = Following(_ => File.OpenRead(Path.Combine(Corpus.Directory, "mp4", "mov-mjpeg-sowt.mov")));
        using (VideoReader reader = VideoReader.Open(PathOf("rmra.mov"), context: context))
        {
            Assert.NotEmpty(reader.ReadFrames());
        }

        await using (VideoReader reader = await VideoReader.OpenAsync(new AsyncOnlyStream(File.ReadAllBytes(PathOf("rmra.mov")), seekable: false), context: context, cancellationToken: token))
        {
            Assert.Equal(CodecIds.MotionJpeg, reader.Track.CodecId);
        }
    }

    [Theory]
    [InlineData("demuxer")]
    [InlineData("probe")]
    [InlineData("video of a path")]
    [InlineData("video of a file")]
    [InlineData("video of memory")]
    public async Task AnAsynchronousOpenHoldsNoThreadWhileTheResolverRuns(string open)
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        using CancellationTokenSource source = CancellationTokenSource.CreateLinkedTokenSource(token);

        // What is read from the resolver's stream is read where its task was completed when the open awaited it: a thread
        // blocked on the task would be woken and read it itself. Retried, in case the task was done before it was awaited.
        for (int attempt = 1; ; attempt++)
        {
            TaskCompletionSource asked = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource<Stream?> answer = new();
            AsyncOnlyStream movie = new(File.ReadAllBytes(Mjpeg), seekable: true);
            CancellationToken given = default;
            MediaContext context = MediaContext.Default.WithContainer(new MovFormat
            {
                OpenReference = (_, cancellation) =>
                {
                    given = cancellation;
                    asked.SetResult();
                    return answer.Task;
                },
            });
            Task opening = OpenAsync(open, PathOf("rmra.mov"), context, source.Token);
            await asked.Task.WaitAsync(token);
            await Task.Delay(50, token);
            Assert.False(opening.IsCompleted);
            Thread completer = new(() => answer.SetResult(movie));
            completer.Start();
            completer.Join();
            await opening;
            Assert.Equal(source.Token, given);
            if (movie.FirstReader == completer)
            {
                return;
            }

            Assert.True(attempt < 5, "The open waited for the resolver on a thread of its own.");
        }
    }

    [Theory]
    [InlineData("demuxer")]
    [InlineData("probe")]
    [InlineData("video of a path")]
    [InlineData("video of a file")]
    [InlineData("video of memory")]
    public async Task ACancelledResolverEndsTheOpenAndClosesTheFile(string open)
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        using TempFolder folder = new();
        string path = folder.PathOf("rmra.mov");
        File.Copy(PathOf("rmra.mov"), path);
        using CancellationTokenSource source = CancellationTokenSource.CreateLinkedTokenSource(token);
        TaskCompletionSource asked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        MediaContext context = MediaContext.Default.WithContainer(new MovFormat
        {
            OpenReference = async (_, cancellation) =>
            {
                asked.SetResult();
                await Task.Delay(Timeout.Infinite, cancellation);
                return null;
            },
        });
        Task opening = OpenAsync(open, path, context, source.Token);
        await asked.Task.WaitAsync(token);
        await source.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => opening);
        File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None).Dispose();
    }

    [Fact]
    public async Task TheAsynchronousPathJobsAwaitTheResolver()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        using CancellationTokenSource source = CancellationTokenSource.CreateLinkedTokenSource(token);
        List<CancellationToken> tokens = [];
        string alternative = Mjpeg;
        MediaContext context = MediaContext.Default.WithContainer(new MovFormat
        {
            OpenReference = async (_, cancellation) =>
            {
                tokens.Add(cancellation);
                await Task.Yield();
                return File.OpenRead(alternative);
            },
        });
        using TempFolder folder = new();
        await AudioFilters.ApplyAsync(PathOf("rmra.mov"), folder.PathOf("applied.mov"), _ => null, context: context, cancellationToken: source.Token);
        Assert.Single(tokens);

        // Probed once, then opened once for the audio track and once for the second pass.
        Assert.Single(await AudioFilters.NormalizeLoudnessAsync(PathOf("rmra.mov"), folder.PathOf("loud.mov"), context: context, cancellationToken: source.Token));
        Assert.Equal(4, tokens.Count);

        alternative = Corpus.PathOf("mp4/mp4-vp9-opus.mp4");
        HlsLadder ladder = new([new HlsRung(60, 80_000)]);
        Assert.NotEqual(0, await ladder.WriteAsync(PathOf("rmra.mov"), folder.PathOf("hls"), new HlsLadderOptions { Codec = VideoCodecs.Vp9, Effort = 0 }, context, cancellationToken: source.Token));
        Assert.Equal(5, tokens.Count);
        Assert.All(tokens, t => Assert.Equal(source.Token, t));
    }

    [Fact]
    public async Task EveryJobOnAnUnresolvedReferenceMovieSaysWhatItIs()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        string movie = PathOf("rmra.mov");
        byte[] file = File.ReadAllBytes(movie);
        using TempFolder folder = new();
        HlsLadder ladder = new([new HlsRung(60, 80_000)]);
        HlsLadderOptions options = new() { Codec = VideoCodecs.Vp9 };
        static TranscodeOutput[] Outputs() => [TranscodeOutput.Video(new MemoryStream(), "webm", new VideoWriterOptions { Codec = VideoCodecs.Vp9 })];
        List<Exception> errors =
        [
            Assert.Throws<UnsupportedFormatException>(() => MediaFile.Transcode(new MemoryStream(file), Outputs(), cancellationToken: token)),
            await Assert.ThrowsAsync<UnsupportedFormatException>(() => MediaFile.TranscodeAsync(new MemoryStream(file), Outputs(), cancellationToken: token)),
            await Assert.ThrowsAsync<UnsupportedFormatException>(() => MediaFile.TranscodeAsync(new AsyncOnlyStream(file, seekable: false), Outputs(), cancellationToken: token)),
            Assert.Throws<UnsupportedFormatException>(() => ladder.Write(movie, folder.PathOf("a"), options, cancellationToken: token)),
            await Assert.ThrowsAsync<UnsupportedFormatException>(() => ladder.WriteAsync(movie, folder.PathOf("b"), options, cancellationToken: token)),
            Assert.Throws<UnsupportedFormatException>(() => MediaFile.Trim(movie, folder.PathOf("c.mov"), MediaTime.Zero, null, cancellationToken: token)),
            await Assert.ThrowsAsync<UnsupportedFormatException>(() => AudioFilters.ApplyAsync(movie, folder.PathOf("d.mov"), _ => null, cancellationToken: token)),
            await Assert.ThrowsAsync<UnsupportedFormatException>(() => AudioFilters.NormalizeLoudnessAsync(movie, folder.PathOf("e.mov"), cancellationToken: token)),
        ];
        Assert.All(errors, e => Assert.Contains("reference movie", e.Message, StringComparison.Ordinal));
        Assert.False(File.Exists(folder.PathOf("c.mov")));
    }

    [Fact]
    public void AnAlternativeThatDoesNotOpenGivesWayToTheNext()
    {
        List<MediaWarning> warnings = [];
        TrackingStream garbage = new(new byte[100]);
        TrackingStream broken = new(Atom("moov", Atom("cmov", new byte[3])));
        MediaContext context = Following(m => m.Url switch { "cvid.mov" => garbage, "png-24.mov" => broken, _ => File.OpenRead(PathOf(m.Url!)) }, warnings);
        using IDemuxer expected = MediaFile.OpenDemuxer(PathOf("rle-24.mov"));
        using IDemuxer actual = MediaFile.OpenDemuxer(PathOf("rmra.mov"), context);
        AssertSameMovie(expected, actual);
        Assert.Equal(["mov-reference-skipped", "mov-reference-skipped"], warnings.Select(w => w.Code));
        Assert.True(garbage.Disposed);
        Assert.True(broken.Disposed);
    }

    [Fact]
    public void WhenNothingOpensTheReferenceMovieIsWhatWasOpened()
    {
        List<MediaWarning> warnings = [];
        int asked = 0;
        MediaContext context = Following(_ =>
        {
            asked++;
            return null;
        }, warnings);
        using IDemuxer demuxer = MediaFile.OpenDemuxer(PathOf("rmra.mov"), context);
        Assert.Empty(demuxer.Tracks);
        Assert.Equal(3, demuxer.Info.ReferenceMovies.Count);
        Assert.Null(demuxer.ReadPacket());
        Assert.Equal(3, asked);
        Assert.Equal("mov-reference-unresolved", Assert.Single(warnings).Code);
    }

    [Fact]
    public void ReadingOrCopyingAnUnresolvedReferenceMovieSaysWhatItIs()
    {
        using TempFolder folder = new();
        UnsupportedFormatException e = Assert.Throws<UnsupportedFormatException>(() => VideoReader.Open(PathOf("rmra.mov")));
        Assert.Contains("reference movie", e.Message, StringComparison.Ordinal);
        e = Assert.Throws<UnsupportedFormatException>(() => AudioReader.Open(PathOf("rmra.mov")));
        Assert.Contains("reference movie", e.Message, StringComparison.Ordinal);
        e = Assert.Throws<UnsupportedFormatException>(() => MediaFile.Remux(PathOf("rmra.mov"), folder.PathOf("out.mov"), cancellationToken: TestContext.Current.CancellationToken));
        Assert.Contains("reference movie", e.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(folder.PathOf("out.mov")));
    }

    [Fact]
    public void AReferenceMovieMayPointToAnother()
    {
        byte[] second = References(Reference("movie"));
        byte[] first = References(Reference("second"));
        TrackingStream middle = new(second);
        MediaContext context = Following(m => m.Url == "second" ? middle : File.OpenRead(PathOf("av.mov")));
        using IDemuxer demuxer = MediaFile.OpenDemuxer(new MemoryStream(first), context);
        Assert.Equal(2, demuxer.Tracks.Count);
        Assert.True(middle.Disposed);
    }

    [Theory]
    [InlineData(1, 8, false)]
    [InlineData(2, 64, false)]
    [InlineData(1, 8, true)]
    [InlineData(2, 64, true)]
    public async Task AResolverThatLeadsBackIsBounded(int alternatives, int calls, bool async)
    {
        byte[] file = References([.. Enumerable.Range(0, alternatives).Select(i => Reference($"self{i}"))]);
        List<TrackingStream> opened = [];
        List<MediaWarning> warnings = [];
        MediaContext context = Following(_ =>
        {
            opened.Add(new TrackingStream(file));
            return opened[^1];
        }, warnings);
        await using IDemuxer demuxer = async
            ? await MediaFile.OpenDemuxerAsync(new MemoryStream(file), context, cancellationToken: TestContext.Current.CancellationToken)
            : MediaFile.OpenDemuxer(new MemoryStream(file), context);
        Assert.Empty(demuxer.Tracks);
        Assert.Equal(calls, opened.Count);
        Assert.All(opened, s => Assert.True(s.Disposed));
        Assert.Contains(warnings, w => w.Code == "mov-reference-limit");
        Assert.Equal("mov-reference-unresolved", warnings[^1].Code);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StreamsAreClosedAsAsked(bool leaveOpen)
    {
        TrackingStream reference = new(File.ReadAllBytes(PathOf("rmra.mov")));
        TrackingStream chosen = new(File.ReadAllBytes(PathOf("av.mov")));
        IDemuxer demuxer = MediaFile.OpenDemuxer(reference, Following(_ => chosen), leaveOpen);
        Assert.Equal(!leaveOpen, reference.Disposed);
        Assert.False(chosen.Disposed);
        demuxer.Dispose();
        Assert.True(chosen.Disposed);
        Assert.Equal(!leaveOpen, reference.Disposed);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task AResolversExceptionComesThrough(bool leaveOpen, bool async)
    {
        TrackingStream reference = new(File.ReadAllBytes(PathOf("rmra.mov")));
        MediaContext context = Following(_ => throw new TimeoutException("No answer."));
        if (async)
        {
            await Assert.ThrowsAsync<TimeoutException>(() => MediaFile.OpenDemuxerAsync(reference, context, leaveOpen, TestContext.Current.CancellationToken));
        }
        else
        {
            Assert.Throws<TimeoutException>(() => MediaFile.OpenDemuxer(reference, context, leaveOpen));
        }

        // A failed open closes a stream it was to own, and leaves one it was to leave open.
        Assert.Equal(!leaveOpen, reference.Disposed);
    }

    private static string Mjpeg => Path.Combine(Corpus.Directory, "mp4", "mov-mjpeg-sowt.mov");

    private static async Task OpenAsync(string open, string path, MediaContext context, CancellationToken cancellationToken)
    {
        if (open == "demuxer")
        {
            await using IDemuxer demuxer = await MediaFile.OpenDemuxerAsync(path, context, cancellationToken);
            Assert.NotEmpty(demuxer.Tracks);
        }
        else if (open == "probe")
        {
            Assert.NotEmpty((await MediaFile.ProbeAsync(path, context, cancellationToken)).Tracks);
        }
        else
        {
            await using VideoReader reader = await (open switch
            {
                "video of a path" => VideoReader.OpenAsync(path, context: context, cancellationToken: cancellationToken),
                "video of a file" => VideoReader.OpenAsync(File.OpenRead(path), context: context, cancellationToken: cancellationToken),
                _ => VideoReader.OpenAsync(new MemoryStream(File.ReadAllBytes(path)), context: context, cancellationToken: cancellationToken),
            });
            Assert.Equal(CodecIds.MotionJpeg, reader.Track.CodecId);
        }
    }

    private static MediaContext Following(Func<ReferenceMovie, Stream?> open, List<MediaWarning>? warnings = null) =>
        (MediaContext.Default with { Warnings = warnings is null ? null : warnings.Add })
            .WithContainer(new MovFormat { OpenReference = (movie, _) => Task.FromResult(open(movie)) });

    private static void AssertSameMovie(IDemuxer expected, IDemuxer actual)
    {
        Assert.Equal(expected.Info.Duration, actual.Info.Duration);
        Assert.Equal(expected.Info.Tags, actual.Info.Tags);
        Assert.Equal(expected.Tracks.Count, actual.Tracks.Count);
        foreach ((TrackInfo a, TrackInfo b) in expected.Tracks.Zip(actual.Tracks))
        {
            Assert.Equal((a.Number, a.Kind, a.CodecId, a.TimeBase), (b.Number, b.Kind, b.CodecId, b.TimeBase));
            Assert.Equal(a.CodecPrivate.ToArray(), b.CodecPrivate.ToArray());
        }

        List<ReadPacket> packets = Corpus.ReadAll(expected);
        Assert.NotEmpty(packets);
        Assert.Equal(packets, Corpus.ReadAll(actual));
        Assert.Empty(actual.Info.ReferenceMovies);
    }

    /// <summary>The movie atom of av.mov, which its file ends with.</summary>
    private static byte[] Movie()
    {
        byte[] file = File.ReadAllBytes(PathOf("av.mov"));
        return file[(file.AsSpan().LastIndexOf("moov"u8) - 4)..];
    }

    /// <summary>av.mov's media before the given movie atom, so its sample offsets still hold.</summary>
    private static byte[] Head(byte[] movie)
    {
        byte[] file = File.ReadAllBytes(PathOf("av.mov"));
        return [.. file[..(file.AsSpan().LastIndexOf("moov"u8) - 4)], .. movie];
    }

    private static byte[] Compressed(byte[] movie) => Compressed(Zlib(movie), (uint)movie.Length);

    private static byte[] Compressed(byte[] data, uint size) =>
        Head(Atom("moov", Atom("cmov", Atom("dcom", "zlib"u8.ToArray()), Atom("cmvd", U32(size), data))));

    private static byte[] Zlib(byte[] data)
    {
        MemoryStream output = new();
        using (ZLibStream zlib = new(output, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            zlib.Write(data);
        }

        return output.ToArray();
    }

    private static byte[] References(params byte[][] alternatives) =>
        [.. Atom("ftyp", "qt  "u8.ToArray(), U32(0x200), "qt  "u8.ToArray()), .. Atom("moov", Atom("rmra", alternatives))];

    private static byte[] Reference(string url, uint quality = 0, uint? rate = null, uint? cpu = null, uint flags = 0)
    {
        byte[] location = Encoding.UTF8.GetBytes(url + "\0");
        List<byte[]> atoms = [Atom("rdrf", U32(flags), "url "u8.ToArray(), U32((uint)location.Length), location), Atom("rmqu", U32(quality))];
        if (rate is { } r)
        {
            atoms.Add(Atom("rmdr", U32(0), U32(r)));
        }

        if (cpu is { } c)
        {
            atoms.Add(Atom("rmcs", U32(0), U32(c)));
        }

        return Atom("rmda", [.. atoms]);
    }

    private static byte[] Atom(string type, params byte[][] payload)
    {
        byte[] body = [.. payload.SelectMany(p => p)];
        return [.. U32((uint)body.Length + 8), .. Encoding.ASCII.GetBytes(type), .. body];
    }

    private static byte[] U32(uint value)
    {
        byte[] bytes = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
        return bytes;
    }

    private sealed class TrackingStream(byte[] data) : MemoryStream(data)
    {
        public bool Disposed { get; private set; }

        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            base.Dispose(disposing);
        }
    }

    /// <summary>A stream like a network one: not a MemoryStream, so the asynchronous open fetches its headers.</summary>
    private sealed class AsyncOnlyStream(byte[] data, bool seekable) : Stream
    {
        private readonly MemoryStream _data = new(data);

        public Thread? FirstReader { get; private set; }

        public override bool CanRead => true;

        public override bool CanSeek => seekable;

        public override bool CanWrite => false;

        public override long Length => seekable ? _data.Length : throw new NotSupportedException();

        public override long Position
        {
            get => _data.Position;
            set => _data.Position = seekable ? value : throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            FirstReader ??= Thread.CurrentThread;
            return _data.Read(buffer, offset, count);
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            FirstReader ??= Thread.CurrentThread;
            return _data.ReadAsync(buffer, cancellationToken);
        }

        public override long Seek(long offset, SeekOrigin origin) => seekable ? _data.Seek(offset, origin) : throw new NotSupportedException();

        public override void Flush()
        {
        }

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class TempFolder : IDisposable
    {
        private readonly string _path = Directory.CreateTempSubdirectory("egami-mov-").FullName;

        public string PathOf(string name) => Path.Combine(_path, name);

        public void Dispose() => Directory.Delete(_path, recursive: true);
    }
}
