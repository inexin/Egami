# Content Credentials (C2PA)

A file with Content Credentials carries a C2PA manifest store: statements about how the file was made and changed, each set
signed by the software or device that made it. Egami reads the store of JPEG, PNG, TIFF, DNG, GIF, WebP, HEIF, HEIC, AVIF
and JPEG XL files and of .c2pa sidecar files, following version 2.5 of the C2PA specification.

Reading verifies nothing. [Verifying a file](#verifying-a-file) says whether the file is the one its credentials describe
and who signed them; [Checking signatures](#checking-signatures) checks a store without its file.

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

## Verifying a file

`Raster.VerifyContentCredentials` (or `VerifyContentCredentialsAsync`) does the whole validation of the specification and
takes the same options as [checking signatures](#checking-signatures). It decodes no pixels.

[!code-csharp[](../../../tests/Egami.DocSamples/ContentCredentials.cs#content)]

It checks:

- the claim signature, the certificates, time stamps and revocation;
- every assertion against the hash the claim holds of it, and the rules for manifests, actions, ingredients and references;
- the file's bytes against the hard binding: a data hash, a general box hash, a BMFF hash with its Merkle trees, a
  multi-asset hash, or a collection hash over files beside a sidecar. A file that has its sidecar beside it must be one
  of the files the collection lists, and a binding counts only when it matches the hash the claim holds of it;
- the manifests of ingredients, back through the file's history, with redactions.

`C2paVerification.State` is the specification's validation state:

| State | Meaning |
| --- | --- |
| `Invalid` | The active manifest or an ingredient breaks a rule |
| `WellFormed` | The manifests are sound; the signature did not verify, was made outside the certificate's validity, or the certificate is revoked |
| `Valid` | Signed by the holder of a certificate that leads to no trust anchor of yours |
| `Trusted` | Signed by a certificate that does |

The values are `C2paValidationState`, and each entry of `IngredientDeltas` is a `C2paIngredientDelta`.

The state is about the manifests. Whether the file is still the one they describe is `IsContentValid`, and `IsAssetValid` is
both: at least `Valid` and matching content. `Status` has the codes of the active manifest and the content,
`IngredientDeltas` what has changed in ingredients since they were added, and `ToJson` writes it all as crJSON.

Some things are reported or left out rather than checked:

- Nothing is fetched: remote stores, cloud data, external references and linked resources are not retrieved.
- Video split into separate segment files (live or adaptive streaming) is not verified; a fragmented file in one piece is.
- Text formats, ZIP and WARC collections and fonts are not read, and neither is the store of an SVG document.
- Identity assertions of other specifications, such as CAWG's, are hashed like any assertion but not validated.
- Soft bindings (watermarks, fingerprints) are not looked up.

A store or a file that holds far more than real ones do is refused or reported as malformed. Past
`SafetyLimits.MaxMetadataBytes` this throws `LimitExceededException`; it bounds the store, what compressed manifests
decompress to and what action templates add to actions. Claims and assertions of more than 100,000 entries throw
`CorruptDataException`, as do more than 500,000 ingredient status codes. A BMFF hash may have 100 exclusions that cover
1,000,000 ranges, and a multi-asset hash 1,000 parts. A JPEG may hold 2,000,000 restart markers beside 100,000 other boxes, and
a certificate's serial number 64 bytes. Redactions and the changed bindings of update manifests count only
when the manifest that states them is signed and named by a matching hash.

The specification is strict where some older files and tools are not, so another validator may accept what Egami calls
`Invalid`: actions of a version 1 claim that name no ingredient, ingredient hashes as early drafts made them, a data hash
that leaves out metadata beside the store, or an update manifest with a thumbnail. Egami is also stricter than the
specification in one place: an ISO base media file (AVIF, HEIC, MP4) that is not fragmented needs a hash of the whole file.
Merkle trees alone, which C2PA 2.5 allows there, are `assertion.bmffHash.mismatch`.

## Showing the result to people

The specification asks more of a program that shows credentials than of one that checks them (14.3 and appendix B):

- **Show data from a file that does not pass with its warnings.** When the state is not at least `Valid`, or
  `IsContentValid` is false, say that the credentials are not valid and that what they say must not be attributed to their
  signer. The same holds for an ingredient manifest that does not pass, which must not be attributed to the file's signer
  either. Better still, show nothing of it.
- **`Valid` is not `Trusted`.** Anyone can make a certificate with any name in it. Show a signer's name as who signed only
  when the state is `Trusted`.
- **What `ReadContentCredentials` returns is unchecked.** Treat it as the file's own claim.
- **Say what was not checked.** An identity assertion (CAWG's `cawg.identity`) is not validated, so do not show the person
  or organization it names as confirmed.
- **Clean the text.** Titles, names and reasons come from whoever made the file. Before showing them, remove control
  characters and the characters that reorder or hide text (U+202A to U+202E, U+E0001 to U+E007F); in HTML, a terminal or a
  prompt to a language model, escape them as for any hostile input. The specification also recommends a check for look-alike
  letters (Unicode Technical Standard #39), which Egami does not do.
- **Fetch nothing by yourself.** Manifests carry links that their author chose.

## Editing and Content Credentials

An edit changes the file's bytes, so its credentials no longer verify. To keep them valid, [sign while
editing](#signing). Otherwise `Raster.EditMetadata` keeps the store unless told otherwise, and its `Metadata.ContentCredentialsInvalid` warning says whether the file verified before the edit (without a
trust list, so it speaks of the signature and the content, not of who signed). `ContentCredentialsEdit.Remove` takes the
store out:

[!code-csharp[](../../../tests/Egami.DocSamples/ContentCredentials.cs#edit)]

On the command line, `egami metadata strip`, `set` and `copy` take `--remove-credentials`, and keep the store without it.
One exception: `strip` without `--keep` drops a JPEG's application segments that are not metadata, the store among them.
With `--sign` they sign what they write instead, as [below](#signing-on-the-command-line).

```sh
egami metadata strip photo.jpg --keep icc,resolution --remove-credentials -o clean.jpg
```

Saving a decoded image writes a new file without the store. To keep the history of an edited file, [sign it
afterwards](#signing).

## Signing

`Raster.SignContentCredentials` adds a signed manifest to a finished JPEG, PNG, TIFF, DNG, GIF, WebP, JPEG XL, HEIF, HEIC or
AVIF file, or writes one as a `.c2pa` sidecar for any format. It changes no pixel: the manifest goes in beside the image data
and a hard binding (the C2PA data hash, or for HEIF files the BMFF hash) covers every other byte of the file. Egami builds and checks the manifest; you bring the key and its certificates.

[!code-csharp[](../../../tests/Egami.DocSamples/ContentCredentialsSigning.cs#sign)]

- **The key.** `C2paSigner.Create` takes a .NET `ECDsa` (ES256, ES384, ES512, or the fully specified ESP256, ESP384 and ESP512
  with `fullySpecified: true`), an `RSA` key (PS256, PS384, PS512, 2048 bits or more) or an `MLDsa` key where the operating
  system has ML-DSA. Anything else, such as Ed25519, a hardware module or a key vault, goes through
  `C2paSigner.FromCallback`: Egami hands it the bytes to sign and uses what comes back. Egami does no private key arithmetic.

  [!code-csharp[](../../../tests/Egami.DocSamples/ContentCredentialsSigning.cs#sign-callback)]

- **Keys from files.** .NET reads PEM and PKCS #12 files into the same objects, and Egami takes them from there. A PEM key
  that is encrypted needs its password: pass it from where your app keeps it, never from source code. The chain goes in as
  DER, the signer's certificate first.

  [!code-csharp[](../../../tests/Egami.DocSamples/ContentCredentialsSigning.cs#sign-from-pem)]

  [!code-csharp[](../../../tests/Egami.DocSamples/ContentCredentialsSigning.cs#sign-from-pfx)]

- **The chain.** The signing certificate first, then the intermediates. A self-signed root at the end is left out, as the
  specification asks. Egami checks the certificate against the claim signing profile and the key against the certificate;
  it warns (`Signing.CredentialInvalid`) when the credential would not verify, and signs anyway, so that a test certificate
  can be used. A key that is not the certificate's throws.
- **No time stamp, by default.** The signature carries the time you sign at, as a claimed time (`C2paSigningOptions.ClaimedTime`).
  Egami fetches nothing unless you pass a client, and says so with a `Signing.NoTimeStamp` warning that names the date the
  certificate expires: after that, the signature cannot be told from one made later. See *Time stamps and OCSP* below.
- **What the manifest says.** `C2paManifestBuilder` has the title, the generator (Egami's by default), the actions you took
  and your own assertions. Egami writes the first action itself: `c2pa.opened` for a file, `c2pa.created` when you set
  `DigitalSourceType` on a file that has no credentials. It also sets `allActionsIncluded`, which is false unless you say
  your list is complete.

  [!code-csharp[](../../../tests/Egami.DocSamples/ContentCredentialsSigning.cs#sign-created)]

- **History.** When the file already has credentials, its active manifest is checked first and becomes the parent
  ingredient of the new one, with the result of the check. Other files that went into the picture are added to
  `C2paManifestBuilder.Ingredients`; their manifests are kept in the store. An edited parent is kept too, with what the
  check found, so the new manifest tells the truth about it: `Signing.ParentInvalid` warns of it, and
  `C2paSigningOptions.RequireValidParent` makes it an error instead.

  [!code-csharp[](../../../tests/Egami.DocSamples/ContentCredentialsSigning.cs#sign-ingredient)]

  [!code-csharp[](../../../tests/Egami.DocSamples/ContentCredentialsSigning.cs#sign-after-edit)]

- **Sidecars.** `C2paSigningOptions.Sidecar` writes the manifest to `<file>.c2pa` and leaves the file alone. It works for
  every format and holds for exactly these bytes. Signing a file again that has a sidecar and no store of its own keeps the
  sidecar's manifests: they become the parent of the new one.

  [!code-csharp[](../../../tests/Egami.DocSamples/ContentCredentialsSigning.cs#sign-sidecar)]

- **Where the store goes.** Each format takes it where the specification says (A.3, A.5): JPEG as APP11 segments (in the
  first picture of a file with Ultra HDR or other pictures, whose offsets Egami corrects), PNG as a `caBX` chunk before the
  image data, TIFF and DNG as the tag 0xCD41 in the last directory, GIF as an application extension before the first image,
  WebP as a `C2PA` chunk at the end of the RIFF, JPEG XL as a `jumb` box, and HEIF, HEIC and AVIF as a `uuid` box after
  `ftyp`. A HEIF file's boxes move, so the offsets in `iloc`, `stco` and `co64` are changed with them,
  as are those of a Canon CR3's `CTBO` box; the BMFF hash holds each box with its offset in the signed file. A box hash (`c2pa.hash.boxes`) is not written. The new store takes the place of every
  one the file had.

  [!code-csharp[](../../../tests/Egami.DocSamples/ContentCredentialsSigning.cs#sign-formats)]

- **SVG.** `SvgDocument.SignContentCredentials` in Egami.Svg signs a finished SVG file: the store is the Base64 text of a
  `c2pa:manifest` element in the `metadata` element, and nothing else in the file is touched. Sign last: any later change to
  the file, even to its white space, breaks the hash. `SvgDocument.VerifyContentCredentials` checks such a file.

  [!code-csharp[](../../../tests/Egami.DocSamples/SvgContentCredentials.cs#sign)]

- **Time stamps and OCSP.** `C2paSigningOptions.Http` is the `HttpClient` Egami uses for these two, and nothing else is
  fetched. With `TimeStampUrl`, the signature is sent to an RFC 3161 authority and the token comes back in the signature's
  `sigTst2` header (C2PA 10.3.2.5.4): a manifest with a time stamp stays valid after the signing certificate expires, one without
  stops verifying then. The token is checked before it is kept: its signature, the hash and the nonce it echoes, and, when
  `ContentCredentialsOptions.TimeStampTrustAnchors` is set in `C2paSigningOptions.Validation`, the authority's chain. An authority
  that fails or answers wrongly gives a `Signing.TimeStampFailed` warning and a file without a time stamp, or with
  `RequireTimeStamp`, an `InvalidOperationException`; `RequireTimeStamp` without a `TimeStampUrl` is an `ArgumentException`. With `StapleOcsp`, each certificate of the chain that names an OCSP
  responder is asked, and the answers go in the signature as `rVals` (13.5.2); a certificate the responder says is revoked
  gives a `Signing.CertificateRevoked` warning (the answer is stapled all the same) and one that cannot be asked a
  `Signing.OcspFailed` or `Signing.OcspSkipped` one. The values are kept only with a time stamp (10.3.2.6): without a
  `TimeStampUrl` nothing is asked (`Signing.OcspNeedsTimeStamp`), and they are left out again when the time stamp cannot be
  had (`Signing.OcspDropped`). A signing certificate with an OCSP address and no values gives `Signing.NoRevocationValues`
  (13.5.2). CRLs are never used. Every request takes the cancellation token.

  [!code-csharp[](../../../tests/Egami.DocSamples/ContentCredentialsSigning.cs#time-stamp)]

- **Thumbnails.** `C2paSigningOptions.Thumbnails` adds a JPEG thumbnail of the file (`c2pa.thumbnail.claim`) and one of the
  parent it was made from (`c2pa.thumbnail.ingredient`, referenced by the ingredient and listed in its `relatedAssertions`),
  at most 1024 pixels on the long side, at quality 80. They are off by default: a thumbnail costs a decode. When the file is
  signed as it is saved from a raster, the raster is the picture and nothing is decoded again. These labels are the current
  ones of C2PA 2.5 (16.6.1); the labels ending in `.jpeg` are deprecated.

  [!code-csharp[](../../../tests/Egami.DocSamples/ContentCredentialsSigning.cs#thumbnails)]

- **Update manifests.** `Raster.UpdateContentCredentials` adds an update manifest (C2PA 11.3.3) when what you want to say changes
  no byte that the file's hard binding covers: that the file was published (`c2pa.published`), that its metadata was edited, or
  that something was redacted. It has no hard binding and no thumbnail, and the file's credentials as its one parent. The store
  stays where it is and keeps its length, so no covered byte moves: sign with `C2paSigningOptions.UpdateRoom` to leave
  padding in the store for updates. In an ISO base media file (AVIF, HEIC) the update manifest goes in a box of its own at
  the end of the file instead, with the purpose `update` (A.5.2), so no room is needed there. An update that does not fit, or that would change a covered byte, throws
  `InvalidOperationException` and leaves the file as it was (the result is checked before the file is replaced). To say
  more, sign a new standard manifest.

  [!code-csharp[](../../../tests/Egami.DocSamples/ContentCredentialsSigning.cs#update)]

- **While saving.** `WriterOptions.ContentCredentials` (a `C2paSaveSigning` with your signer and the file the raster was loaded
  from) signs the file a `Raster.Save` writes, with the same manifest as signing afterwards: the parent is opened
  (`c2pa.opened`) and your actions follow. The raster is encoded once. A new creation, which has no parent, says so with the
  manifest's `DigitalSourceType`. The format has to be one that holds the store.

  [!code-csharp[](../../../tests/Egami.DocSamples/ContentCredentialsSigning.cs#sign-on-save)]

- **Assertions that Egami writes for you.** `C2paManifestBuilder.AddAiDisclosure` (`c2pa.ai-disclosure`, with
  `C2paOversightLevel`), `AddTrainingMining` (`cawg.training-mining`, or the older `c2pa.training-mining`, with
  `C2paTrainingUse`; custom uses go in your own namespace, and the prefix `cawg.` is reserved for the four of the CAWG specification) and `AddMetadata` (`c2pa.metadata`, as JSON-LD with the `@context` written from the XMP prefixes) check
  what the specification says of their fields. The IPTC digital source types are in `C2paDigitalSourceType`.

  [!code-csharp[](../../../tests/Egami.DocSamples/ContentCredentialsSigning.cs#assertion-builders)]

- **While editing metadata.** `MetadataEditOptions.Sign` (a `MetadataEditSigning` with your signer, and optionally a manifest and options) writes the edit and the signature in one pass. The file's credentials
  are checked first and become the parent of a new, standard manifest with the actions `c2pa.opened` and
  `c2pa.edited.metadata` (an update manifest is not allowed for this, 11.3.3). No pixel is decoded or encoded.

  [!code-csharp[](../../../tests/Egami.DocSamples/ContentCredentialsSigning.cs#edit-sign)]

The overloads take a path (the file is replaced when the new one is complete), a source and a destination path, or two
streams, and have `...Async` twins that await the signer and nothing else. An ingredient's `C2paRelationship` is
`ComponentOf` (placed in the picture; Egami adds a `c2pa.placed` action for it) or `InputTo` (used, not placed).

[!code-csharp[](../../../tests/Egami.DocSamples/ContentCredentialsSigning.cs#sign-streams)]

`C2paSigningResult` has the manifest's label,
the state of the parent's credentials, the warnings (also given to the context's diagnostics) and the store's length.
Signing a file in another format without `Sidecar` throws `UnsupportedFormatException`, as does a fragmented HEIF file.
Signing holds the file's bytes only as they pass through, so its memory does not grow with the picture.

The signature is checked against the certificate before the file is written, so a signer that returns something that is not
a signature, or that returns it in the wrong form (a DER sequence for ECDSA, where C2PA wants `r` and `s` side by side),
throws `InvalidOperationException` and leaves the file as it was.

## The command line

`egami credentials show <file>` prints what a file claims, and says that nothing was checked. `egami credentials verify
<file>` validates it; `--json` writes crJSON.

```sh
egami credentials verify photo.jpg --trust C2PA-TRUST-LIST.json --tsa-trust C2PA-TSA-TRUST-LIST.json
```

Its exit code is 0 for a trusted manifest whose content matches, 4 when the content matches and the signer is not trusted,
5 when the file has no credentials and 1 otherwise. `--trust` is for claim signing certificates, `--trust-other` for
signers with the older e-mail protection or document signing purposes. Nothing is fetched unless `--online` asks for
revocation checks.

### Signing on the command line

`egami credentials sign` signs files with the options of [`C2paSigningOptions`](#signing) and a manifest from its
options. The certificate and key come from files, and nothing about them goes on the command line but their names:

<!-- cli-sample: signing -->
```sh
egami credentials sign photo.jpg -o signed.jpg --cert chain.pem --key key.pem --digital-source-type digitalCapture --title "Pond at dawn"
egami credentials sign photo.jpg -o room.jpg --cert signer.pfx --password-env SIGNER_PASSWORD --update-room 12000
egami credentials update room.jpg --in-place --action c2pa.published --cert signer.pfx --password-env SIGNER_PASSWORD
egami metadata set photo.jpg --in-place --copyright "Ada Lovelace" --sign --cert chain.pem --key key.pem
egami credentials verify signed.jpg --trust root.pem
```

- **`--cert`** is a `.pfx` or `.p12` file (key included), or a PEM file with the certificates: the signer's, then the
  authorities above it, in any order. Egami puts the chain in order, leaves out a self-signed root as C2PA asks, and refuses a
  file that holds a certificate that is not part of the chain. **`--key`** is a PEM file (PKCS #8, PKCS #1 or SEC1, or
  encrypted PKCS #8) for a PEM certificate file that does not hold the key; it must be the key of one of the certificates.
- **The password** of an encrypted key or a `.pfx` file comes from the environment variable that `--password-env` names, or is
  asked for at the terminal without being shown. There is no option that takes the password itself: a command line is
  visible to other programs. Egami never writes a password or a key to its output or its messages. On macOS, which cannot
  hold the key of a `.pfx` file in memory only, the key is in a temporary keychain on disk while egami uses it. The keychain
  has a random password that is never stored, and is deleted afterwards.
- **Where it writes** follows the other commands: `-o` names a file, a folder or a template, `--in-place` replaces the
  input (the new file is written beside it and put in its place once complete) and nothing is replaced without one of them.
  `-` reads standard input and writes standard output. Signing never converts: an output named for another format is refused.
  `--sidecar` leaves the image alone and writes `<file>.c2pa` (or the file `-o` names).
- **What it records.** `--action` (repeatable), `--title`, `--parent-title`, `--digital-source-type` (a name from
  `C2paDigitalSourceType`, such as `digitalCapture` or `trainedAlgorithmicMedia`, or its address) and `--claim-generator
  name/version`. `--thumbnails`, `--require-valid-parent` and `--update-room <bytes>` are those of `C2paSigningOptions`.
  A file that has credentials gets them as its parent; one that does not verify is signed with a `Signing.ParentInvalid`
  warning, or refused with `--require-valid-parent`.
- **Time stamps and revocation.** `--tsa <url>` asks an RFC 3161 authority for a time stamp (`--require-tsa` refuses to sign
  without one), and `--ocsp` staples the responders' answers. These are the only requests signing makes; redirects are not
  followed, so give the address the authority answers at.
- **`credentials update`** adds an update manifest to files signed with room for it, for `--action`s that change no covered
  byte (`c2pa.published`, `c2pa.edited.metadata`, `c2pa.redacted`). Without room it leaves the file as it was and says how many
  bytes the update needs.
- **`--sign` on `metadata set`, `strip` and `copy`** signs the edited file as `MetadataEditOptions.Sign` does, with the same
  `--cert`, `--key`, `--password-env`, `--tsa`, `--ocsp`, `--claim-generator` and `--update-room`. The file is signed even when the edit
  changes nothing. These commands write the image as it is, so `--sign` is refused with `--reencode`, a writer option or
  an output in another format, instead of writing a file without credentials, and with `--remove-credentials`.

Signing exits 0 when every file was signed, 1 when one failed (a format that cannot hold the store, a parent that must be
valid, an update without room), and 2 for a mistake in the options or the key files. The warnings of the signing (no time
stamp, a certificate that is not valid yet or has expired, a parent that did not verify) go to standard error.

### Signing through `egami mcp`

An assistant can sign only with a key the person who started the server gave it. `egami mcp --sign-cert chain.pem --sign-key
key.pem` (or `--sign-cert signer.pfx`, with `--sign-password-env NAME` for a password and `--sign-tsa <url>` for a time stamp)
loads the key once, when the server starts, and offers the tools `credentials_sign` and `credentials_update`. Without
`--sign-cert` those two tools do not exist, and the `sign` option of the metadata tools answers that the server has no key.
A tool call has no argument for a certificate, a key, a password or a time stamp address, and the key is never in a result or a
message. Paths follow the rules of the other tools: only the folders the assistant may use, and no input is replaced unless the
call says `in_place`.

`egami mcp` is the part to guard: an assistant that can call `credentials_sign` can put your signature on any image it can
reach. Start the server with a key only for work you would sign yourself, and tell the assistant what it is for.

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
claim describes: that is [verifying a file](#verifying-a-file).

### What is trusted

Egami ships no trust list and never reads the operating system's certificate stores. `ContentCredentialsOptions` takes:

- `TrustAnchors`: roots for claim signing certificates, such as the
  [C2PA trust list](https://github.com/c2pa-org/conformance-public), read with `C2paTrustAnchor.ReadPem`;
- `PurposeTrustAnchors`: roots for signers with another extended key usage, such as e-mail protection;
- `TimeStampTrustAnchors`: the time stamping authorities, such as the C2PA TSA trust list. Without them time stamps are
  `timeStamp.untrusted`, and certificates are judged at the current time;
- `PrivateCredentials`: signing certificates the user chose to trust as they are;
- `Time`: the time to validate at, instead of now.

The C2PA trust lists come as PEM and as JSON (ETSI TS 119 602). `C2paTrustAnchor.ReadPem` reads the first and
`C2paTrustAnchor.ReadJson` the second, which also says when each authority was trusted, so one that was withdrawn still
counts for what it signed before, given a trusted time stamp:

[!code-csharp[](../../../tests/Egami.DocSamples/ContentCredentials.cs#trust-json)]

A JSON list's dates are applied as they stand: an authority counts from the date the list gives it, so a signature from
before it was listed is untrusted. The PEM form has no dates and no such limit. The list's own signature is not checked, so
take the file from where you trust it.

### The network

Nothing is fetched by default. Set `ContentCredentialsOptions.Http` to let Egami ask an OCSP responder whether a trusted
certificate is revoked; the query tells the certificate's authority which credential you are checking. The responder's
address comes from the certificate, so give a client whose handler limits where it may connect if your trust anchors are
not ones you control.
