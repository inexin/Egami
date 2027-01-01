using System.Formats.Asn1;
using System.Net;
using System.Numerics;
using System.Security.Cryptography;

using Egami.ContentCredentials;

using static Egami.Tests.Credentials.C2paSigned;
using static Egami.Tests.Credentials.C2paSigningTests;

using Pki = Egami.Tests.Credentials.TestPki;

namespace Egami.Tests.Credentials;

/// <summary>Time stamps and stapled OCSP responses, asked of a fake authority and a fake responder in the process.</summary>
public class C2paNetworkSigningTests
{
    private static readonly Uri TsaUrl = new("http://tsa.example/stamp");
    private const string OcspUrl = "http://ocsp.example/";

    private static readonly TestCertificate TsaRoot = Pki.Issue("TSA Root", null, CertificateShape.Ca);
    private static readonly TestCertificate Tsa = Pki.Issue("TSA", TsaRoot, new CertificateShape { Purposes = ["1.3.6.1.5.5.7.3.8"] });
    private static readonly TestCertificate Authority = Pki.Issue("Issuing CA", Root, CertificateShape.Ca);
    private static readonly TestCertificate Revocable = Pki.Issue("Revocable signer", Authority, new CertificateShape { OcspUrl = OcspUrl });

    public enum Mode
    {
        Good,
        WrongData,
        BadSignature,
        WrongNonce,
        Refused,
        ServerError,
        Garbage,
        Huge,
        Hang,

        /// <summary>Headers at once, then a body that never comes.</summary>
        StallBody,
    }

    /// <summary>A body whose reads wait until the stream is disposed or the read is canceled, as a stalled connection does.</summary>
    private sealed class StalledBody : Stream
    {
        private readonly ManualResetEventSlim _gate = new(false);

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            _gate.Wait();
            throw new ObjectDisposedException(nameof(StalledBody));
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _gate.Set();
            }

            base.Dispose(disposing);
        }
    }

    private static HttpResponseMessage StalledReply() => new(HttpStatusCode.OK) { Content = new StreamContent(new StalledBody()) };

    /// <summary>A time stamping authority and an OCSP responder that answer in the process.</summary>
    private sealed class Authorities : HttpMessageHandler
    {
        internal Mode Stamping { get; set; }

        internal Mode Revocation { get; set; }

        internal int OcspStatus { get; set; }

        internal int StampRequests { get; private set; }

        internal int OcspRequests { get; private set; }

        /// <summary>Requests that came by <c>SendAsync</c>: a blocking <c>HttpClient.Send</c> does not count.</summary>
        internal int AsyncRequests { get; private set; }

        internal string? StampHash { get; private set; }

        internal byte[]? LastOcspRequest { get; private set; }

        internal List<string> Hosts { get; } = [];

        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Hosts.Add(request.RequestUri!.Host);
            byte[] body = request.Content!.ReadAsByteArrayAsync(cancellationToken).GetAwaiter().GetResult();
            return request.RequestUri.Host switch
            {
                "tsa.example" => Stamp(body, cancellationToken),
                "ocsp.example" => Ocsp(body),
                _ => new HttpResponseMessage(HttpStatusCode.NotFound),
            };
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            AsyncRequests++;
            if (Stamping == Mode.Hang && request.RequestUri!.Host == "tsa.example")
            {
                StampRequests++;
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }

            return await Task.FromResult(Send(request, cancellationToken));
        }

        private HttpResponseMessage Stamp(byte[] body, CancellationToken cancellationToken)
        {
            StampRequests++;
            AsnReader request = new AsnReader(body, AsnEncodingRules.DER).ReadSequence();
            request.ReadInteger();
            AsnReader imprint = request.ReadSequence();
            AsnReader algorithm = imprint.ReadSequence();
            StampHash = algorithm.ReadObjectIdentifier();
            byte[] hash = imprint.ReadOctetString();
            BigInteger nonce = request.ReadInteger();
            Assert.True(request.ReadBoolean(), "The request asks for the authority's certificates.");

            switch (Stamping)
            {
                case Mode.StallBody:
                    return StalledReply();
                case Mode.ServerError:
                    return new HttpResponseMessage(HttpStatusCode.InternalServerError);
                case Mode.Garbage:
                    return Reply([1, 2, 3, 4]);
                case Mode.Refused:
                    return Reply([0x30, 0x05, 0x30, 0x03, 0x02, 0x01, 0x02]);
            }

            byte[] token = Pki.TimeStamp(
                [], Tsa, Pki.Now, Stamping == Mode.Huge ? Many() : null, wrongDigest: Stamping == Mode.BadSignature,
                imprint: Stamping == Mode.WrongData ? SHA256.HashData([1, 2, 3]) : hash, nonce: Stamping == Mode.WrongNonce ? nonce + 1 : nonce,
                hashOid: StampHash);
            return Reply(Pki.Response(token));
        }

        private static TestCertificate[] Many() => [.. Enumerable.Range(0, 40).Select(i => Pki.Issue("Filler " + i, TsaRoot, CertificateShape.Ca))];

        private HttpResponseMessage Ocsp(byte[] body)
        {
            OcspRequests++;
            LastOcspRequest = body;
            if (Revocation == Mode.StallBody)
            {
                return StalledReply();
            }

            if (Revocation == Mode.ServerError)
            {
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            }

            if (Revocation == Mode.Garbage)
            {
                return Reply([0x30, 0x03, 0x0A, 0x01, 0x01]);
            }

            byte[] response = Pki.Ocsp(
                Revocable, Authority, Authority, OcspStatus, Pki.Now.AddHours(-1), Pki.Now.AddDays(7),
                revoked: OcspStatus == 1 ? Pki.Now.AddDays(-2) : null, reason: OcspStatus == 1 ? 1 : null);
            return Reply(response);
        }

        private static HttpResponseMessage Reply(byte[] body) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(body) };
    }

    private static ContentCredentialsOptions Trusting(DateTimeOffset? time = null)
    {
        ContentCredentialsOptions options = Options();
        options.TimeStampTrustAnchors.Add(new C2paTrustAnchor(TsaRoot.Data));
        if (time is { } at)
        {
            options.Time = at;
        }

        return options;
    }

    private static (byte[] File, C2paSigningResult Result) Stamped(
        Authorities authorities, Action<C2paSigningOptions>? unused = null, bool require = false, bool sync = true, bool ocsp = false,
        TestCertificate? leaf = null, Func<Authorities, HttpClient>? timeout = null)
    {
        using HttpClient client = timeout is null ? new(authorities, disposeHandler: false) : timeout(authorities);
        C2paSigningOptions options = new() { Time = Pki.Now, Http = client, TimeStampUrl = TsaUrl, RequireTimeStamp = require, StapleOcsp = ocsp };
        C2paSigner signer = leaf is null ? EcSigner() : C2paSigner.Create((ECDsa)leaf.Key.Native!, [leaf.Data, Authority.Data]);
        using MemoryStream output = new();
        C2paSigningResult result = sync
            ? Raster.SignContentCredentials(new MemoryStream(Image(true), false), output, signer, null, options)
            : Raster.SignContentCredentialsAsync(new MemoryStream(Image(true), false), output, signer, null, options).GetAwaiter().GetResult();
        return (output.ToArray(), result);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ASignatureIsTimeStampedAndTheValidatorTrustsTheStamp(bool sync)
    {
        Authorities authorities = new();
        (byte[] file, C2paSigningResult result) = Stamped(authorities, sync: sync);

        Assert.DoesNotContain(result.Warnings, w => w.Id == "Signing.NoTimeStamp");
        Assert.Equal(1, authorities.StampRequests);
        Assert.Equal("2.16.840.1.101.3.4.2.1", authorities.StampHash);
        C2paVerification verification = Verify(file, Trusting());
        Assert.Empty(Failures(verification));
        Assert.Equal(C2paValidationState.Trusted, verification.State);
        C2paSignatureVerification signature = Assert.Single(verification.Signatures);
        Assert.Equal(Pki.Now, signature.TimeStamp);
        Assert.Contains(Codes(verification), c => c == "timeStamp.validated");
        Assert.Contains(Codes(verification), c => c == "timeStamp.trusted");
    }

    [Fact]
    public void AStampedSignatureKeepsVerifyingAfterTheCertificateExpires()
    {
        (byte[] file, _) = Stamped(new Authorities());

        C2paVerification late = Verify(file, Trusting(Pki.End.AddDays(30)));
        Assert.Equal(C2paValidationState.Trusted, late.State);
        Assert.Contains(Codes(late), c => c == "claimSignature.insideValidity");
        Assert.Empty(Failures(late));

        // The same file without a time stamp stops verifying once the certificate has expired.
        byte[] plain = Sign(Image(true)).File;
        Assert.Contains("claimSignature.outsideValidity", Failures(Verify(plain, Trusting(Pki.End.AddDays(30)))));
    }

    [Fact]
    public void WithoutATimeStampUrlNothingIsFetchedAndTheWarningStays()
    {
        (byte[] file, C2paSigningResult result) = Sign(Image(true));
        EgamiDiagnostic warning = Assert.Single(result.Warnings, w => w.Id == "Signing.NoTimeStamp");
        Assert.Contains("2048-01-01", warning.Message);
        Assert.Null(Assert.Single(Verify(file).Signatures).TimeStamp);
    }

    [Fact]
    public void ARequiredTimeStampNeedsAnAuthority()
    {
        C2paSigningOptions options = new() { Time = Pki.Now, RequireTimeStamp = true };
        Assert.Throws<ArgumentException>(() => Sign(Image(true), options: options));
    }

    [Fact]
    public void AClientIsNeededToFetchAnything()
    {
        C2paSigningOptions stamp = new() { Time = Pki.Now, TimeStampUrl = TsaUrl };
        Assert.Throws<ArgumentException>(() => Sign(Image(true), options: stamp));
        C2paSigningOptions staple = new() { Time = Pki.Now, StapleOcsp = true };
        Assert.Throws<ArgumentException>(() => Sign(Image(true), options: staple));

        using HttpClient client = new(new Authorities());
        Assert.Throws<ArgumentException>(() => Sign(Image(true), options: new C2paSigningOptions { Time = Pki.Now, Http = client, TimeStampUrl = new Uri("ftp://tsa.example/") }));
    }

    [Theory]
    [InlineData(Mode.WrongData)]
    [InlineData(Mode.BadSignature)]
    [InlineData(Mode.WrongNonce)]
    [InlineData(Mode.Refused)]
    [InlineData(Mode.ServerError)]
    [InlineData(Mode.Garbage)]
    public void ATimeStampThatIsNotGoodIsLeftOutWithAWarning(Mode mode)
    {
        Authorities authorities = new() { Stamping = mode };
        (byte[] file, C2paSigningResult result) = Stamped(authorities);

        Assert.Contains(result.Warnings, w => w.Id == "Signing.TimeStampFailed");
        Assert.Contains(result.Warnings, w => w.Id == "Signing.NoTimeStamp");
        Assert.Null(Assert.Single(Verify(file, Trusting()).Signatures).TimeStamp);
        Assert.Empty(Failures(Verify(file, Trusting())));

        // The same, as a refusal.
        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() => Stamped(new Authorities { Stamping = mode }, require: true));
        Assert.Contains("time stamp", refused.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AnAuthorityTheValidatorDoesNotTrustIsRefusedWhenTheOptionsNameAnchors()
    {
        using HttpClient client = new(new Authorities());
        ContentCredentialsOptions other = new();
        other.TimeStampTrustAnchors.Add(new C2paTrustAnchor(Root.Data));
        C2paSigningOptions options = new() { Time = Pki.Now, Http = client, TimeStampUrl = TsaUrl, Validation = other };
        (byte[] _, C2paSigningResult result) = Sign(Image(true), options: options);
        Assert.Contains(result.Warnings, w => w.Id == "Signing.TimeStampFailed" && w.Message.Contains("not trusted", StringComparison.Ordinal));
    }

    [Fact]
    public void ATokenThatDoesNotFitTheRoomIsSignedAgainWithMore()
    {
        Authorities authorities = new() { Stamping = Mode.Huge };
        (byte[] file, C2paSigningResult result) = Stamped(authorities);

        Assert.True(authorities.StampRequests >= 2, "The first room was too small, so the claim was signed and stamped again.");
        Assert.DoesNotContain(result.Warnings, w => w.Id is "Signing.NoTimeStamp" or "Signing.TimeStampFailed");
        Assert.Equal(C2paValidationState.Trusted, Verify(file, Trusting()).State);
        Assert.NotNull(Assert.Single(Verify(file, Trusting()).Signatures).TimeStamp);
    }

    [Fact]
    public async Task ACanceledSigningStopsWaitingForTheAuthority()
    {
        Authorities authorities = new() { Stamping = Mode.Hang };
        using HttpClient client = new(authorities, disposeHandler: false);
        using CancellationTokenSource cancel = new();
        C2paSigningOptions options = new() { Time = Pki.Now, Http = client, TimeStampUrl = TsaUrl };
        using MemoryStream output = new();
        Task<C2paSigningResult> signing = Raster.SignContentCredentialsAsync(
            new MemoryStream(Image(true), false), output, EcSigner(), null, options, null, cancel.Token);
        await Task.Delay(50, CancellationToken.None);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => signing);
        Assert.Equal(1, authorities.StampRequests);

        // Canceled before it starts: the authority is never asked.
        using CancellationTokenSource done = new();
        done.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Raster.SignContentCredentialsAsync(
            new MemoryStream(Image(true), false), new MemoryStream(), EcSigner(), null, options, null, done.Token));
        Assert.Equal(1, authorities.StampRequests);
    }

    private static Egami.Formats.WriterOptions SavedWith(HttpClient client) => new()
    {
        ContentCredentials = new C2paSaveSigning(EcSigner())
        {
            Manifest = new C2paManifestBuilder { DigitalSourceType = C2paDigitalSourceType.DigitalCreation },
            Options = new C2paSigningOptions { Time = Pki.Now, Http = client, TimeStampUrl = TsaUrl },
        },
    };

    [Fact]
    public async Task SaveAllAsyncOfASingleImageFormatAsksTheAuthorityWithoutBlocking()
    {
        Authorities authorities = new();
        using HttpClient client = new(authorities, disposeHandler: false);
        using Raster<Egami.Pixels.Rgb8> raster = Raster.Create<Egami.Pixels.Rgb8>(16, 16);
        using MemoryStream output = new();
        await Raster.SaveAllAsync([raster], output, Egami.Formats.Png.PngFormat.Info, SavedWith(client), TestContext.Current.CancellationToken);

        Assert.Equal(1, authorities.StampRequests);
        Assert.Equal(1, authorities.AsyncRequests);
        Assert.NotNull(Assert.Single(Verify(output.ToArray(), Trusting()).Signatures).TimeStamp);
    }

    [Fact]
    public async Task SaveAllAsyncOfASingleImageFormatStopsWaitingWhenCanceled()
    {
        Authorities authorities = new() { Stamping = Mode.Hang };
        using HttpClient client = new(authorities, disposeHandler: false);
        using Raster<Egami.Pixels.Rgb8> raster = Raster.Create<Egami.Pixels.Rgb8>(16, 16);
        using CancellationTokenSource cancel = new();
        using MemoryStream output = new();
        Task saving = Raster.SaveAllAsync([raster], output, Egami.Formats.Png.PngFormat.Info, SavedWith(client), cancel.Token);
        await Task.Delay(50, CancellationToken.None);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => saving.WaitAsync(TimeSpan.FromSeconds(30), CancellationToken.None));
        Assert.Equal(1, authorities.StampRequests);
    }

    [Fact]
    public async Task SaveAsyncAsksTheAuthorityWithoutBlockingToo()
    {
        Authorities authorities = new();
        using HttpClient client = new(authorities, disposeHandler: false);
        using Raster<Egami.Pixels.Rgb8> raster = Raster.Create<Egami.Pixels.Rgb8>(16, 16);
        using MemoryStream output = new();
        await raster.SaveAsync(output, Egami.Formats.Png.PngFormat.Info, SavedWith(client), TestContext.Current.CancellationToken);
        Assert.Equal(1, authorities.AsyncRequests);
        Assert.Equal(1, authorities.StampRequests);
    }

    // ---- an authority that sends its headers and then stalls ---------------------------------------------------------------------

    private static HttpClient Impatient(Authorities authorities) => new(authorities, disposeHandler: false) { Timeout = TimeSpan.FromMilliseconds(400) };

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AStalledTimeStampBodyEndsAsAWarningWithinTheClientsTimeout(bool sync)
    {
        Authorities authorities = new() { Stamping = Mode.StallBody };
        (byte[] file, C2paSigningResult result) = await Task.Run(() => Stamped(authorities, sync: sync, timeout: Impatient), TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        EgamiDiagnostic warning = Assert.Single(result.Warnings, w => w.Id == "Signing.TimeStampFailed");
        Assert.Contains("tsa.example", warning.Message, StringComparison.Ordinal);
        Assert.Equal(1, authorities.StampRequests);
        Assert.Empty(Failures(Verify(file)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AStalledTimeStampBodyIsARefusalWhenTheStampIsRequired(bool sync)
    {
        Authorities authorities = new() { Stamping = Mode.StallBody };
        InvalidOperationException refused = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Task.Run(() => Stamped(authorities, require: true, sync: sync, timeout: Impatient), TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));
        Assert.Contains("time stamp", refused.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AStalledOcspBodyEndsAsAWarningWithinTheClientsTimeout(bool sync)
    {
        Authorities authorities = new() { Revocation = Mode.StallBody };
        (_, C2paSigningResult result) = await Task.Run(() => Stamped(authorities, sync: sync, ocsp: true, leaf: Revocable, timeout: Impatient), TestContext.Current.CancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        Assert.Contains(result.Warnings, w => w.Id == "Signing.OcspFailed");
        Assert.Equal(1, authorities.OcspRequests);
    }

    [Fact]
    public async Task ACallersCancellationStillStopsAStalledBody()
    {
        Authorities authorities = new() { Stamping = Mode.StallBody };
        using HttpClient client = new(authorities, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };
        using CancellationTokenSource cancel = new();
        C2paSigningOptions options = new() { Time = Pki.Now, Http = client, TimeStampUrl = TsaUrl };
        Task<C2paSigningResult> signing = Raster.SignContentCredentialsAsync(
            new MemoryStream(Image(true), false), new MemoryStream(), EcSigner(), null, options, null, cancel.Token);
        await Task.Delay(100, CancellationToken.None);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => signing.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AStalledOcspBodyOfARevocationCheckGivesNoResponse(bool sync)
    {
        Authorities authorities = new() { Revocation = Mode.StallBody };
        using HttpClient client = Impatient(authorities);
        OcspQuery query = new(OcspUrl, [0x30, 0x00]);
        OcspResponse? response = await Task.Run(async () => sync ? OcspClient.Send(client, query) : await OcspClient.SendAsync(client, query, CancellationToken.None), TestContext.Current.CancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        Assert.Null(response);
        Assert.Equal(1, authorities.OcspRequests);
    }

    [Fact]
    public void AClientWithoutATimeoutIsStillLimited()
    {
        using HttpClient endless = new() { Timeout = Timeout.InfiniteTimeSpan };
        using HttpClient quick = new() { Timeout = TimeSpan.FromSeconds(7) };
        Assert.Equal(TimeSpan.FromSeconds(100), NetworkLimit.Of(endless));
        Assert.Equal(TimeSpan.FromSeconds(7), NetworkLimit.Of(quick));
    }

    [Fact]
    public void AnOcspResponseOfTheSignerIsStapledAndTheValidatorUsesIt()
    {
        Authorities authorities = new();
        (byte[] file, C2paSigningResult result) = Stamped(authorities, ocsp: true, leaf: Revocable);

        // The authority's certificate names a responder too, and its own issuer is not in the chain.
        Assert.Equal(1, authorities.OcspRequests);
        Assert.Equal<string>([], [.. result.Warnings.Where(w => w.Id is "Signing.OcspFailed" or "Signing.CertificateRevoked").Select(w => w.Id + ": " + w.Message)]);
        Assert.Contains(Verify(file, Trusting()).Signatures[0].Status, s => s.Code == "signingCredential.ocsp.notRevoked");
        byte[] expected = OcspResponse.Request(Certificate.TryRead(Revocable.Data)!, Certificate.TryRead(Authority.Data)!);
        Assert.Equal(expected, authorities.LastOcspRequest);
    }

    [Fact]
    public void ARevokedSignerIsStapledAndReported()
    {
        Authorities authorities = new() { OcspStatus = 1 };
        (byte[] file, C2paSigningResult result) = Stamped(authorities, ocsp: true, leaf: Revocable);

        Assert.Contains(result.Warnings, w => w.Id == "Signing.CertificateRevoked");
        C2paVerification verification = Verify(file, Trusting());
        Assert.Contains(Codes(verification), c => c == "signingCredential.ocsp.revoked");
    }

    [Theory]
    [InlineData(Mode.ServerError)]
    [InlineData(Mode.Garbage)]
    public void AResponderThatFailsIsReportedAndTheFileStillSigns(Mode mode)
    {
        Authorities authorities = new() { Revocation = mode };
        (byte[] file, C2paSigningResult result) = Stamped(authorities, ocsp: true, leaf: Revocable);

        Assert.Contains(result.Warnings, w => w.Id == "Signing.OcspFailed");
        Assert.Equal<string>([], Failures(Verify(file, Trusting())));
    }

    // 10.3.2.6: revocation values are stored only with a time stamp.
    [Fact]
    public void OcspResponsesAreNotStapledWithoutATimeStampAuthority()
    {
        Authorities authorities = new();
        using HttpClient client = new(authorities, disposeHandler: false);
        C2paSigner signer = C2paSigner.Create((ECDsa)Revocable.Key.Native!, [Revocable.Data, Authority.Data]);
        using MemoryStream output = new();
        C2paSigningResult result = Raster.SignContentCredentials(
            new MemoryStream(Image(true), false), output, signer, null, new C2paSigningOptions { Time = Pki.Now, Http = client, StapleOcsp = true });

        Assert.Equal(0, authorities.OcspRequests);
        Assert.Contains(result.Warnings, w => w.Id == "Signing.OcspNeedsTimeStamp");
        Assert.DoesNotContain(Codes(Verify(output.ToArray(), Trusting())), c => c is "signingCredential.ocsp.notRevoked" or "signingCredential.ocsp.revoked");
    }

    [Fact]
    public void OcspResponsesAreLeftOutWhenTheTimeStampCannotBeHad()
    {
        Authorities authorities = new() { Stamping = Mode.ServerError };
        (byte[] file, C2paSigningResult result) = Stamped(authorities, ocsp: true, leaf: Revocable);

        Assert.Equal(1, authorities.OcspRequests);
        Assert.Contains(result.Warnings, w => w.Id == "Signing.OcspDropped");
        Assert.DoesNotContain(Codes(Verify(file, Trusting())), c => c is "signingCredential.ocsp.notRevoked" or "signingCredential.ocsp.revoked");
        Assert.Empty(Failures(Verify(file, Trusting())));
    }

    // 13.5.2: a certificate with an AIA extension has revocation information in the signature, or the signing says it has none.
    [Fact]
    public void ACertificateWithAnOcspAddressThatGetsNoRevocationValuesIsReported()
    {
        C2paSigner signer = C2paSigner.Create((ECDsa)Revocable.Key.Native!, [Revocable.Data, Authority.Data]);
        C2paSigningResult result = Sign(Image(true), signer).Result;
        EgamiDiagnostic warning = Assert.Single(result.Warnings, w => w.Id == "Signing.NoRevocationValues");
        Assert.Contains("StapleOcsp", warning.Message);
        Assert.DoesNotContain(Sign(Image(true)).Result.Warnings, w => w.Id == "Signing.NoRevocationValues");
    }

    [Fact]
    public void ACertificateWithoutAnOcspAddressAsksNobody()
    {
        Authorities authorities = new();
        (byte[] _, C2paSigningResult result) = Stamped(authorities, ocsp: true);
        Assert.Equal(0, authorities.OcspRequests);
        Assert.DoesNotContain(result.Warnings, w => w.Id.StartsWith("Signing.Ocsp", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("tiff/pages3.tif")]
    [InlineData("gif/colors-2.gif")]
    [InlineData("webp/lossless-colors-16.webp")]
    [InlineData("jxl/duck-12bit-lossless.jxl")]
    [InlineData("avif/duck-420-q60.avif")]
    [InlineData("heic/odd-31x17.heic")]
    [InlineData("mpf/uhdr-default.jpg")]
    public void EveryFormatTakesAStampedSignature(string name)
    {
        byte[] source = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "images", name));
        using HttpClient client = new(new Authorities(), disposeHandler: false);
        C2paSigningOptions options = new() { Time = Pki.Now, Http = client, TimeStampUrl = TsaUrl };
        using MemoryStream output = new();
        Raster.SignContentCredentials(new MemoryStream(source, false), output, EcSigner(), null, options);

        C2paVerification verification = Verify(output.ToArray(), Trusting());
        Assert.Empty(Failures(verification));
        Assert.NotNull(Assert.Single(verification.Signatures).TimeStamp);
    }

    [Fact]
    public void AStampOverAnotherSignatureIsNotOneOfThisClaim()
    {
        // The validator's own check, which the signer's must agree with: a token of other data is a mismatch.
        (byte[] file, _) = Stamped(new Authorities { Stamping = Mode.Good });
        byte[] token = Pki.TimeStamp([1, 2, 3], Tsa, Pki.Now);
        Assert.NotNull(SigningNetwork.Check(token, "2.16.840.1.101.3.4.2.1", SHA256.HashData([4]), 1, null));
        Assert.NotNull(Verify(file, Trusting()).Signatures[0].TimeStamp);
    }

    [Fact]
    public void AnIntermediateWhoseIssuerIsNotInTheChainCannotBeAskedAbout()
    {
        TestCertificate middle = Pki.Issue("Middle CA", Root, CertificateShape.Ca with { OcspUrl = OcspUrl });
        TestCertificate leaf = Pki.Issue("Signer under Middle", middle, new CertificateShape());
        using HttpClient client = new(new Authorities(), disposeHandler: false);
        C2paSigner signer = C2paSigner.Create((ECDsa)leaf.Key.Native!, [leaf.Data, middle.Data]);
        C2paSigningOptions options = new() { Time = Pki.Now, Http = client, TimeStampUrl = TsaUrl, StapleOcsp = true };
        using MemoryStream output = new();
        C2paSigningResult result = Raster.SignContentCredentials(new MemoryStream(Image(true), false), output, signer, null, options);

        // The root is left out of a chain, so the responder of the intermediate cannot be told whose certificate it is asked of.
        Assert.Contains(result.Warnings, w => w.Id == "Signing.OcspSkipped");
        Assert.Empty(Failures(Verify(output.ToArray(), Trusting())));
    }

    [Fact]
    [Trait("Category", "Allocation")]
    public void StampingAllocatesNothingThatGrowsWithTheFile()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("EGAMI_ALLOCATION_TESTS") == "1", "Allocation budgets run on demand: set EGAMI_ALLOCATION_TESTS=1.");
        using HttpClient client = new(new Authorities(), disposeHandler: false);
        C2paSigner signer = EcSigner();
        C2paSigningOptions options = new() { Time = Pki.Now, Http = client, TimeStampUrl = TsaUrl };
        long Allocated(int side)
        {
            byte[] file = Image(false, side, side);
            using MemoryStream source = new(file, false);
            using MemoryStream destination = new(file.Length + 65536);
            long fewest = long.MaxValue;
            for (int i = 0; i < 10; i++)
            {
                source.Position = 0;
                destination.SetLength(0);
                long before = GC.GetAllocatedBytesForCurrentThread();
                Raster.SignContentCredentials(source, destination, signer, null, options);
                fewest = Math.Min(fewest, GC.GetAllocatedBytesForCurrentThread() - before);
            }

            return fewest;
        }

        long small = Allocated(24);
        long large = Allocated(1500);
        TestContext.Current.TestOutputHelper?.WriteLine($"{small:N0} bytes; with a file {1500 * 1500 / (24 * 24)} times the pixels: {large:N0} bytes");
        Assert.True(large < small + 4_000, $"{large:N0} bytes for the large file, {small:N0} for the small one.");
    }
}
