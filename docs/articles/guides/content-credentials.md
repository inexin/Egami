# Content Credentials (C2PA)

A file with Content Credentials carries a C2PA manifest store: statements about how the file was made and changed, each set
signed by the software or device that made it. Egami reads the store of JPEG, PNG, TIFF, DNG, GIF, WebP, HEIF, HEIC, AVIF
and JPEG XL files and of .c2pa sidecar files, following version 2.5 of the C2PA specification.

Reading verifies nothing. [Checking signatures](#checking-signatures) says who signed each claim. **Hashes are not checked
yet**, so a validly signed store may describe other pixels than the ones in the file.

## Reading

`Raster.ReadContentCredentials` takes a path, a stream or bytes. It decodes no pixels and never uses the network. It returns
`null` when the file has no store where its format keeps one.

[!code-csharp[](../../../tests/Egami.DocSamples/ContentCredentials.cs#read)]

[!code-csharp[](../../../tests/Egami.DocSamples/ContentCredentials.cs#read-async)]

`C2paManifestStore.Location` says where the store was found (`C2paStoreLocation`): embedded, in a sidecar file beside the
path, or nowhere, when the file's XMP only names a remote store; then `RemoteUri` has the address, which Egami does not
fetch. `C2paManifestStore.Parse` reads a store's bytes on their own. For SVG, `SvgDocument.ReadContentCredentials` in
Egami.Svg reads the store a document carries.

## The model

- `C2paManifestStore` holds the manifests. The last, `ActiveManifest`, describes the file as it is now. `Resolve` follows a
  `self#jumbf=` URI.
- `C2paManifest` is a standard or an update manifest (`C2paManifestKind`) with its assertions, its `C2paClaim` and the claim
  signature's bytes.
- `C2paClaim` names the generator (`C2paGenerator`) and lists the assertions as `C2paHashedUri` references.
- `C2paStatus` says what is wrong, with the specification's codes, such as `claim.missing` or
  `manifest.inaccessible.malformed`. A damaged store throws nothing: it has statuses. Data built to exhaust memory or the
  stack throws, as everywhere in Egami (see [Security](security.md)).

## Assertions

Each `C2paAssertion` has its label, its content (`C2paContentType`, `Data`) and, for CBOR and JSON, a `Value`. The standard
ones have classes of their own:

| Class | What it says |
| --- | --- |
| `C2paActionsAssertion` | What was done (`C2paAction`), with templates merged in |
| `C2paIngredientAssertion` | What the file was made from, linked to that file's manifest when the store has it |
| `C2paMetadataAssertion` | Metadata as JSON-LD, such as EXIF or IPTC properties |
| `C2paEmbeddedDataAssertion` | Thumbnails, icons and other embedded files |
| `C2paAlternativeContentAssertion` | Another representation, such as an original preservation image |
| `C2paSoftBindingAssertion` | Watermarks and fingerprints (`C2paSoftBindingBlock`) |
| `C2paTimeStampAssertion`, `C2paCertificateStatusAssertion` | Time stamp tokens and OCSP responses |
| `C2paAiDisclosureAssertion` | The AI model used |
| `C2paTrainingMiningAssertion` | Whether the file may be used for training and data mining (`C2paTrainingMiningEntry`) |
| `C2paAssetTypeAssertion` | What kind of asset it is (`C2paAssetType`) |

Actions and soft bindings can name where they apply: a `C2paRegion` of one or more `C2paRange`s, a spatial one with a
`C2paShape`.

[!code-csharp[](../../../tests/Egami.DocSamples/ContentCredentials.cs#assertions)]

## Checking signatures

`C2paManifestStore.VerifySignatures` (or `VerifySignaturesAsync`) checks each manifest's claim signature and returns one
`C2paSignatureVerification` per manifest:

- the signature over the claim: ES256, ES384, ES512 and their ESP forms, PS256, PS384, PS512, Ed25519 and ML-DSA-44, 65
  and 87;
- the signing certificate against the C2PA certificate profile, and its path to a trust anchor (RFC 5280);
- time stamps (RFC 3161), in the signature or in time stamp assertions;
- revocation, from OCSP responses the file carries, and online if you ask.

[!code-csharp[](../../../tests/Egami.DocSamples/ContentCredentials.cs#verify)]

`Status` has the specification's codes, and `C2paStatus.Kind` says whether each is a success, information or a failure.
`IsSignatureValid`, `IsSignerTrusted` and `HasNoFailure` summarize them. None of them says that the file is the one the
claim describes.

### What is trusted

Egami ships no trust list and never reads the operating system's certificate stores. `ContentCredentialsOptions` takes:

- `TrustAnchors`: roots for claim signing certificates, such as the
  [C2PA trust list](https://github.com/c2pa-org/conformance-public), read with `C2paTrustAnchor.ReadPem`;
- `PurposeTrustAnchors`: roots for signers with another extended key usage, such as e-mail protection;
- `TimeStampTrustAnchors`: the time stamping authorities, such as the C2PA TSA trust list. Without them time stamps are
  `timeStamp.untrusted`, and certificates are judged at the current time;
- `PrivateCredentials`: signing certificates the user chose to trust as they are;
- `Time`: the time to validate at, instead of now.

### The network

Nothing is fetched by default. Set `ContentCredentialsOptions.Http` to let Egami ask an OCSP responder whether a trusted
certificate is revoked; the query tells the certificate's authority which credential you are checking. The responder's
address comes from the certificate, so give a client whose handler limits where it may connect if your trust anchors are
not ones you control.

Editing or saving an image does not keep its Content Credentials valid; see
[Editing metadata without re-encoding](metadata-editing.md).
