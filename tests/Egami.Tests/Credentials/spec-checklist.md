# C2PA 2.5: "shall" checklist

Every sentence with "shall" in clauses 5, 8 to 13, 14.5 to 14.12 and 16 and appendices A (image parts),
C and G of the [C2PA specification 2.5](https://spec.c2pa.org/) (CC BY 4.0, Coalition for Content Provenance and
Authenticity). The line numbers are those of `C2PA_Specification-2.5.md` in c2pa-org/specifications; each row gives the
sentence's first words.

Status: **done** = Egami does it; **writer** = a rule for claim generators; **caller** = the app's to keep; **n/a** = outside this package.

caller: 4, done: 543, n/a: 211, writer: 323 (total 1081).

| Line | Clause | Sentence | Status | Where |
|--:|---|---|---|---|
| 569 | 5.1 | In this specification, when a construct is marked as … | done | Deprecated constructs are read: c2pa.claim, c2md, v1 actions/ingredients, templateParameters (ContentCredentialsParser, AssertionDecoder; C2paStoreTests.ReadsVersion1Claims, ReadsIngredientsAndFollowsThem) |
| 573 | 5.1 | A validator shall be compatible with at least one … | done | Deprecated constructs are read: c2pa.claim, c2md, v1 actions/ingredients, templateParameters (ContentCredentialsParser, AssertionDecoder; C2paStoreTests.ReadsVersion1Claims, ReadsIngredientsAndFollowsThem) |
| 573 | 5.1 | A validator that is compatible with a specific version … | done | Deprecated constructs are read: c2pa.claim, c2md, v1 actions/ingredients, templateParameters (ContentCredentialsParser, AssertionDecoder; C2paStoreTests.ReadsVersion1Claims, ReadsIngredientsAndFollowsThem) |
| 825 | 8.2.1 | The C2PA namespace, `c2pa`, shall be the beginning of … | writer | Claim generator rule; this stage only reads. |
| 827 | 8.2.1 | Entity-specific namespaces, meaning any namespace other than `c2pa` or … | writer | Claim generator rule; this stage only reads. |
| 832 | 8.2.1 | The period-separated components of an entity-specific namespace shall follow … | writer | Claim generator rule; this stage only reads. |
| 867 | 8.3 | Existing fields shall not be removed. | writer | Claim generator rule; this stage only reads. |
| 871 | 8.3 | Deprecated fields for C2PA standard assertions shall be indicated … | writer | Claim generator rule; this stage only reads. |
| 871 | 8.3 | Claim generators shall not insert data into deprecated assertion … | writer | Claim generator rule; this stage only reads. |
| 873 | 8.3 | In those situations where a non-backwards compatible change is … | writer | Claim generator rule; this stage only reads. |
| 893 | 8.6 | The assertions and assertion store shall be stored as … | done | Assertions are read from their store and matched by hashed URI (ManifestValidator.CheckReferences; ContentValidationTests.TheClaimsReferencesMustMatchTheStore) |
| 909 | 8.8 | Redaction shall be performed either by removing the entire … | writer | Claim generator rule; this stage only reads. |
| 911 | 8.8 | In addition, a record that something was removed shall … | writer | Claim generator rule; this stage only reads. |
| 913 | 8.8 | When redacting an ingredient assertion that references a C2PA … | writer | Claim generator rule; this stage only reads. |
| 920 | 8.8 | Claim generators shall not redact assertions with a label … | writer | Claim generator rule; this stage only reads. |
| 920 | 8.8 | When creating an update manifest, the claim generator shall … | writer | Claim generator rule; this stage only reads. |
| 942 | 8.9 | A direct `tdate`, or a map without `timeStampType`, shall … | done | Time maps give their value; tdate and map alike (AssertionDecoder.Time; C2paStoreTests.ReadsActionsWithTemplates) |
| 960 | 9.1 | A `c2pa` URN shall consist of two mandatory and … | writer | Claim generator rule; this stage only reads. |
| 971 | 9.1 | When present, the "Claim Generator identifier" string shall consist … | writer | Claim generator rule; this stage only reads. |
| 973 | 9.1 | When present, the "Version and Reason" string shall consist … | writer | Claim generator rule; this stage only reads. |
| 973 | 9.1 | In addition, when a "Version and Reason" string is … | writer | Claim generator rule; this stage only reads. |
| 1026 | 9.2 | In such a case, the modified version of the … | writer | Claim generator rule; this stage only reads. |
| 1030 | 9.2 | If the current URN does not contain a "Claim … | writer | Claim generator rule; this stage only reads. |
| 1032 | 9.2 | In all cases, the claim generator shall append a … | writer | Claim generator rule; this stage only reads. |
| 1043 | 9.3 | When working with assets that do not contain a … | writer | Claim generator rule; this stage only reads. |
| 1053 | 9.4.1 | All references to information in the manifest, whether stored … | writer | Claim generator rule; this stage only reads. |
| 1058 | 9.4.1 | When the reference is to a compressed manifest, the … | done | No brob in URIs; compressed manifests resolve by their own label (ContentCredentialsParser.ReadCompressed; C2paStoreTests.ReadsCompressedManifests) |
| 1058 | 9.4.1 | In addition, the URI reference to a compressed manifest … | done | No brob in URIs; compressed manifests resolve by their own label (ContentCredentialsParser.ReadCompressed; C2paStoreTests.ReadsCompressedManifests) |
| 1060 | 9.4.1 | When resolving an internal JUMBF URI reference, if any … | done | Ambiguous labels resolve to nothing (FindManifest, FindAssertion; C2paStoreTests.RefusesAmbiguousLabels) |
| 1097 | 9.4.2.1 | Because assertion stores shall be located in the same … | done | self#jumbf only, absolute or relative, no ".." (C2paManifestStore.Resolve; C2paStoreTests.ResolvesNothingElse) |
| 1097 | 9.4.2.1 | These `self#jumbf` URIs may be relative to the entire … | done | self#jumbf only, absolute or relative, no ".." (C2paManifestStore.Resolve; C2paStoreTests.ResolvesNothingElse) |
| 1097 | 9.4.2.1 | URIs shall not contain the sequence `..` (a pair … | done | self#jumbf only, absolute or relative, no ".." (C2paManifestStore.Resolve; C2paStoreTests.ResolvesNothingElse) |
| 1142 | 9.4.2.2 | If present, this field shall be used as the … | writer | Claim generator rule; this stage only reads. |
| 1152 | 9.4.2.3 | When creating a URI reference to any JUMBF box … | done | Hash over the box content without its header (ManifestValidator.Matches; ContentValidationTests) |
| 1176 | 10.1 | A claim is encoded as a JUMBF superbox with … | writer | Claim generator rule; this stage only reads. |
| 1181 | 10.1 | Validators should still accept this label (and associated `claim-map`), … | done | c2pa.claim is read (ContentCredentialsParser.ReadClaim; C2paStoreTests.ReadsVersion1Claims) |
| 1321 | 10.2.2 | The `alg` field shall contain the hash algorithm used … | writer | Claim generator rule; this stage only reads. |
| 1321 | 10.2.2 | The value of this field, if present, shall be … | writer | Claim generator rule; this stage only reads. |
| 1321 | 10.2.2 | If the `alg` field is not present, then each … | writer | Claim generator rule; this stage only reads. |
| 1323 | 10.2.2 | If present, the value of `dc:title` shall be a … | writer | Claim generator rule; this stage only reads. |
| 1328 | 10.2.2 | When no XMP is available, then some other unique … | writer | Claim generator rule; this stage only reads. |
| 1333 | 10.2.2 | The `signature` field shall be present and it shall … | writer | Claim generator rule; this stage only reads. |
| 1335 | 10.2.2 | The `created_assertions` field shall be present and it shall … | writer | Claim generator rule; this stage only reads. |
| 1335 | 10.2.2 | In a standard manifest, it shall contain, at minimum, … | writer | Claim generator rule; this stage only reads. |
| 1340 | 10.2.2 | When present, the `gathered_assertions` field shall contain one or … | writer | Claim generator rule; this stage only reads. |
| 1345 | 10.2.2 | When present, the `redacted_assertions` field shall contain one or … | writer | Claim generator rule; this stage only reads. |
| 1356 | 10.2.3.1 | Detailed information about the claim generator shall be present … | done | GeneratorInfo comes from claim_generator_info (C2paClaim.GeneratorInfo) |
| 1356 | 10.2.3.1 | A Manifest Consumer shall use the value of `claim_generator_info` … | done | GeneratorInfo comes from claim_generator_info (C2paClaim.GeneratorInfo) |
| 1364 | 10.2.3.2 | When adding a `claim_generator_info` field, its value is a … | writer | Claim generator rule; this stage only reads. |
| 1364 | 10.2.3.2 | The data in this object shall represent the non-human … | writer | Claim generator rule; this stage only reads. |
| 1366 | 10.2.3.2 | The value of the `icon` field, if present, shall … | writer | Claim generator rule; this stage only reads. |
| 1366 | 10.2.3.2 | This hashed URI shall be to an embedded data … | writer | Claim generator rule; this stage only reads. |
| 1371 | 10.2.3.2 | A `specVersion` field should be present, and if so, … | writer | Claim generator rule; this stage only reads. |
| 1405 | 10.3.2.1 | The claim shall contain a `created_assertions` field and may … | writer | Claim generator rule; this stage only reads. |
| 1405 | 10.3.2.1 | In a standard manifest, the `created_assertions` field’s value shall … | writer | Claim generator rule; this stage only reads. |
| 1407 | 10.3.2.1 | If any assertions in ingredient claims are being redacted, … | writer | Claim generator rule; this stage only reads. |
| 1414 | 10.3.2.2 | If a manifest with the same unique identifier is … | writer | Claim generator rule; this stage only reads. |
| 1414 | 10.3.2.2 | If they are identical, the new manifest shall be … | writer | Claim generator rule; this stage only reads. |
| 1414 | 10.3.2.2 | If they are different, the new manifest shall be … | writer | Claim generator rule; this stage only reads. |
| 1431 | 10.3.2.4 | For both types of manifests, standard and update, the … | writer | Claim generator rule; this stage only reads. |
| 1443 | 10.3.2.5.1 | A manifest shall contain only one time stamp. | writer | Claim generator rule; this stage only reads. |
| 1451 | 10.3.2.5.2 | A claim generator shall not create one, but a … | done | sigTst is read and checked (SignatureValidator.TimeStamp; SignatureValidationTests) |
| 1453 | 10.3.2.5.2 | A "v2 payload" shall be used by claim generators … | writer | Claim generator rule; this stage only reads. |
| 1461 | 10.3.2.5.3 | All time stamps shall be obtained as described in … | writer | Claim generator rule; this stage only reads. |
| 1463 | 10.3.2.5.3 | The `MessageImprint` of the `TimeStampReq` structure (RFC 3161, section … | writer | Claim generator rule; this stage only reads. |
| 1465 | 10.3.2.5.3 | The `context` element shall be `CounterSignature`. | writer | Claim generator rule; this stage only reads. |
| 1467 | 10.3.2.5.3 | The `payload` element shall be the value described by … | writer | Claim generator rule; this stage only reads. |
| 1477 | 10.3.2.5.3 | The `certReq` boolean of the `TimeStampReq` structure shall be … | writer | Claim generator rule; this stage only reads. |
| 1483 | 10.3.2.5.4 | If present, the value of this header shall be … | writer | Claim generator rule; this stage only reads. |
| 1483 | 10.3.2.5.4 | The content of the `TimeStampResp` structure received in reply … | writer | Claim generator rule; this stage only reads. |
| 1485 | 10.3.2.5.4 | v2 time stamps shall be stored in a COSE … | writer | Claim generator rule; this stage only reads. |
| 1485 | 10.3.2.5.4 | When present, the value of this header shall be … | writer | Claim generator rule; this stage only reads. |
| 1485 | 10.3.2.5.4 | The value of the `timeStampToken` field of the `TimeStampResp` … | writer | Claim generator rule; this stage only reads. |
| 1485 | 10.3.2.5.4 | It shall be formatted as a DER-encoded RFC 3161 … | writer | Claim generator rule; this stage only reads. |
| 1490 | 10.3.2.5.4 | If no time stamps are included, then neither header … | writer | Claim generator rule; this stage only reads. |
| 1512 | 10.3.2.6 | If credential revocation information is attached in this manner, … | writer | Claim generator rule; this stage only reads. |
| 1569 | 11.3.1 | All C2PA Manifests shall contain an assertion store, a … | done | Missing store, claim or signature is reported (ContentCredentialsParser.ReadManifest; C2paStoreTests.ReportsClaimAndSignatureFailures) |
| 1574 | 11.3.2 | A standard C2PA Manifest shall contain exactly one hard … | done | ManifestValidator.CheckStandardManifest, assertion.multipleHardBindings; ContentValidationTests.AStandardManifestNeedsOneHardBindingAndActions |
| 1581 | 11.3.3 | An Update Manifest shall not contain assertions of types … | done | ManifestValidator.CheckUpdateManifest, ByteHashes.Data shifts the offsets of the store; ContentValidationTests.AnUpdateManifestRestsOnItsParentsBinding |
| 1583 | 11.3.3 | In cases where the existing content binding (e.g., a … | done | ManifestValidator.CheckUpdateManifest, ByteHashes.Data shifts the offsets of the store; ContentValidationTests.AnUpdateManifestRestsOnItsParentsBinding |
| 1585 | 11.3.3 | An Update Manifest may contain assertions of type `c2pa.actions` … | done | ManifestValidator.CheckUpdateManifest, ByteHashes.Data shifts the offsets of the store; ContentValidationTests.AnUpdateManifestRestsOnItsParentsBinding |
| 1596 | 11.3.3 | An Update Manifest shall not contain a thumbnail assertion. | done | ManifestValidator.CheckUpdateManifest, ByteHashes.Data shifts the offsets of the store; ContentValidationTests.AnUpdateManifestRestsOnItsParentsBinding |
| 1601 | 11.3.3 | The Update Manifest shall contain exactly one `c2pa.ingredient.v3` assertion … | done | ManifestValidator.CheckUpdateManifest, ByteHashes.Data shifts the offsets of the store; ContentValidationTests.AnUpdateManifestRestsOnItsParentsBinding |
| 1621 | 11.5 | This serialized format shall be used also in formats … | writer | Claim generator rule; this stage only reads. |
| 1621 | 11.5 | The following type, label, and content requirements shall apply: | writer | Claim generator rule; this stage only reads. |
| 1636 | 11.5 | The boxes defined in Table 2, “C2PA JUMBF boxes” … | done | c2md reads as a standard manifest (ContentCredentialsParser.IsManifest) |
| 1636 | 11.5 | Manifest Consumers shall accept `c2md` superboxes as standard C2PA … | done | c2md reads as a standard manifest (ContentCredentialsParser.IsManifest) |
| 1641 | 11.5.1 | The C2PA Assertion Store is a JUMBF superbox that … | done | Store and assertion store found by type and label (ContentCredentialsParser.ParseStore, ReadManifest) |
| 1641 | 11.5.1 | It shall contain one or more JUMBF superboxes (called … | done | Store and assertion store found by type and label (ContentCredentialsParser.ParseStore, ReadManifest) |
| 1641 | 11.5.1 | These superboxes shall each have a label as defined … | done | Store and assertion store found by type and label (ContentCredentialsParser.ParseStore, ReadManifest) |
| 1651 | 11.5.2 | The `brob` box shall have box ID of `0x62726F62` … | done | brob box, c2cm type, same label, Brotli of a whole manifest (ContentCredentialsParser.ReadCompressed; C2paStoreTests.ReadsCompressedManifests) |
| 1653 | 11.5.2 | For either type of manifest, the value of the … | done | brob box, c2cm type, same label, Brotli of a whole manifest (ContentCredentialsParser.ReadCompressed; C2paStoreTests.ReadsCompressedManifests) |
| 1673 | 11.5.3.1 | A C2PA Manifest Consumer shall never process an assertion, … | done | Only boxes inside the store are read; unknown superbox types skipped (ContentCredentialsParser; C2paStoreTests.SkipsBoxesItDoesNotKnow) |
| 1673 | 11.5.3.1 | Additionally, when a C2PA Manifest Consumer encounters a JUMBF … | done | Only boxes inside the store are read; unknown superbox types skipped (ContentCredentialsParser; C2paStoreTests.SkipsBoxesItDoesNotKnow) |
| 1681 | 11.5.3.2 | All JUMBF Description boxes (ISO 19566-5:2023, A.3) used in … | writer | Claim generator rule; this stage only reads. |
| 1681 | 11.5.3.2 | In addition, because JUMBF URIs are used to refer … | writer | Claim generator rule; this stage only reads. |
| 1683 | 11.5.3.2 | When including a salt in a _PRIVATE_ box as … | writer | Claim generator rule; this stage only reads. |
| 1688 | 11.5.3.3 | As described in the JUMBF specification (ISO 19566-5:2023, A.3), … | writer | Claim generator rule; this stage only reads. |
| 1690 | 11.5.3.3 | Because labels are used as part of JUMBF URIs, … | writer | Claim generator rule; this stage only reads. |
| 1700 | 11.5.3.4 | If the _Requestable_ and _Label Present_ toggles are both … | writer | Claim generator rule; this stage only reads. |
| 1745 | 11.7 | To accomplish this, a multiple step approach shall be … | writer | Claim generator rule; this stage only reads. |
| 1750 | 11.7.1 | When creating a standard manifest, its claim shall include … | writer | Claim generator rule; this stage only reads. |
| 1758 | 11.7.1 | When the size or location (or both) of the … | writer | Claim generator rule; this stage only reads. |
| 1758 | 11.7.1 | The value of the `pad` key shall consist of … | writer | Claim generator rule; this stage only reads. |
| 1760 | 11.7.1 | Claim generators shall ensure that changes to pad data … | writer | Claim generator rule; this stage only reads. |
| 1800 | 11.7.4 | If the serialized `COSE_Sign1_Tagged` structure exceeds the reserved size … | writer | Claim generator rule; this stage only reads. |
| 1807 | 11.8 | As the C2PA Manifest Store is a JUMBF box, … | n/a | Media type of a served store; no network. |
| 1837 | 12.1 | All cryptographic hashes used in the creation and validation … | done | SHA2-256, 384 and 512 only; the nearest alg identifier, else the claim's (BindingScope.Algorithm) |
| 1839 | 12.1 | A list of hash algorithms that generators should use … | done | Only SHA2-256, 384 and 512 for time stamp imprints and RSA/ECDSA (CertificatePath, SignatureAlgorithms.Hash); asset and assertion hashes are stage C |
| 1841 | 12.1 | A list of hash algorithms that validators should support … | done | Only SHA2-256, 384 and 512 for time stamp imprints and RSA/ECDSA (CertificatePath, SignatureAlgorithms.Hash); asset and assertion hashes are stage C |
| 1850 | 12.1 | An algorithm shall appear in no more than one … | done | Only SHA2-256, 384 and 512 for time stamp imprints and RSA/ECDSA (CertificatePath, SignatureAlgorithms.Hash); asset and assertion hashes are stage C |
| 1850 | 12.1 | An algorithm that is instantiated over multiple output lengths … | done | Only SHA2-256, 384 and 512 for time stamp imprints and RSA/ECDSA (CertificatePath, SignatureAlgorithms.Hash); asset and assertion hashes are stage C |
| 1850 | 12.1 | If an algorithm does not appear in either list, … | done | Only SHA2-256, 384 and 512 for time stamp imprints and RSA/ECDSA (CertificatePath, SignatureAlgorithms.Hash); asset and assertion hashes are stage C |
| 1850 | 12.1 | For this reason, implementations shall not support additional algorithms … | done | Only SHA2-256, 384 and 512 for time stamp imprints and RSA/ECDSA (CertificatePath, SignatureAlgorithms.Hash); asset and assertion hashes are stage C |
| 1854 | 12.1 | The outputs of hash functions shall be stored as … | done | SHA2-256, 384 and 512 only; the nearest alg identifier, else the claim's (BindingScope.Algorithm) |
| 1854 | 12.1 | Wherever a field contains the output of a hash … | done | SHA2-256, 384 and 512 only; the nearest alg identifier, else the claim's (BindingScope.Algorithm) |
| 1854 | 12.1 | A hash algorithm identifier field should be present in … | done | SHA2-256, 384 and 512 only; the nearest alg identifier, else the claim's (BindingScope.Algorithm) |
| 1854 | 12.1 | If no identifier is present in any of these … | done | SHA2-256, 384 and 512 only; the nearest alg identifier, else the claim's (BindingScope.Algorithm) |
| 1878 | 12.2.1 | A single manifest shall not contain more than one … | writer | Claim generator rule; this stage only reads. |
| 1904 | 12.2.2.3 | For fragmented MP4 (fMP4) files, the assertion itself shall … | done | BmffHash.Fragments, for one file that holds its fragments; fragments in separate files are not read |
| 1911 | 12.2.2.4 | For unstructured text assets that have a C2PA Manifest … | n/a | Text formats are not read. |
| 1916 | 12.2.2.5 | For structured text assets that have a C2PA Manifest … | n/a | Text formats are not read. |
| 1921 | 12.2.2.6 | For files that are written only by appending complete … | n/a | Text formats are not read. |
| 1926 | 12.2.2.7 | In workflows where the C2PA Manifest will refer to … | done | ContentBinding.Collection; ContentValidationTests.ACollectionHashChecksTheFilesBesideTheManifest |
| 1934 | 12.2.2.8 | For file formats that aggregate multiple distinct parts, such … | done | ContentBinding.Parts; ContentValidationTests.AMultiAssetHashAllowsAMissingOptionalPart |
| 1959 | 12.2.3.1 | Because they serve a different purpose, a soft binding … | done | Soft bindings are never a hard binding (ContentBinding.IsHardBinding) |
| 1969 | 12.3 | All claim signatures shall be generated using one of … | writer | Claim generator rule; this stage only reads. |
| 1971 | 12.3 | A list of digital signature algorithms and key types … | done | CoseAlgorithm lists ES, ESP, PS, EdDSA (Ed25519) and ML-DSA (SignatureValidationTests, SignatureAlgorithmTests); the deprecated list is empty |
| 1973 | 12.3 | A list of digital signature algorithms and key types … | done | CoseAlgorithm lists ES, ESP, PS, EdDSA (Ed25519) and ML-DSA (SignatureValidationTests, SignatureAlgorithmTests); the deprecated list is empty |
| 1979 | 12.3 | Nothing in Section 12.1, “Hashing” shall apply to this … | done | CoseAlgorithm lists ES, ESP, PS, EdDSA (Ed25519) and ML-DSA (SignatureValidationTests, SignatureAlgorithmTests); the deprecated list is empty |
| 2030 | 12.3.1 | Implementations shall check that keys provided for signing or … | done | A key that is not right for the algorithm verifies nothing (CoseAlgorithm.Verify, SignatureAlgorithms; SignatureValidationTests) |
| 2036 | 12.3.1 | P-256 keys shall be used with `ES256` or `ESP256`, … | done | A key that is not right for the algorithm verifies nothing (CoseAlgorithm.Verify, SignatureAlgorithms; SignatureValidationTests) |
| 2046 | 12.3.1 | Implementations shall refuse to generate or verify signatures with … | done | A key that is not right for the algorithm verifies nothing (CoseAlgorithm.Verify, SignatureAlgorithms; SignatureValidationTests) |
| 2058 | 12.3.2 | Regardless of whether the payload will be present in … | done | Sig_structure built from the claim, never nil (CoseSignature.ToBeSigned) |
| 2058 | 12.3.2 | The `payload` field of `Sig_structure` shall never be `nil`. | done | Sig_structure built from the claim, never nil (CoseSignature.ToBeSigned) |
| 2067 | 12.3.3 | The value for the `context` element shall be `Signature1` … | done | Signature1, or CounterSignature for time stamps; empty external_aad (CoseSignature.ToBeSigned, SignatureValidator) |
| 2067 | 12.3.3 | `Signature` shall not be used. | done | Signature1, or CounterSignature for time stamps; empty external_aad (CoseSignature.ToBeSigned, SignatureValidator) |
| 2071 | 12.3.3 | The `external_aad` element shall be a `bstr` of length … | done | Signature1, or CounterSignature for time stamps; empty external_aad (CoseSignature.ToBeSigned, SignatureValidator) |
| 2071 | 12.3.3 | External authenticated data shall not be used. | done | Signature1, or CounterSignature for time stamps; empty external_aad (CoseSignature.ToBeSigned, SignatureValidator) |
| 2073 | 12.3.3 | The `alg` header specifying the signature algorithm shall be … | done | COSE_Sign1_Tagged with alg in the protected header and a nil payload (CoseSignature.TryRead; SignatureValidationTests) |
| 2079 | 12.3.3 | All digital signatures in C2PA structures shall be a … | done | COSE_Sign1_Tagged with alg in the protected header and a nil payload (CoseSignature.TryRead; SignatureValidationTests) |
| 2081 | 12.3.3 | The same `alg` header in the `Sig_structure` above shall … | done | COSE_Sign1_Tagged with alg in the protected header and a nil payload (CoseSignature.TryRead; SignatureValidationTests) |
| 2083 | 12.3.3 | When the `payload` is specified as detached, its value … | done | COSE_Sign1_Tagged with alg in the protected header and a nil payload (CoseSignature.TryRead; SignatureValidationTests) |
| 2092 | 12.3.4 | If present, it shall represent the time at which … | writer | Claim generator rule; this stage only reads. |
| 2108 | 12.3.6 | In this case, the contents of the `payload` field … | done | Sig_structure built from the claim, never nil (CoseSignature.ToBeSigned) |
| 2113 | 12.3.7 | To locate such a graphic, it shall look inside … | n/a | No user interface: the logotype of a certificate is not shown. Certificates gives the caller the certificate. |
| 2135 | 13.2 | The credential shall be listed in the COSE protected … | done | Exactly one x5chain, else signingCredential.invalid (CoseSignature.Chain; SignatureValidationTests) |
| 2135 | 13.2 | Exactly one instance of an identity credential shall appear … | done | Exactly one x5chain, else signingCredential.invalid (CoseSignature.Chain; SignatureValidationTests) |
| 2135 | 13.2 | `COSE_Sign1_Tagged` structures with no credentials, or two or more … | done | Exactly one x5chain, else signingCredential.invalid (CoseSignature.Chain; SignatureValidationTests) |
| 2135 | 13.2 | Repeating the same credential more than once, including separately … | done | Exactly one x5chain, else signingCredential.invalid (CoseSignature.Chain; SignatureValidationTests) |
| 2135 | 13.2 | An exception is the case where the same X.509 … | done | Exactly one x5chain, else signingCredential.invalid (CoseSignature.Chain; SignatureValidationTests) |
| 2218 | 13.4.1 | A validator shall maintain the following information for evaluating … | done | ContentCredentialsOptions: TrustAnchors, PurposeTrustAnchors, PrivateCredentials |
| 2225 | 13.4.1 | An individual trust anchor configuration shall include the X.509 … | done | ContentCredentialsOptions: TrustAnchors, PurposeTrustAnchors, PrivateCredentials |
| 2227 | 13.4.1 | If a "notBefore" date/time is present, the trust anchor … | done | Anchor notBefore and notAfter against the attested time, else now (CertificatePath.Anchor.AppliesAt; SignatureValidationTests) |
| 2227 | 13.4.1 | If a "notAfter" date/time is present, the trust anchor … | done | Anchor notBefore and notAfter against the attested time, else now (CertificatePath.Anchor.AppliesAt; SignatureValidationTests) |
| 2229 | 13.4.1 | For the `c2pa-kp-claimSigning` (1.3.6.1.4.1.62558.2.1) EKU, the list of trust … | caller | Egami ships no trust list; C2paTrustAnchor.ReadPem loads the C2PA lists. |
| 2242 | 13.4.2 | A validator shall maintain a list of trust anchor … | done | TimeStampTrustAnchors, apart from the signers' anchors |
| 2244 | 13.4.2 | An individual TSA trust anchor configuration shall include the … | done | TimeStampTrustAnchors, apart from the signers' anchors |
| 2246 | 13.4.2 | If a "notBefore" date/time is present, the trust anchor … | done | Anchor dates against the time stamp's time (SignatureValidator.CheckTimeStamp) |
| 2246 | 13.4.2 | If a "notAfter" date/time is present, the trust anchor … | done | Anchor dates against the time stamp's time (SignatureValidator.CheckTimeStamp) |
| 2248 | 13.4.2 | The list shall include, but need not be limited … | caller | Egami ships no trust list; C2paTrustAnchor.ReadPem loads the C2PA lists. |
| 2255 | 13.4.3 | If present, the private credential store shall only apply … | done | PrivateCredentials trusts an exact signer certificate only, never for time stamps; empty until the caller adds to it (SignatureValidator; SignatureValidationTests) |
| 2255 | 13.4.3 | If present, the private credential store shall only allow … | done | PrivateCredentials trusts an exact signer certificate only, never for time stamps; empty until the caller adds to it (SignatureValidator; SignatureValidationTests) |
| 2257 | 13.4.3 | A validator shall not be pre-configured with any entries … | done | PrivateCredentials trusts an exact signer certificate only, never for time stamps; empty until the caller adds to it (SignatureValidator; SignatureValidationTests) |
| 2259 | 13.4.3 | A validator shall only add entries to a private … | caller | The options are the caller's: nothing is added to or removed from them. |
| 2259 | 13.4.3 | Similarly, a validator shall only remove entries from a … | caller | The options are the caller's: nothing is added to or removed from them. |
| 2282 | 13.5 | Therefore, when creating the `x5chain` header as part of … | writer | Claim generator rule; this stage only reads. |
| 2290 | 13.5 | Claim generators shall use only the integer `33` as … | writer | Claim generator rule; this stage only reads. |
| 2290 | 13.5 | Claim generators shall place this header only in the … | writer | Claim generator rule; this stage only reads. |
| 2292 | 13.5 | Validators shall accept either the string `x5chain` or the … | done | String and integer labels, either bucket, 33 when both (CoseSignature.Chain; SignatureValidationTests) |
| 2292 | 13.5 | If both labels are present, this shall be treated … | done | String and integer labels, either bucket, 33 when both (CoseSignature.Chain; SignatureValidationTests) |
| 2292 | 13.5 | Validators shall accept the header from either the protected … | done | String and integer labels, either bucket, 33 when both (CoseSignature.Chain; SignatureValidationTests) |
| 2292 | 13.5 | In compliance with Section 13.2, “Identity of Signers”, if … | done | String and integer labels, either bucket, 33 when both (CoseSignature.Chain; SignatureValidationTests) |
| 2303 | 13.5.1.1 | All C2PA Claim signing certificates shall fulfill the following … | done | Claim signers are checked for algorithm and key (CertificateProfile.CheckAlgorithms; SignatureValidationTests); an RSA-PSS certificate signature must also use a salt as long as its hash, the only kind .NET verifies |
| 2308 | 13.5.1.1 | The `algorithm` field of the `signatureAlgorithm` field shall be … | done | Claim signers are checked for algorithm and key (CertificateProfile.CheckAlgorithms; SignatureValidationTests); an RSA-PSS certificate signature must also use a salt as long as its hash, the only kind .NET verifies |
| 2354 | 13.5.1.1 | Its fields shall have the following requirements as defined … | done | Claim signers are checked for algorithm and key (CertificateProfile.CheckAlgorithms; SignatureValidationTests); an RSA-PSS certificate signature must also use a salt as long as its hash, the only kind .NET verifies |
| 2356 | 13.5.1.1 | The `hashAlgorithm` field shall be present. | done | Claim signers are checked for algorithm and key (CertificateProfile.CheckAlgorithms; SignatureValidationTests); an RSA-PSS certificate signature must also use a salt as long as its hash, the only kind .NET verifies |
| 2358 | 13.5.1.1 | The `algorithm` field of the `hashAlgorithm` field shall be … | done | Claim signers are checked for algorithm and key (CertificateProfile.CheckAlgorithms; SignatureValidationTests); an RSA-PSS certificate signature must also use a salt as long as its hash, the only kind .NET verifies |
| 2367 | 13.5.1.1 | The `maskGenAlgorithm` field shall be present. | done | Claim signers are checked for algorithm and key (CertificateProfile.CheckAlgorithms; SignatureValidationTests); an RSA-PSS certificate signature must also use a salt as long as its hash, the only kind .NET verifies |
| 2369 | 13.5.1.1 | The `algorithm` field of the `parameters` field of the … | done | Claim signers are checked for algorithm and key (CertificateProfile.CheckAlgorithms; SignatureValidationTests); an RSA-PSS certificate signature must also use a salt as long as its hash, the only kind .NET verifies |
| 2372 | 13.5.1.1 | If the `algorithm` field of the `signatureAlgorithm` field is … | done | Claim signers are checked for algorithm and key (CertificateProfile.CheckAlgorithms; SignatureValidationTests); an RSA-PSS certificate signature must also use a salt as long as its hash, the only kind .NET verifies |
| 2374 | 13.5.1.1 | If the `algorithm` field of the `algorithm` field of … | done | Claim signers are checked for algorithm and key (CertificateProfile.CheckAlgorithms; SignatureValidationTests); an RSA-PSS certificate signature must also use a salt as long as its hash, the only kind .NET verifies |
| 2383 | 13.5.1.1 | If the `algorithm` field of the `algorithm` field of … | done | Claim signers are checked for algorithm and key (CertificateProfile.CheckAlgorithms; SignatureValidationTests); an RSA-PSS certificate signature must also use a salt as long as its hash, the only kind .NET verifies |
| 2385 | 13.5.1.1 | If the `algorithm` field of the `algorithm` field of … | done | Claim signers are checked for algorithm and key (CertificateProfile.CheckAlgorithms; SignatureValidationTests); an RSA-PSS certificate signature must also use a salt as long as its hash, the only kind .NET verifies |
| 2388 | 13.5.1.1 | All certificates except those in the private credential store … | done | CertificateProfile.CheckEndEntity and CheckAuthority; not for the private store (SignatureValidationTests) |
| 2390 | 13.5.1.1 | Version shall be `v3` as per RFC 5280, section … | done | CertificateProfile.CheckEndEntity and CheckAuthority; not for the private store (SignatureValidationTests) |
| 2392 | 13.5.1.1 | The `issuerUniqueID` and `subjectUniqueID` optional fields of the `TBSCertificate` … | done | CertificateProfile.CheckEndEntity and CheckAuthority; not for the private store (SignatureValidationTests) |
| 2394 | 13.5.1.1 | The Basic Constraints extension shall follow RFC 5280, section … | done | CertificateProfile.CheckEndEntity and CheckAuthority; not for the private store (SignatureValidationTests) |
| 2394 | 13.5.1.1 | In particular, one of the following shall be true: | done | CertificateProfile.CheckEndEntity and CheckAuthority; not for the private store (SignatureValidationTests) |
| 2396 | 13.5.1.1 | If the certified public key is used to sign … | done | CertificateProfile.CheckEndEntity and CheckAuthority; not for the private store (SignatureValidationTests) |
| 2398 | 13.5.1.1 | If the certified public key is used to sign … | done | CertificateProfile.CheckEndEntity and CheckAuthority; not for the private store (SignatureValidationTests) |
| 2398 | 13.5.1.1 | Only end entity certificates shall be used to sign … | done | CertificateProfile.CheckEndEntity and CheckAuthority; not for the private store (SignatureValidationTests) |
| 2401 | 13.5.1.1 | The Authority Key Identifier extension shall be present in … | done | CertificateProfile.CheckEndEntity and CheckAuthority; not for the private store (SignatureValidationTests) |
| 2403 | 13.5.1.1 | As prescribed in RFC 5280, section 4.2.1.2, the Subject … | done | CertificateProfile.CheckEndEntity and CheckAuthority; not for the private store (SignatureValidationTests) |
| 2405 | 13.5.1.1 | As prescribed in RFC 5280, section 4.2.1.3, the Key … | done | CertificateProfile.CheckEndEntity and CheckAuthority; not for the private store (SignatureValidationTests) |
| 2405 | 13.5.1.1 | Certificates used to sign C2PA manifests shall assert the … | done | CertificateProfile.CheckEndEntity and CheckAuthority; not for the private store (SignatureValidationTests) |
| 2405 | 13.5.1.1 | The `keyCertSign` bit shall only be asserted if the … | done | CertificateProfile.CheckEndEntity and CheckAuthority; not for the private store (SignatureValidationTests) |
| 2407 | 13.5.1.1 | The Extended Key Usage (EKU) extension shall be present … | done | CertificateProfile.CheckEndEntity and CheckAuthority; not for the private store (SignatureValidationTests) |
| 2409 | 13.5.1.1 | The `anyExtendedKeyUsage` EKU (2.5.29.37.0) shall not be present. | done | CertificateProfile.CheckEndEntity and CheckAuthority; not for the private store (SignatureValidationTests) |
| 2411 | 13.5.1.1 | A certificate that signs time stamp countersignatures shall be … | done | CertificateProfile.CheckEndEntity and CheckAuthority; not for the private store (SignatureValidationTests) |
| 2413 | 13.5.1.1 | A certificate that signs OCSP responses for certificates shall … | done | CertificateProfile.CheckEndEntity and CheckAuthority; not for the private store (SignatureValidationTests) |
| 2415 | 13.5.1.1 | If a certificate is valid for either `id-kp-timeStamping` or … | done | CertificateProfile.CheckEndEntity and CheckAuthority; not for the private store (SignatureValidationTests) |
| 2417 | 13.5.1.1 | A certificate should not be valid for any other … | done | RFC 5280 path to an anchor of a purpose the certificate has; no certificate policies are asked for (CertificatePath, SignatureValidator.Anchors; SignatureValidationTests) |
| 2426 | 13.5.1.2 | If the certificate is not present in the private … | done | RFC 5280 path to an anchor of a purpose the certificate has; no certificate policies are asked for (CertificatePath, SignatureValidator.Anchors; SignatureValidationTests) |
| 2426 | 13.5.1.2 | Any failure of that validation algorithm shall mean the … | done | RFC 5280 path to an anchor of a purpose the certificate has; no certificate policies are asked for (CertificatePath, SignatureValidator.Anchors; SignatureValidationTests) |
| 2428 | 13.5.1.2 | A validator shall ensure a signing certificate is authorized … | done | RFC 5280 path to an anchor of a purpose the certificate has; no certificate policies are asked for (CertificatePath, SignatureValidator.Anchors; SignatureValidationTests) |
| 2430 | 13.5.1.2 | When validating a certificate used to sign a C2PA … | done | RFC 5280 path to an anchor of a purpose the certificate has; no certificate policies are asked for (CertificatePath, SignatureValidator.Anchors; SignatureValidationTests) |
| 2432 | 13.5.1.2 | Except for certificates accepted through the private credential store … | done | RFC 5280 path to an anchor of a purpose the certificate has; no certificate policies are asked for (CertificatePath, SignatureValidator.Anchors; SignatureValidationTests) |
| 2434 | 13.5.1.2 | If one is present, then the validator shall ignore … | done | RFC 5280 path to an anchor of a purpose the certificate has; no certificate policies are asked for (CertificatePath, SignatureValidator.Anchors; SignatureValidationTests) |
| 2439 | 13.5.2 | The claim generator shall not use Certificate Revocation Lists … | writer | Claim generator rule; this stage only reads. |
| 2446 | 13.5.2 | If the certificate has an AIA extension, revocation information … | writer | Claim generator rule; this stage only reads. |
| 2625 | 14.5.1 | The last C2PA Manifest superbox in the C2PA Manifest … | done | ActiveManifest is the last manifest (C2paManifestStore) |
| 2627 | 14.5.1 | If no C2PA Manifest Store can be located by … | done | null when none, or more than one in a location (ContentCredentialsLocator; C2paFileTests Finds* tests) |
| 2627 | 14.5.1 | Where an embedding method admits only a single C2PA … | done | null when none, or more than one in a location (ContentCredentialsLocator; C2paFileTests Finds* tests) |
| 2638 | 14.5.2.1 | The C2PA Manifest Store shall be located by the … | done | Standard locations only (ContentCredentialsLocator) |
| 2643 | 14.5.2.1 | If there are multiple C2PA Manifest Stores embedded in … | done | null when none, or more than one in a location (ContentCredentialsLocator; C2paFileTests Finds* tests) |
| 2643 | 14.5.2.1 | In the case where this asset is being added … | done | null when none, or more than one in a location (ContentCredentialsLocator; C2paFileTests Finds* tests) |
| 2645 | 14.5.2.1 | If an asset has both an embedded C2PA Manifest … | done | Embedded store wins; XMP remote URI is only reported when nothing is embedded (Raster.ReadStore) |
| 2647 | 14.5.2.1 | If the embedded C2PA Manifest Store is encrypted, or … | n/a | Encrypted stores: none of the formats read can hold one. |
| 2652 | 14.5.2.1 | If the embedded C2PA Manifest Store is readable but … | done | manifest.inaccessible.malformed (ContentCredentialsParser.Broken; C2paStoreTests.ReportsAStoreItCannotRead) |
| 2657 | 14.5.2.2 | This requires that PDF files support multiple C2PA Manifest … | n/a | PDF, HTML, text, append-only text and WARC are not formats of this package. |
| 2659 | 14.5.2.2 | If there are multiple C2PA Manifest Stores present in … | n/a | PDF, HTML, text, append-only text and WARC are not formats of this package. |
| 2659 | 14.5.2.2 | However, any C2PA Manifest Stores present in early updates … | n/a | PDF, HTML, text, append-only text and WARC are not formats of this package. |
| 2664 | 14.5.2.3 | For HTML-based assets, the C2PA Manifest Store shall be … | n/a | PDF, HTML, text, append-only text and WARC are not formats of this package. |
| 2664 | 14.5.2.3 | If more than one C2PA manifest element is present … | n/a | PDF, HTML, text, append-only text and WARC are not formats of this package. |
| 2669 | 14.5.2.4 | For assets consisting of structured text, the C2PA Manifest … | n/a | PDF, HTML, text, append-only text and WARC are not formats of this package. |
| 2669 | 14.5.2.4 | The validator shall read the file in binary mode … | n/a | PDF, HTML, text, append-only text and WARC are not formats of this package. |
| 2669 | 14.5.2.4 | If the delimiters are not found, only one delimiter … | n/a | PDF, HTML, text, append-only text and WARC are not formats of this package. |
| 2671 | 14.5.2.4 | If a manifest block is found, the validator shall … | n/a | PDF, HTML, text, append-only text and WARC are not formats of this package. |
| 2671 | 14.5.2.4 | The validator shall trim leading and trailing whitespace (U+0020, … | n/a | PDF, HTML, text, append-only text and WARC are not formats of this package. |
| 2671 | 14.5.2.4 | The trimmed reference shall be resolved as follows: | n/a | PDF, HTML, text, append-only text and WARC are not formats of this package. |
| 2675 | 14.5.2.4 | Retrieval of external manifest stores is optional; if the … | n/a | PDF, HTML, text, append-only text and WARC are not formats of this package. |
| 2683 | 14.5.2.5 | For append-only plain-text files and JSONL streams, the C2PA … | n/a | PDF, HTML, text, append-only text and WARC are not formats of this package. |
| 2683 | 14.5.2.5 | The validator shall: | n/a | PDF, HTML, text, append-only text and WARC are not formats of this package. |
| 2687 | 14.5.2.5 | If no such line is found, or if the … | n/a | PDF, HTML, text, append-only text and WARC are not formats of this package. |
| 2702 | 14.5.2.6 | For assets consisting of unstructured text, the C2PA Manifest … | n/a | PDF, HTML, text, append-only text and WARC are not formats of this package. |
| 2702 | 14.5.2.6 | If no valid `C2PATextManifestWrapper` is found, or more than … | n/a | PDF, HTML, text, append-only text and WARC are not formats of this package. |
| 2707 | 14.5.2.7 | For assets consisting of TIFF based format, the C2PA … | done | TIFF: first or last main IFD; both is none (ContentCredentialsLocator.Tiff; C2paFileTests.FindsTheStoreInATiff) |
| 2712 | 14.5.2.8 | For WARC files, the C2PA Manifest Store shall be … | n/a | WARC is not a format of this package. |
| 2712 | 14.5.2.8 | The validator shall scan the file for a record … | n/a | WARC is not a format of this package. |
| 2712 | 14.5.2.8 | If more than one such record is present, the … | n/a | WARC is not a format of this package. |
| 2712 | 14.5.2.8 | If exactly one C2PA manifest record is found, the … | n/a | WARC is not a format of this package. |
| 2738 | 14.5.3.1 | If a manifest was documented to exist in a … | done | Remote store is not fetched: manifest.inaccessible (ContentCredentialsParser.Remote; C2paFileTests.ReadsSidecarsAndReportsRemoteStores) |
| 2740 | 14.5.3.1 | If a C2PA Manifest Store is retrieved from a … | n/a | Nothing is retrieved from remote locations. |
| 2742 | 14.5.3.1 | If a C2PA Manifest Store is retrieved from a … | n/a | Nothing is retrieved from remote locations. |
| 2751 | 14.5.3.2 | References to specific C2PA Manifests within the C2PA Manifest … | n/a | Nothing is retrieved from remote locations. |
| 2759 | 14.5.4 | When a compressed manifest is encountered, a validator shall … | done | Compressed manifests are opened; manifest.compressed.invalid (ContentCredentialsParser.ReadCompressed; C2paStoreTests.ReadsCompressedManifests) |
| 2759 | 14.5.4 | If the data contained in the `brob` box of … | done | Compressed manifests are opened; manifest.compressed.invalid (ContentCredentialsParser.ReadCompressed; C2paStoreTests.ReadsCompressedManifests) |
| 2766 | 14.5.5 | If the C2PA Manifest Store was located then the … | done | ContentBinding.Check against the active manifest, or the parentOf chain's for an update (ContentValidator.BoundManifest); ContentValidationTests.AChangedPixelByteFailsTheContentOnly |
| 2766 | 14.5.5 | Accordingly, the validator shall treat this as a non-matching … | done | ContentBinding.Check against the active manifest, or the parentOf chain's for an update (ContentValidator.BoundManifest); ContentValidationTests.AChangedPixelByteFailsTheContentOnly |
| 2774 | 14.6.1 | There shall only be one such box in the … | done | claim.multiple (ContentCredentialsParser.ReadManifest; C2paStoreTests.ReportsClaimAndSignatureFailures) |
| 2774 | 14.6.1 | If more than one is located, the C2PA Manifest … | done | claim.multiple (ContentCredentialsParser.ReadManifest; C2paStoreTests.ReportsClaimAndSignatureFailures) |
| 2779 | 14.6.2 | If the content of the claim is not well-formed … | done | claim.cbor.invalid, claim.malformed (ContentCredentialsParser.ReadClaim; C2paStoreTests.SaysWhatAClaimLacks, SaysThatAGeneratorHasNoName, TakesAnEmptyListAsPresent) |
| 2784 | 14.6.2 | If any are absent, then the claim shall be … | done | claim.cbor.invalid, claim.malformed (ContentCredentialsParser.ReadClaim; C2paStoreTests.SaysWhatAClaimLacks, SaysThatAGeneratorHasNoName, TakesAnEmptyListAsPresent) |
| 2795 | 14.6.2 | If the `claim_generator_info` field does not contain a `name` … | done | claim.cbor.invalid, claim.malformed (ContentCredentialsParser.ReadClaim; C2paStoreTests.SaysWhatAClaimLacks, SaysThatAGeneratorHasNoName, TakesAnEmptyListAsPresent) |
| 2797 | 14.6.2 | If there is an `icon` field in the `generator-info-map` … | done | ManifestValidator.Validate; ContentValidationTests.TheClaimGeneratorsIconIsAReference |
| 2802 | 14.7 | The validator shall retrieve the URI reference for the … | done | claimSignature.missing (SignatureValidator; SignatureValidationTests) |
| 2802 | 14.7 | If the `signature` field is not present, or the … | done | claimSignature.missing (SignatureValidator; SignatureValidationTests) |
| 2804 | 14.7 | For all types of C2PA Manifests, the validation of … | done | signingCredential.invalid, algorithm.unsupported (SignatureValidator; SignatureValidationTests) |
| 2806 | 14.7 | If the credential is not acceptable per the requirements … | done | signingCredential.invalid, algorithm.unsupported (SignatureValidator; SignatureValidationTests) |
| 2806 | 14.7 | If the signature algorithm is not on the allowed … | done | signingCredential.invalid, algorithm.unsupported (SignatureValidator; SignatureValidationTests) |
| 2808 | 14.7 | Before a chain of trust to a trust anchor … | done | Time stamp first, then the path, with the anchors' dates (SignatureValidator; SignatureValidationTests) |
| 2808 | 14.7 | If a "notBefore" date/time is present in a trust … | done | Time stamp first, then the path, with the anchors' dates (SignatureValidator; SignatureValidationTests) |
| 2808 | 14.7 | If a "notAfter" date/time is present, that configuration shall … | done | Time stamp first, then the path, with the anchors' dates (SignatureValidator; SignatureValidationTests) |
| 2810 | 14.7 | If a chain of trust cannot be verified, the … | done | signingCredential.trusted or untrusted, claimSignature.validated or mismatch (SignatureValidator; SignatureValidationTests) |
| 2812 | 14.7 | If the claim has not yet been rejected, validation … | done | signingCredential.trusted or untrusted, claimSignature.validated or mismatch (SignatureValidator; SignatureValidationTests) |
| 2812 | 14.7 | If validation of the signature fails, then the claim … | done | signingCredential.trusted or untrusted, claimSignature.validated or mismatch (SignatureValidator; SignatureValidationTests) |
| 2812 | 14.7 | Otherwise, the claim signature shall be assigned a success … | done | signingCredential.trusted or untrusted, claimSignature.validated or mismatch (SignatureValidator; SignatureValidationTests) |
| 2825 | 14.8.1.1 | If the header contains more than one `tstToken`, the … | done | timeStamp.malformed for more than one token; sigTst as TimeStampResp with status 0 or 1, sigTst2 as token (SignatureValidator.TimeStamp, TimeStampToken; SignatureValidationTests) |
| 2827 | 14.8.1.1 | A validator that supports `sigTst` shall perform the following … | done | timeStamp.malformed for more than one token; sigTst as TimeStampResp with status 0 or 1, sigTst2 as token (SignatureValidator.TimeStamp, TimeStampToken; SignatureValidationTests) |
| 2829 | 14.8.1.1 | Retrieve the `val` property from the `tstToken`, which shall … | done | timeStamp.malformed for more than one token; sigTst as TimeStampResp with status 0 or 1, sigTst2 as token (SignatureValidator.TimeStamp, TimeStampToken; SignatureValidationTests) |
| 2833 | 14.8.1.1 | If it contains any value other than `0` (`granted`) … | done | timeStamp.malformed for more than one token; sigTst as TimeStampResp with status 0 or 1, sigTst2 as token (SignatureValidator.TimeStamp, TimeStampToken; SignatureValidationTests) |
| 2841 | 14.8.1.1 | A validator for `sigTst2` shall retrieve the `val` property … | done | timeStamp.malformed for more than one token; sigTst as TimeStampResp with status 0 or 1, sigTst2 as token (SignatureValidator.TimeStamp, TimeStampToken; SignatureValidationTests) |
| 2846 | 14.8.1.2 | If a validator has already located a TimeStampToken in … | done | Header first, then every time stamp assertion for the manifest (SignatureValidator.TimeStamp; SignatureValidationTests) |
| 2846 | 14.8.1.2 | When no such header exists or the TimeStampToken located … | done | Header first, then every time stamp assertion for the manifest (SignatureValidator.TimeStamp; SignatureValidationTests) |
| 2848 | 14.8.1.2 | If a validator had previously located any time stamp … | done | Header first, then every time stamp assertion for the manifest (SignatureValidator.TimeStamp; SignatureValidationTests) |
| 2848 | 14.8.1.2 | If it is, the validator shall use the TimeStampToken … | done | Header first, then every time stamp assertion for the manifest (SignatureValidator.TimeStamp; SignatureValidationTests) |
| 2848 | 14.8.1.2 | If more than one TimeStampToken for that identifier is … | done | Header first, then every time stamp assertion for the manifest (SignatureValidator.TimeStamp; SignatureValidationTests) |
| 2853 | 14.8.2 | All validators shall continue the process as follows: | done | In the clause's order (SignatureValidator.CheckTimeStamp; SignatureValidationTests). The TSA may also sign with RSA PKCS #1 v1.5 and SHA-2 |
| 2855 | 14.8.2 | If the signature algorithm in the `timeStampToken` is not … | done | In the clause's order (SignatureValidator.CheckTimeStamp; SignatureValidationTests). The TSA may also sign with RSA PKCS #1 v1.5 and SHA-2 |
| 2857 | 14.8.2 | If the signature is not valid, then the validator … | done | In the clause's order (SignatureValidator.CheckTimeStamp; SignatureValidationTests). The TSA may also sign with RSA PKCS #1 v1.5 and SHA-2 |
| 2859 | 14.8.2 | If the `timeStampToken` does not contain a `messageImprint` field, … | done | In the clause's order (SignatureValidator.CheckTimeStamp; SignatureValidationTests). The TSA may also sign with RSA PKCS #1 v1.5 and SHA-2 |
| 2861 | 14.8.2 | If the message imprint hash algorithm is not on … | done | In the clause's order (SignatureValidator.CheckTimeStamp; SignatureValidationTests). The TSA may also sign with RSA PKCS #1 v1.5 and SHA-2 |
| 2863 | 14.8.2 | If the values do not match, the validator shall … | done | In the clause's order (SignatureValidator.CheckTimeStamp; SignatureValidationTests). The TSA may also sign with RSA PKCS #1 v1.5 and SHA-2 |
| 2865 | 14.8.2 | If the certificate cannot be located or a trust … | done | In the clause's order (SignatureValidator.CheckTimeStamp; SignatureValidationTests). The TSA may also sign with RSA PKCS #1 v1.5 and SHA-2 |
| 2867 | 14.8.2 | If it does not, the validator shall issue a … | done | In the clause's order (SignatureValidator.CheckTimeStamp; SignatureValidationTests). The TSA may also sign with RSA PKCS #1 v1.5 and SHA-2 |
| 2869 | 14.8.2 | If the time stamp validation does not stop or … | done | In the clause's order (SignatureValidator.CheckTimeStamp; SignatureValidationTests). The TSA may also sign with RSA PKCS #1 v1.5 and SHA-2 |
| 2871 | 14.8.2 | If the validator issued both `timeStamp.trusted` and `timeStamp.validated` success … | done | claimSignature.insideValidity or outsideValidity at the attested time, else now (SignatureValidator; SignatureValidationTests) |
| 2871 | 14.8.2 | If this validation is successful, then the validator shall … | done | claimSignature.insideValidity or outsideValidity at the attested time, else now (SignatureValidator; SignatureValidationTests) |
| 2871 | 14.8.2 | If it is not successful, then the validator shall … | done | claimSignature.insideValidity or outsideValidity at the attested time, else now (SignatureValidator; SignatureValidationTests) |
| 2882 | 14.8.2 | At time of validation, when a time stamp is … | done | claimSignature.insideValidity or outsideValidity at the attested time, else now (SignatureValidator; SignatureValidationTests) |
| 2887 | 14.8.2 | If it is, the validator shall return a success … | done | claimSignature.insideValidity or outsideValidity at the attested time, else now (SignatureValidator; SignatureValidationTests) |
| 2887 | 14.8.2 | If it is not, the C2PA Manifest shall be … | done | claimSignature.insideValidity or outsideValidity at the attested time, else now (SignatureValidator; SignatureValidationTests) |
| 2892 | 14.8.3 | If the validator does the validation of this value, … | done | iat: timeOfSigning.insideValidity or outsideValidity (SignatureValidator; SignatureValidationTests) |
| 2901 | 14.9 | If the validator determines that a CA certificate was … | done | Revoked authority: signingCredential.untrusted (SignatureValidator.CheckRevocation; SignatureValidationTests) |
| 2903 | 14.9 | For the signer’s certificate, the validator shall use the … | done | No OCSP URL: nothing to check. Stapled rVals and certificate status assertions are all tried (SignatureValidator; SignatureValidationTests) |
| 2905 | 14.9 | If a certificate does not support revocation status, or … | done | No OCSP URL: nothing to check. Stapled rVals and certificate status assertions are all tried (SignatureValidator; SignatureValidationTests) |
| 2907 | 14.9 | If the claim generator "stapled" OCSP responses in the … | done | No OCSP URL: nothing to check. Stapled rVals and certificate status assertions are all tried (SignatureValidator; SignatureValidationTests) |
| 2909 | 14.9 | If subsequent claim generators added certificate status assertions in … | done | No OCSP URL: nothing to check. Stapled rVals and certificate status assertions are all tried (SignatureValidator; SignatureValidationTests) |
| 2909 | 14.9 | If more than one OCSP response for the certificate … | done | No OCSP URL: nothing to check. Stapled rVals and certificate status assertions are all tried (SignatureValidator; SignatureValidationTests) |
| 2917 | 14.9.1 | A validator shall decode OCSP responses per the requirements … | done | RFC 6960 3.2 requirements 1 to 4 and 4.2.2.2 (OcspResponse.About; SignatureValidationTests) |
| 2940 | 14.9.1 | If the above conditions are met for any OCSP … | done | Stored good with a trusted time stamp: notRevoked; revoked: ocsp.revoked, also without a time stamp (SignatureValidator.Stored; SignatureValidationTests) |
| 2942 | 14.9.1 | Otherwise, if an OCSP response in the C2PA Manifest … | done | Stored good with a trusted time stamp: notRevoked; revoked: ocsp.revoked, also without a time stamp (SignatureValidator.Stored; SignatureValidationTests) |
| 2952 | 14.9.2 | If the validator chooses not to perform an online … | done | Online only with Http set and a trusted chain, else ocsp.skipped; no answer: ocsp.inaccessible (SignatureValidator, OcspClient; SignatureValidationTests) |
| 2954 | 14.9.2 | If the validator attempts to query the OCSP responder … | done | Online only with Http set and a trusted chain, else ocsp.skipped; no answer: ocsp.inaccessible (SignatureValidator, OcspClient; SignatureValidationTests) |
| 2956 | 14.9.2 | If a response is received and accepted per the … | done | SignatureValidator.CheckOnline (SignatureValidationTests). Deviations: an answer newer than an attested time speaks for it too; a good answer out of date is ocsp.inaccessible |
| 2970 | 14.9.2 | If the `certStatus` field of the response is `revoked` … | done | SignatureValidator.CheckOnline (SignatureValidationTests). Deviations: an answer newer than an attested time speaks for it too; a good answer out of date is ocsp.inaccessible |
| 2977 | 14.9.2 | If the above conditions are met, the certificate shall … | done | SignatureValidator.CheckOnline (SignatureValidationTests). Deviations: an answer newer than an attested time speaks for it too; a good answer out of date is ocsp.inaccessible |
| 2981 | 14.9.2 | If the `certStatus` field of the response is `unknown`, … | done | SignatureValidator.CheckOnline (SignatureValidationTests). Deviations: an answer newer than an attested time speaks for it too; a good answer out of date is ocsp.inaccessible |
| 2983 | 14.9.2 | Else, the certificate shall be considered revoked and the … | done | SignatureValidator.CheckOnline (SignatureValidationTests). Deviations: an answer newer than an attested time speaks for it too; a good answer out of date is ocsp.inaccessible |
| 2995 | 14.10.1.1 | A validator shall check for required and not-permitted assertions. … | done | ManifestValidator.Validate, by manifest kind |
| 3002 | 14.10.1.2 | If no such assertion is present, the manifest shall … | done | ManifestValidator.CheckStandardManifest; ContentValidationTests.AStandardManifestNeedsOneHardBindingAndActions |
| 3002 | 14.10.1.2 | If there is more than one such assertion, the … | done | ManifestValidator.CheckStandardManifest; ContentValidationTests.AStandardManifestNeedsOneHardBindingAndActions |
| 3004 | 14.10.1.2 | If there is more than one, the manifest shall … | done | ManifestValidator.CheckStandardManifest; ContentValidationTests.AStandardManifestNeedsOneHardBindingAndActions |
| 3006 | 14.10.1.2 | If there is none, the manifest shall be rejected … | done | ManifestValidator.CheckStandardManifest; ContentValidationTests.AStandardManifestNeedsOneHardBindingAndActions |
| 3008 | 14.10.1.2 | If none is present, or if more than one … | done | ManifestValidator.CheckStandardManifest; ContentValidationTests.AStandardManifestNeedsOneHardBindingAndActions |
| 3016 | 14.10.1.3 | If there is not (i.e., either it is missing, … | done | ManifestValidator.CheckUpdateManifest; ContentValidationTests.AnUpdateManifestRestsOnItsParentsBinding |
| 3018 | 14.10.1.3 | If there are, the manifest shall be rejected with … | done | ManifestValidator.CheckUpdateManifest; ContentValidationTests.AnUpdateManifestRestsOnItsParentsBinding |
| 3020 | 14.10.1.3 | If there are, the manifest shall be rejected with … | done | ManifestValidator.CheckUpdateManifest; ContentValidationTests.AnUpdateManifestRestsOnItsParentsBinding |
| 3022 | 14.10.1.3 | If it is not, the manifest shall be rejected … | done | ManifestValidator.CheckUpdateManifest; ContentValidationTests.AnUpdateManifestRestsOnItsParentsBinding |
| 3028 | 14.10.2 | A validator, when processing a claim, shall gather the … | done | ContentValidator.Collect; assertion.selfRedacted in ManifestValidator.CheckRedactions |
| 3028 | 14.10.2 | A claim’s `redacted_assertions` field shall never include a JUMBF … | done | ContentValidator.Collect; assertion.selfRedacted in ManifestValidator.CheckRedactions |
| 3040 | 14.10.3 | A validator shall accept either representation as a validly … | done | A redacted assertion may be gone or zeroed (ContentValidator) |
| 3048 | 14.10.4.1 | For each assertion, the validator shall first determine if … | done | ManifestValidator.CheckReferences; ContentValidationTests.TheClaimsReferencesMustMatchTheStore |
| 3053 | 14.10.4.1 | If it is in the list of redacted assertions, … | done | ManifestValidator.CheckReferences; ContentValidationTests.TheClaimsReferencesMustMatchTheStore |
| 3055 | 14.10.4.1 | If the URI does not refer to a location … | done | ManifestValidator.CheckReferences; ContentValidationTests.TheClaimsReferencesMustMatchTheStore |
| 3055 | 14.10.4.1 | If the URI cannot be resolved and the data … | done | ManifestValidator.CheckReferences; ContentValidationTests.TheClaimsReferencesMustMatchTheStore |
| 3057 | 14.10.4.1 | If they do not match, the claim shall be … | done | ManifestValidator.CheckReferences; ContentValidationTests.TheClaimsReferencesMustMatchTheStore |
| 3057 | 14.10.4.1 | Otherwise, a success code of `assertion.hashedURI.match` shall be recorded. … | done | ManifestValidator.CheckReferences; ContentValidationTests.TheClaimsReferencesMustMatchTheStore |
| 3059 | 14.10.4.1 | If the content of a standard assertion is not … | done | assertion.cbor.invalid, assertion.json.invalid (ContentCredentialsParser) |
| 3067 | 14.10.4.1 | If an assertion that is present in the assertion … | done | ManifestValidator.CheckReferences and CheckRedactions; ContentValidationTests |
| 3069 | 14.10.4.1 | For each URI in the claim’s `redacted_assertions` array, if … | done | ManifestValidator.CheckReferences and CheckRedactions; ContentValidationTests |
| 3071 | 14.10.4.1 | For those assertions that support assertion metadata (via a … | done | Only processStart and processEnd of metadata are checked (ManifestValidator.CheckAssertion) |
| 3071 | 14.10.4.1 | If not, the claim shall be rejected with a … | done | Only processStart and processEnd of metadata are checked (ManifestValidator.CheckAssertion) |
| 3079 | 14.10.4.2 | For each assertion, the validator shall check the assertion’s … | done | ManifestValidator.CheckAssertion, by label |
| 3101 | 14.10.4.2 | If the value of any field of a standard … | done | ManifestValidator.CheckHashedUris; ContentValidationTests |
| 3108 | 14.10.4.2.1 | If any of those fields are missing, the claim … | done | ManifestValidator.CheckCloudData; ContentValidationTests.AssertionsThatBreakARuleAreReported |
| 3110 | 14.10.4.2.1 | If the `label` field of the external assertion is … | done | ManifestValidator.CheckCloudData; ContentValidationTests.AssertionsThatBreakARuleAreReported |
| 3127 | 14.10.4.2.1 | If the manifest is an update manifest and the … | done | ManifestValidator.CheckCloudData; ContentValidationTests.AssertionsThatBreakARuleAreReported |
| 3129 | 14.10.4.2.1 | If the `label` field of the external assertion is … | done | ManifestValidator.CheckCloudData; ContentValidationTests.AssertionsThatBreakARuleAreReported |
| 3144 | 14.10.4.2.1 | The `location` field shall be validated according to Section … | done | ManifestValidator.CheckCloudData; ContentValidationTests.AssertionsThatBreakARuleAreReported |
| 3146 | 14.10.4.2.1 | If the data for the external assertion is retrieved … | n/a | Cloud data is never retrieved. |
| 3146 | 14.10.4.2.1 | If it does not, the claim shall be rejected … | n/a | Cloud data is never retrieved. |
| 3154 | 14.10.4.2.2 | If it is missing, the claim shall be rejected … | done | ManifestValidator.CheckExternalReference; ContentValidationTests |
| 3156 | 14.10.4.2.2 | If the `location` field contains one of `alg` or … | done | ManifestValidator.CheckExternalReference; ContentValidationTests |
| 3158 | 14.10.4.2.2 | If the `location` field contains both `alg` and `hash` … | n/a | External data is never retrieved. |
| 3158 | 14.10.4.2.2 | If they do not match, the validator shall report … | n/a | External data is never retrieved. |
| 3160 | 14.10.4.2.2 | If the `label` field is present and its value … | done | ManifestValidator.CheckExternalReference; ContentValidationTests |
| 3191 | 14.10.4.2.2 | If the `label` field is present and the data … | n/a | External data is never retrieved. |
| 3191 | 14.10.4.2.2 | If it does not, the validator shall report a … | n/a | External data is never retrieved. |
| 3199 | 14.10.4.2.3 | If it does not, the claim shall be rejected … | done | ManifestValidator: linked resources; every entry is reported as skipped with its resourceUrl; ContentValidationTests.LinkedResourcesAreReportedAsSkipped |
| 3201 | 14.10.4.2.3 | If the `resources` field is missing or matches neither … | done | ManifestValidator: linked resources; every entry is reported as skipped with its resourceUrl; ContentValidationTests.LinkedResourcesAreReportedAsSkipped |
| 3203 | 14.10.4.2.3 | Every success, informational, or failure code reported under this … | done | ManifestValidator: linked resources; every entry is reported as skipped with its resourceUrl; ContentValidationTests.LinkedResourcesAreReportedAsSkipped |
| 3205 | 14.10.4.2.3 | For each well-formed entry in the `externalResources` or `relativeResources` … | done | ManifestValidator: linked resources; every entry is reported as skipped with its resourceUrl; ContentValidationTests.LinkedResourcesAreReportedAsSkipped |
| 3205 | 14.10.4.2.3 | None of these codes, when reported under this procedure, … | done | ManifestValidator: linked resources; every entry is reported as skipped with its resourceUrl; ContentValidationTests.LinkedResourcesAreReportedAsSkipped |
| 3209 | 14.10.4.2.3 | If any are missing, the claim shall be rejected … | done | ManifestValidator: linked resources; every entry is reported as skipped with its resourceUrl; ContentValidationTests.LinkedResourcesAreReportedAsSkipped |
| 3211 | 14.10.4.2.3 | For each entry in the `externalResources` array whose data … | n/a | Linked resources are never retrieved. |
| 3213 | 14.10.4.2.3 | If the URI cannot be resolved or the data … | n/a | Linked resources are never retrieved. |
| 3215 | 14.10.4.2.3 | If the size-comparison step would return a failure code … | n/a | Linked resources are never retrieved. |
| 3217 | 14.10.4.2.3 | If the content-type-comparison step would return a failure code … | n/a | Linked resources are never retrieved. |
| 3219 | 14.10.4.2.3 | If the hash-comparison step would return a failure code … | n/a | Linked resources are never retrieved. |
| 3221 | 14.10.4.2.3 | Otherwise, the validator shall report a success code of … | n/a | Linked resources are never retrieved. |
| 3227 | 14.10.4.2.3 | If either is missing, the claim shall be rejected … | done | ManifestValidator: linked resources; ContentValidationTests |
| 3229 | 14.10.4.2.3 | The shared `alg` field shall be validated as described … | done | ManifestValidator: linked resources; ContentValidationTests |
| 3229 | 14.10.4.2.3 | If it is not present in either the allowed … | done | ManifestValidator: linked resources; ContentValidationTests |
| 3229 | 14.10.4.2.3 | If it is present in the deprecated list, the … | done | ManifestValidator: linked resources; ContentValidationTests |
| 3231 | 14.10.4.2.3 | Before use, a validator shall percent-decode the value of … | done | ManifestValidator: linked resources; ContentValidationTests |
| 3231 | 14.10.4.2.3 | If this is found, the manifest shall be rejected … | done | ManifestValidator: linked resources; ContentValidationTests |
| 3235 | 14.10.4.2.3 | If the URI cannot be resolved or the data … | n/a | Linked resources are never retrieved. |
| 3237 | 14.10.4.2.3 | If the `size` field is present and the size … | n/a | Linked resources are never retrieved. |
| 3239 | 14.10.4.2.3 | If the `dc:format` field is present and the media … | n/a | Linked resources are never retrieved. |
| 3241 | 14.10.4.2.3 | Otherwise, the hash of the retrieved data shall be … | n/a | Linked resources are never retrieved. |
| 3241 | 14.10.4.2.3 | If the resultant hash does not match the value … | n/a | Linked resources are never retrieved. |
| 3243 | 14.10.4.2.3 | Otherwise, the validator shall report a success code of … | n/a | Linked resources are never retrieved. |
| 3253 | 14.10.4.2.4 | Validators shall apply the syntax and internal-consistency checks below … | done | ManifestValidator.CheckActions; no time source is consulted; ContentValidationTests |
| 3255 | 14.10.4.2.4 | If not, the claim shall be rejected with a … | done | ManifestValidator.CheckActions; no time source is consulted; ContentValidationTests |
| 3259 | 14.10.4.2.4 | If the assertion’s label is `c2pa.actions.v2` and `when` is … | done | ManifestValidator.CheckActions; no time source is consulted; ContentValidationTests |
| 3261 | 14.10.4.2.4 | If not, the claim shall be rejected with a … | done | ManifestValidator.CheckActions; no time source is consulted; ContentValidationTests |
| 3263 | 14.10.4.2.4 | If the `action` field is either `c2pa.created` or `c2pa.opened`, … | done | ManifestValidator.CheckActions; no time source is consulted; ContentValidationTests |
| 3272 | 14.10.4.2.4 | If the action has no `parameters` field, or that … | done | ManifestValidator.CheckActions; no time source is consulted; ContentValidationTests |
| 3274 | 14.10.4.2.4 | If the action’s `parameters` field contains no `ingredients` field … | done | ManifestValidator.CheckActions; no time source is consulted; ContentValidationTests |
| 3276 | 14.10.4.2.4 | If the value of the `ingredients` field is not … | done | ManifestValidator.CheckActions; no time source is consulted; ContentValidationTests |
| 3280 | 14.10.4.2.4 | If not, then the claim shall be rejected with … | done | ManifestValidator.CheckActions; no time source is consulted; ContentValidationTests |
| 3282 | 14.10.4.2.4 | If not, then the claim shall be rejected with … | done | ManifestValidator.CheckActions; no time source is consulted; ContentValidationTests |
| 3284 | 14.10.4.2.4 | If not, then an informational code of `assertion.action.ingredientLocationMismatch` shall … | done | ManifestValidator.CheckActions; no time source is consulted; ContentValidationTests |
| 3286 | 14.10.4.2.4 | If not, then the claim shall be rejected with … | done | ManifestValidator.CheckActions; no time source is consulted; ContentValidationTests |
| 3288 | 14.10.4.2.4 | If not, then the claim shall be rejected with … | done | ManifestValidator.CheckActions; no time source is consulted; ContentValidationTests |
| 3294 | 14.10.4.2.4 | If not, then the claim shall be rejected with … | done | ManifestValidator.CheckActions; no time source is consulted; ContentValidationTests |
| 3299 | 14.10.4.2.4 | If the JUMBF URI is not present, or cannot … | done | ManifestValidator.CheckActions; no time source is consulted; ContentValidationTests |
| 3304 | 14.10.4.2.4 | If there is an `icon` field in the `generator-info-map`, … | done | Icons are hashed URIs like any other (ManifestValidator.CheckHashedUris) |
| 3309 | 14.10.4.2.4 | If the value of `relatedAssertions` is not an array … | done | ManifestValidator.CheckRelated and CheckActions; ContentValidationTests |
| 3317 | 14.10.4.2.4 | If the referenced assertion cannot be resolved, or does … | done | ManifestValidator.CheckRelated and CheckActions; ContentValidationTests |
| 3319 | 14.10.4.2.4 | If the referenced assertion is of type `c2pa.ingredient`, `c2pa.ingredient.v2`, … | done | ManifestValidator.CheckRelated and CheckActions; ContentValidationTests |
| 3321 | 14.10.4.2.4 | If the referenced assertion has been redacted (it can … | done | ManifestValidator.CheckRelated and CheckActions; ContentValidationTests |
| 3327 | 14.10.4.2.4 | If there is not, the claim shall be rejected … | done | ManifestValidator.CheckRelated and CheckActions; ContentValidationTests |
| 3332 | 14.10.4.2.4 | If there is an `icon` field in the `action-template-map-v2`, … | done | Icons are hashed URIs like any other (ManifestValidator.CheckHashedUris) |
| 3347 | 14.10.4.2.6 | If the assertion’s label is `c2pa.session-keys`, the validator shall … | n/a | Session keys serve live video (clause 15), which is not read. |
| 3352 | 14.10.4.2.7 | If the assertion’s label is `c2pa.time-stamp`, the validator shall … | done | assertion.timestamp.malformed (SignatureValidator) |
| 3352 | 14.10.4.2.7 | If this is not the case, the claim shall … | done | assertion.timestamp.malformed (SignatureValidator) |
| 3359 | 14.10.4.2.8 | If the assertion’s label is `c2pa.alternative-content-representation`, a validator shall … | done | ManifestValidator.CheckAlternativeContent; ContentValidationTests |
| 3361 | 14.10.4.2.8 | If the `type` field is `exif.originalPreservationImage`, the validator shall … | done | ManifestValidator.CheckAlternativeContent; ContentValidationTests |
| 3366 | 14.10.4.2.8 | If more than one is found, the active manifest … | done | ManifestValidator.CheckAlternativeContent; ContentValidationTests |
| 3368 | 14.10.4.2.8 | If both fields are present, or neither is present, … | done | ManifestValidator.CheckAlternativeContent; ContentValidationTests |
| 3372 | 14.10.4.2.8 | If the active manifest does not include a `c2pa.hash.multi-asset` … | done | ManifestValidator.CheckAlternativeContent; ContentValidationTests |
| 3374 | 14.10.4.2.8 | The `multiAssetPartIndex` field shall be a valid zero-based index … | done | ManifestValidator.CheckAlternativeContent; ContentValidationTests |
| 3374 | 14.10.4.2.8 | If the index is out of bounds (i.e., greater … | done | ManifestValidator.CheckAlternativeContent; ContentValidationTests |
| 3381 | 14.10.4.2.8 | The `embeddedOriginalPreservationImage` field shall be a hashed-uri-map structure, and … | done | ManifestValidator.CheckAlternativeContent; ContentValidationTests |
| 3381 | 14.10.4.2.8 | If this hash field is missing, the assertion shall … | done | ManifestValidator.CheckAlternativeContent; ContentValidationTests |
| 3383 | 14.10.4.2.8 | If the computed hash does not match the hash … | done | ManifestValidator.CheckAlternativeContent; ContentValidationTests |
| 3386 | 14.10.4.2.8 | If no failure codes are encountered during the validation … | done | ManifestValidator.CheckAlternativeContent; ContentValidationTests |
| 3394 | 14.10.4.3 | For all `hashed_uri` and `hashed_ext_uri` fields in standard assertions, … | done | ManifestValidator.CheckHashedUris and CheckHashedUri; ContentValidationTests |
| 3394 | 14.10.4.3 | For a `hashed_ext_uri` whose resource the validator chooses to … | done | ManifestValidator.CheckHashedUris and CheckHashedUri; ContentValidationTests |
| 3394 | 14.10.4.3 | For a `hashed_uri`, the validator shall perform the steps … | done | ManifestValidator.CheckHashedUris and CheckHashedUri; ContentValidationTests |
| 3396 | 14.10.4.3 | If the field is not present or the destination … | done | ManifestValidator.CheckHashedUris and CheckHashedUri; ContentValidationTests |
| 3398 | 14.10.4.3 | If it is not, the claim shall be rejected … | done | ManifestValidator.CheckHashedUris and CheckHashedUri; ContentValidationTests |
| 3398 | 14.10.4.3 | If they do not match, the claim shall be … | done | ManifestValidator.CheckHashedUris and CheckHashedUri; ContentValidationTests |
| 3406 | 14.10.5.1 | A validator shall first successfully validate a claim before … | n/a | External data is never retrieved. |
| 3406 | 14.10.5.1 | A validator shall not attempt to retrieve external data … | n/a | External data is never retrieved. |
| 3406 | 14.10.5.1 | As the retrieval of external data is optional, the … | n/a | External data is never retrieved. |
| 3408 | 14.10.5.1 | If a validator chooses to retrieve any of the … | n/a | External data is never retrieved. |
| 3408 | 14.10.5.1 | If successful, retrieved externally hosted assertions (identified by a … | n/a | External data is never retrieved. |
| 3413 | 14.10.5.2 | The following procedure shall be used to validate the … | n/a | External data is never retrieved. |
| 3415 | 14.10.5.2 | If the `url` field is not present, the validator … | n/a | External data is never retrieved. |
| 3417 | 14.10.5.2 | If the length of the retrieved representation is not … | n/a | External data is never retrieved. |
| 3419 | 14.10.5.2 | If they do not match, the validator shall return … | n/a | External data is never retrieved. |
| 3423 | 14.10.5.2 | For a cloud data assertion, if the `dc:format` field … | n/a | External data is never retrieved. |
| 3423 | 14.10.5.2 | The `content_type` field in the cloud data assertion, if … | n/a | External data is never retrieved. |
| 3430 | 14.10.5.2 | If the `hash` field is not present or they … | n/a | External data is never retrieved. |
| 3432 | 14.10.5.2 | Otherwise, the validator shall record a success code of … | n/a | External data is never retrieved. |
| 3489 | 14.10.5.3.5 | Declared size comparison, media type validation, and hash computation … | n/a | Nothing is retrieved. |
| 3522 | 14.11.1 | A validator shall perform the validation steps for the … | done | ContentVerifier.Verify and CheckContent |
| 3522 | 14.11.1 | If any of the steps conclude the active manifest … | done | ContentVerifier.Verify and CheckContent |
| 3532 | 14.11.2.1 | When processing a standard manifest, a validator shall validate … | done | ContentValidator.Collect walks every ingredient; an update manifest's parent among them |
| 3537 | 14.11.2.2 | For update manifests, the `parentOf` ingredient of the update … | done | ContentValidator.Collect walks every ingredient; an update manifest's parent among them |
| 3545 | 14.11.2.3 | Any time stamp manifests found in an ingredient shall … | done | Time stamp manifests are boxes of a type that is skipped. |
| 3565 | 14.11.3.2 | If the `relationship` field is not present in an … | done | ManifestValidator.CheckIngredient and CheckRelated; ContentValidationTests.AssertionsThatBreakARuleAreReported |
| 3567 | 14.11.3.2 | The value of the `relationship` field shall be one … | done | ManifestValidator.CheckIngredient and CheckRelated; ContentValidationTests.AssertionsThatBreakARuleAreReported |
| 3567 | 14.11.3.2 | If the value of the `relationship` field is not … | done | ManifestValidator.CheckIngredient and CheckRelated; ContentValidationTests.AssertionsThatBreakARuleAreReported |
| 3569 | 14.11.3.2 | If both an `activeManifest` and a `digitalSourceType` field are … | done | ManifestValidator.CheckIngredient and CheckRelated; ContentValidationTests.AssertionsThatBreakARuleAreReported |
| 3573 | 14.11.3.2 | If the value of `relatedAssertions` is not an array … | done | ManifestValidator.CheckIngredient and CheckRelated; ContentValidationTests.AssertionsThatBreakARuleAreReported |
| 3581 | 14.11.3.2 | If the referenced assertion cannot be resolved, or does … | done | ManifestValidator.CheckIngredient and CheckRelated; ContentValidationTests.AssertionsThatBreakARuleAreReported |
| 3583 | 14.11.3.2 | If the referenced assertion is of type `c2pa.ingredient`, `c2pa.ingredient.v2`, … | done | ManifestValidator.CheckIngredient and CheckRelated; ContentValidationTests.AssertionsThatBreakARuleAreReported |
| 3585 | 14.11.3.2 | If the referenced assertion’s label, disregarding any multiple-instance suffix, … | done | ManifestValidator.CheckIngredient and CheckRelated; ContentValidationTests.AssertionsThatBreakARuleAreReported |
| 3587 | 14.11.3.2 | If the referenced assertion has been redacted (it can … | done | ManifestValidator.CheckIngredient and CheckRelated; ContentValidationTests.AssertionsThatBreakARuleAreReported |
| 3594 | 14.11.3.3 | The validator shall recursively validate all ingredient manifests in … | done | ContentValidator.Collect and CheckIngredient; ContentValidationTests.AnIngredientsManifestIsValidatedToo |
| 3594 | 14.11.3.3 | A validator need not implement the algorithm exactly as … | done | ContentValidator.Collect and CheckIngredient; ContentValidationTests.AnIngredientsManifestIsValidatedToo |
| 3645 | 14.11.3.3 | Having compiled a list of all ingredient manifests and … | done | ContentValidator.Collect and CheckIngredient; ContentValidationTests.AnIngredientsManifestIsValidatedToo |
| 3701 | 14.11.3.3.1 | For each URI in the list of redacted assertions … | done | ContentValidator.Collect and CheckIngredient; ContentValidationTests.AnIngredientsManifestIsValidatedToo |
| 3708 | 14.11.3.3.1 | When using the claim signature hash validation method, the … | done | ContentValidator.Collect and CheckIngredient; ContentValidationTests.AnIngredientsManifestIsValidatedToo |
| 3741 | 14.12 | The asset’s content shall be validated using the hard … | done | ContentVerifier.CheckContent, ContentValidator.BoundManifest; claim.hardBindings.missing; ContentValidationTests |
| 3741 | 14.12 | If the active manifest is an update manifest, the … | done | ContentVerifier.CheckContent, ContentValidator.BoundManifest; claim.hardBindings.missing; ContentValidationTests |
| 3741 | 14.12 | If no standard manifest is found, or the standard … | done | ContentVerifier.CheckContent, ContentValidator.BoundManifest; claim.hardBindings.missing; ContentValidationTests |
| 3751 | 14.12.1.1 | Once a standard manifest (and its bindings) has been … | done | ByteHashes.Data; ContentValidationTests.AChangedPixelByteFailsTheContentOnly and AnExclusionOfTheStoreMayTakeInNothingElse |
| 3753 | 14.12.1.1 | If the ending byte offset of one exclusion range … | done | ByteHashes.Data; ContentValidationTests.AChangedPixelByteFailsTheContentOnly and AnExclusionOfTheStoreMayTakeInNothingElse |
| 3755 | 14.12.1.1 | If any update manifests were encountered then the `length` … | done | ByteHashes.Data; ContentValidationTests.AChangedPixelByteFailsTheContentOnly and AnExclusionOfTheStoreMayTakeInNothingElse |
| 3757 | 14.12.1.1 | The hash shall be computed over the bytes of … | done | ByteHashes.Data; ContentValidationTests.AChangedPixelByteFailsTheContentOnly and AnExclusionOfTheStoreMayTakeInNothingElse |
| 3757 | 14.12.1.1 | If the end of an exclusion range falls beyond … | done | ByteHashes.Data; ContentValidationTests.AChangedPixelByteFailsTheContentOnly and AnExclusionOfTheStoreMayTakeInNothingElse |
| 3759 | 14.12.1.1 | If the hash algorithm specified in the `alg` field … | done | ByteHashes.Data; ContentValidationTests.AChangedPixelByteFailsTheContentOnly and AnExclusionOfTheStoreMayTakeInNothingElse |
| 3759 | 14.12.1.1 | If the `hash` field is not present, then the … | done | ByteHashes.Data; ContentValidationTests.AChangedPixelByteFailsTheContentOnly and AnExclusionOfTheStoreMayTakeInNothingElse |
| 3761 | 14.12.1.1 | A validator shall ensure that the data contained within … | done | ByteHashes.Data; ContentValidationTests.AChangedPixelByteFailsTheContentOnly and AnExclusionOfTheStoreMayTakeInNothingElse |
| 3761 | 14.12.1.1 | If a validator encounters any data other than what … | done | ByteHashes.Data; ContentValidationTests.AChangedPixelByteFailsTheContentOnly and AnExclusionOfTheStoreMayTakeInNothingElse |
| 3763 | 14.12.1.1 | If a validator encounters exclusion ranges other than for … | done | ByteHashes.Data; ContentValidationTests.AChangedPixelByteFailsTheContentOnly and AnExclusionOfTheStoreMayTakeInNothingElse |
| 3768 | 14.12.1.1 | The validator shall ignore the presence and contents of … | done | ByteHashes.Data; ContentValidationTests.AChangedPixelByteFailsTheContentOnly and AnExclusionOfTheStoreMayTakeInNothingElse |
| 3770 | 14.12.1.1 | If no error conditions were encountered, the validator shall … | done | ByteHashes.Data; ContentValidationTests.AChangedPixelByteFailsTheContentOnly and AnExclusionOfTheStoreMayTakeInNothingElse |
| 3772 | 14.12.1.1 | If the hash computed over all the asset’s data … | done | ByteHashes.Data; ContentValidationTests.AChangedPixelByteFailsTheContentOnly and AnExclusionOfTheStoreMayTakeInNothingElse |
| 3772 | 14.12.1.1 | If one is present, it shall be validated as … | done | ByteHashes.Data; ContentValidationTests.AChangedPixelByteFailsTheContentOnly and AnExclusionOfTheStoreMayTakeInNothingElse |
| 3777 | 14.12.1.2 | Because the segment lengths are inside the exclusion range, … | done | JPEG: an exclusion is exactly the store's segments (ByteHashes.Data, exactLength) |
| 3788 | 14.12.1.3.1 | For assets consisting of unstructured text with an embedded … | n/a | Text, ONNX and SafeTensors files are not read. |
| 3792 | 14.12.1.3.1 | When decoding a wrapper, a validator shall accept a … | n/a | Text, ONNX and SafeTensors files are not read. |
| 3792 | 14.12.1.3.1 | The manifest bytes are extracted using `manifestLength`; trailing bytes … | n/a | Text, ONNX and SafeTensors files are not read. |
| 3835 | 14.12.1.4 | For structured text assets, the data hash shall be … | n/a | Text, ONNX and SafeTensors files are not read. |
| 3835 | 14.12.1.4 | The validator shall follow the general data hash validation … | n/a | Text, ONNX and SafeTensors files are not read. |
| 3843 | 14.12.1.5 | For ONNX files, the data hash shall be computed … | n/a | Text, ONNX and SafeTensors files are not read. |
| 3843 | 14.12.1.5 | The validator shall follow the general data hash validation … | n/a | Text, ONNX and SafeTensors files are not read. |
| 3845 | 14.12.1.5 | A validator shall verify that exactly one `StringStringEntryProto` entry … | n/a | Text, ONNX and SafeTensors files are not read. |
| 3845 | 14.12.1.5 | If more than one such entry is encountered, the … | n/a | Text, ONNX and SafeTensors files are not read. |
| 3847 | 14.12.1.5 | The validator shall verify that the exclusion range corresponds … | n/a | Text, ONNX and SafeTensors files are not read. |
| 3852 | 14.12.1.6 | For SafeTensors files, the data hash shall be computed … | n/a | Text, ONNX and SafeTensors files are not read. |
| 3852 | 14.12.1.6 | The validator shall follow the general data hash validation … | n/a | Text, ONNX and SafeTensors files are not read. |
| 3854 | 14.12.1.6 | A validator shall verify that exactly one `c2pa:manifest` key … | n/a | Text, ONNX and SafeTensors files are not read. |
| 3854 | 14.12.1.6 | If more than one such key is encountered, the … | n/a | Text, ONNX and SafeTensors files are not read. |
| 3856 | 14.12.1.6 | The validator shall verify that the 8-byte header length … | n/a | Text, ONNX and SafeTensors files are not read. |
| 3856 | 14.12.1.6 | If the header length field does not match the … | n/a | Text, ONNX and SafeTensors files are not read. |
| 3861 | 14.12.2 | For any portions of an asset rendered for presentation … | done | ContentBinding.Check and Parts; the whole file is verified at once |
| 3861 | 14.12.2 | If the standard hard binding does not validate, and … | done | ContentBinding.Check and Parts; the whole file is verified at once |
| 3861 | 14.12.2 | If at any time content fails to be validated, … | done | ContentBinding.Check and Parts; the whole file is verified at once |
| 3861 | 14.12.2 | The validator shall continue to report validation has failed, … | done | ContentBinding.Check and Parts; the whole file is verified at once |
| 3863 | 14.12.2 | As the content becomes available, the validator shall validate … | n/a | Verification is of a whole file, not of a stream being played. |
| 3863 | 14.12.2 | In addition, the validator shall validate that the sequence … | n/a | Verification is of a whole file, not of a stream being played. |
| 3863 | 14.12.2 | Unless the player has explicitly signalled the validator that … | n/a | Verification is of a whole file, not of a stream being played. |
| 3865 | 14.12.2 | The desired blocks shall be fetched, validated and the … | n/a | Verification is of a whole file, not of a stream being played. |
| 3867 | 14.12.2 | In this case, the validator shall clearly signal to … | n/a | Verification is of a whole file, not of a stream being played. |
| 3869 | 14.12.2 | The BMFF hash of this manifest content shall be … | n/a | Verification is of a whole file, not of a stream being played. |
| 3871 | 14.12.2 | If the `bmff-hash-map` does not contain an `exclusions` field … | done | BmffHash.Run and Exclude; BmffHashTests |
| 3873 | 14.12.2 | If the BMFF asset is fragmented and the `bmff-hash-map` … | done | BmffHash.Run and Exclude; BmffHashTests |
| 3875 | 14.12.2 | If a validator encounters exclusion ranges other the required … | done | BmffHash.Run and Exclude; BmffHashTests |
| 3877 | 14.12.2 | The validator shall ignore the presence and contents of … | done | BmffHash.Run and Exclude; BmffHashTests |
| 3881 | 14.12.2 | If the ending byte offset of one `subset` range … | done | BmffHash.Run and Exclude; BmffHashTests |
| 3881 | 14.12.2 | Otherwise, the validator shall add the success code `assertion.bmffHash.match` … | done | BmffHash.Run and Exclude; BmffHashTests |
| 3883 | 14.12.2 | If the BMFF hashing process produces a `assertion.bmffHash.mismatch` failure … | done | BmffHash.Run and Exclude; BmffHashTests |
| 3883 | 14.12.2 | If one is present, the `assertion.bmffHash.mismatch` failure code shall … | done | BmffHash.Run and Exclude; BmffHashTests |
| 3888 | 14.12.2.1 | If the `bmff-hash-map.merkle` field is present, the validator shall … | done | BmffHash.Blocks and Proofs; BmffHashTests |
| 3888 | 14.12.2.1 | If the number of elements is not equal to … | done | BmffHash.Blocks and Proofs; BmffHashTests |
| 3888 | 14.12.2.1 | If the `merkle-map.fixedBlockSize` and `merkle-map.variableBlockSizes` fields are present, then … | done | BmffHash.Blocks and Proofs; BmffHashTests |
| 3890 | 14.12.2.1 | If `merkle-map.count` is equal to the number of elements … | done | BmffHash.Blocks and Proofs; BmffHashTests |
| 3892 | 14.12.2.1 | If `merkle-map.count` is larger than the number of elements … | done | BmffHash.Blocks and Proofs; BmffHashTests |
| 3892 | 14.12.2.1 | If the hash calculated from the auxiliary `uuid` C2PA … | done | BmffHash.Blocks and Proofs; BmffHashTests |
| 3894 | 14.12.2.1 | If `merkle-map.count` is smaller than the number of calculated … | done | BmffHash.Blocks and Proofs; BmffHashTests |
| 3900 | 14.12.2.2 | If the `bmff-hash-map.merkle` field is present, the validator shall … | done | BmffHash.Fragments, for one file that holds its fragments; BmffHashTests.FragmentsAreProvedByTheirBoxes |
| 3900 | 14.12.2.2 | If the auxiliary `uuid` C2PA box doesn’t exist as … | done | BmffHash.Fragments, for one file that holds its fragments; BmffHashTests.FragmentsAreProvedByTheirBoxes |
| 3900 | 14.12.2.2 | If the hash calculated from the auxiliary `uuid` C2PA … | done | BmffHash.Fragments, for one file that holds its fragments; BmffHashTests.FragmentsAreProvedByTheirBoxes |
| 3905 | 14.12.3 | Once a standard manifest (and its bindings) has been … | done | ByteHashes.Boxes; ContentValidationTests.ABoxHashListsEveryChunk |
| 3905 | 14.12.3 | If no such field is present, then the manifest … | done | ByteHashes.Boxes; ContentValidationTests.ABoxHashListsEveryChunk |
| 3907 | 14.12.3 | The boxes shall appear in the asset in the … | done | ByteHashes.Boxes; ContentValidationTests.ABoxHashListsEveryChunk |
| 3907 | 14.12.3 | If there are any other boxes present in the … | done | ByteHashes.Boxes; ContentValidationTests.ABoxHashListsEveryChunk |
| 3907 | 14.12.3 | If the boxes appear out of order, then the … | done | ByteHashes.Boxes; ContentValidationTests.ABoxHashListsEveryChunk |
| 3909 | 14.12.3 | The hash algorithm for each `box-hash-map` shall be determined … | done | ByteHashes.Boxes; ContentValidationTests.ABoxHashListsEveryChunk |
| 3909 | 14.12.3 | If the hash algorithm is not specified in any … | done | ByteHashes.Boxes; ContentValidationTests.ABoxHashListsEveryChunk |
| 3911 | 14.12.3 | If the box indicated by `boxIndex` does not exist, … | done | ByteHashes.Boxes; ContentValidationTests.ABoxHashListsEveryChunk |
| 3911 | 14.12.3 | If the ending byte offset of one exclusion range … | done | ByteHashes.Boxes; ContentValidationTests.ABoxHashListsEveryChunk |
| 3913 | 14.12.3 | The validator shall ignore the presence and contents of … | done | ByteHashes.Boxes; ContentValidationTests.ABoxHashListsEveryChunk |
| 3915 | 14.12.3 | The hash shall be computed over the bytes of … | done | ByteHashes.Boxes; ContentValidationTests.ABoxHashListsEveryChunk |
| 3915 | 14.12.3 | If the end of an exclusion range falls beyond … | done | ByteHashes.Boxes; ContentValidationTests.ABoxHashListsEveryChunk |
| 3917 | 14.12.3 | For this reason a validator shall ensure that the … | done | ByteHashes.Boxes; ContentValidationTests.ABoxHashListsEveryChunk |
| 3917 | 14.12.3 | If a validator encounters any data other than those … | done | ByteHashes.Boxes; ContentValidationTests.ABoxHashListsEveryChunk |
| 3917 | 14.12.3 | If a validator encounters exclusion ranges other than that … | done | ByteHashes.Boxes; ContentValidationTests.ABoxHashListsEveryChunk |
| 3919 | 14.12.3 | If the hash value for any box does not … | done | ByteHashes.Boxes; ContentValidationTests.ABoxHashListsEveryChunk |
| 3921 | 14.12.3 | If any `box-hash-map` in the `boxes` array does not … | done | ByteHashes.Boxes; ContentValidationTests.ABoxHashListsEveryChunk |
| 3923 | 14.12.3 | For each box listed in the `names` and `boxes` … | done | ByteHashes.Boxes; ContentValidationTests.ABoxHashListsEveryChunk |
| 3923 | 14.12.3 | If there are multiple entries in a `names` array, … | done | ByteHashes.Boxes; ContentValidationTests.ABoxHashListsEveryChunk |
| 3925 | 14.12.3 | If the `hash` field is not present, or any … | done | ByteHashes.Boxes; ContentValidationTests.ABoxHashListsEveryChunk |
| 3925 | 14.12.3 | If the box hashing process produces a `assertion.boxesHash.mismatch` failure … | done | ByteHashes.Boxes; ContentValidationTests.ABoxHashListsEveryChunk |
| 3925 | 14.12.3 | If one is present, it shall be validated as … | done | ByteHashes.Boxes; ContentValidationTests.ABoxHashListsEveryChunk |
| 3927 | 14.12.3 | Otherwise, the validator shall add the success code `assertion.boxesHash.match` … | done | ByteHashes.Boxes; ContentValidationTests.ABoxHashListsEveryChunk |
| 3932 | 14.12.3.1 | When validating a JPEG 1 asset, a validator shall … | done | AssetBoxes names the store's segments C2PA (ByteHashes.Boxes) |
| 3934 | 14.12.3.1 | If an `APP11` that is not part of the … | done | AssetBoxes names the store's segments C2PA (ByteHashes.Boxes) |
| 3939 | 14.12.3.2 | The box containing the C2PA Manifest Store shall be … | done | AssetBoxes names the store's segments C2PA (ByteHashes.Boxes) |
| 3944 | 14.12.3.3 | When validating a font, a validator shall check that … | n/a | Fonts are not read. |
| 3946 | 14.12.3.3 | If any font tables are present which are not … | n/a | Fonts are not read. |
| 3951 | 14.12.4 | If the standard validation of the hard binding in … | done | ContentBinding.Parts; ContentValidationTests.AMultiAssetHashAllowsAMissingOptionalPart |
| 3951 | 14.12.4 | If more than one multi-asset hash assertion is present, … | done | ContentBinding.Parts; ContentValidationTests.AMultiAssetHashAllowsAMissingOptionalPart |
| 3953 | 14.12.4 | Validation of the multi-asset hash assertion (`c2pa.hash.multi-asset`) shall be … | done | ContentBinding.Parts; ContentValidationTests.AMultiAssetHashAllowsAMissingOptionalPart |
| 3953 | 14.12.4 | If the `parts` field is not present, or it … | done | ContentBinding.Parts; ContentValidationTests.AMultiAssetHashAllowsAMissingOptionalPart |
| 3955 | 14.12.4 | For each part, the validator shall ensure that it … | done | ContentBinding.Parts; ContentValidationTests.AMultiAssetHashAllowsAMissingOptionalPart |
| 3955 | 14.12.4 | If either of these are missing, then the manifest … | done | ContentBinding.Parts; ContentValidationTests.AMultiAssetHashAllowsAMissingOptionalPart |
| 3957 | 14.12.4 | If the locator is a `byte-offset-locator`, then the validator … | done | ContentBinding.Parts; ContentValidationTests.AMultiAssetHashAllowsAMissingOptionalPart |
| 3957 | 14.12.4 | If these conditions are not met, then the manifest … | done | ContentBinding.Parts; ContentValidationTests.AMultiAssetHashAllowsAMissingOptionalPart |
| 3959 | 14.12.4 | If the locator is a `bmffBox`, then the validator … | done | ContentBinding.Parts; ContentValidationTests.AMultiAssetHashAllowsAMissingOptionalPart |
| 3959 | 14.12.4 | If the box is not present, then the manifest … | done | ContentBinding.Parts; ContentValidationTests.AMultiAssetHashAllowsAMissingOptionalPart |
| 3961 | 14.12.4 | Given a valid locator and hash, the validator shall … | done | ContentBinding.Parts; ContentValidationTests.AMultiAssetHashAllowsAMissingOptionalPart |
| 3961 | 14.12.4 | If it is not present, and the `optional` field … | done | ContentBinding.Parts; ContentValidationTests.AMultiAssetHashAllowsAMissingOptionalPart |
| 3961 | 14.12.4 | If the `optional` field is present with a value … | done | ContentBinding.Parts; ContentValidationTests.AMultiAssetHashAllowsAMissingOptionalPart |
| 3966 | 14.12.4 | If the located parts are overlapping or do not, … | done | ContentBinding.Parts; ContentValidationTests.AMultiAssetHashAllowsAMissingOptionalPart |
| 3968 | 14.12.4 | For each located part, the validator shall compute the … | done | ContentBinding.Parts; ContentValidationTests.AMultiAssetHashAllowsAMissingOptionalPart |
| 3968 | 14.12.4 | Any uses of absolute byte offsets in a part’s … | done | ContentBinding.Parts; ContentValidationTests.AMultiAssetHashAllowsAMissingOptionalPart |
| 3968 | 14.12.4 | If the part is truncated (shorter than the length … | done | ContentBinding.Parts; ContentValidationTests.AMultiAssetHashAllowsAMissingOptionalPart |
| 3970 | 14.12.4 | If the hash assertion for each located part validates … | done | ContentBinding.Parts; ContentValidationTests.AMultiAssetHashAllowsAMissingOptionalPart |
| 3978 | 14.12.5.1 | Validation of a collection data hash assertion (`c2pa.hash.collection.data`) that … | done | ContentBinding.Collection; ContentValidationTests.ACollectionHashChecksTheFilesBesideTheManifest |
| 3978 | 14.12.5.1 | If there is no `uris` field present, then the … | done | ContentBinding.Collection; ContentValidationTests.ACollectionHashChecksTheFilesBesideTheManifest |
| 3980 | 14.12.5.1 | Once determined, hashing shall be processed as specified in … | done | ContentBinding.Collection; ContentValidationTests.ACollectionHashChecksTheFilesBesideTheManifest |
| 3982 | 14.12.5.1 | For each `uri-hashed-data-map` in the `uris` array, the validator … | done | ContentBinding.Collection; ContentValidationTests.ACollectionHashChecksTheFilesBesideTheManifest |
| 3982 | 14.12.5.1 | If either of these fields are missing, then the … | done | ContentBinding.Collection; ContentValidationTests.ACollectionHashChecksTheFilesBesideTheManifest |
| 3984 | 14.12.5.1 | In order to avoid any potential security concerns, a … | done | ContentBinding.Collection; ContentValidationTests.ACollectionHashChecksTheFilesBesideTheManifest |
| 3984 | 14.12.5.1 | If either of these are found in a URI, … | done | ContentBinding.Collection; ContentValidationTests.ACollectionHashChecksTheFilesBesideTheManifest |
| 3986 | 14.12.5.1 | For the asset retrieved from the URI, its hash … | done | ContentBinding.Collection; ContentValidationTests.ACollectionHashChecksTheFilesBesideTheManifest |
| 3986 | 14.12.5.1 | If the resultant hash does not match the value … | done | ContentBinding.Collection; ContentValidationTests.ACollectionHashChecksTheFilesBesideTheManifest |
| 3986 | 14.12.5.1 | Otherwise, the validator shall add the success code `assertion.collectionHash.match` … | done | ContentBinding.Collection; ContentValidationTests.ACollectionHashChecksTheFilesBesideTheManifest |
| 3988 | 14.12.5.1 | If there are any files listed in the collection … | done | ContentBinding.Collection; ContentValidationTests.ACollectionHashChecksTheFilesBesideTheManifest |
| 3995 | 14.12.5.2 | When validating a ZIP file, the validator shall check … | n/a | ZIP and WARC collections are not read. |
| 3995 | 14.12.5.2 | If the hash does not match, then the manifest … | n/a | ZIP and WARC collections are not read. |
| 4002 | 14.12.5.3 | A validator shall reject the manifest with a failure … | n/a | ZIP and WARC collections are not read. |
| 4002 | 14.12.5.3 | A validator shall then verify that the correspondence between … | n/a | ZIP and WARC collections are not read. |
| 4002 | 14.12.5.3 | A record covered by no entry, an entry covered … | n/a | ZIP and WARC collections are not read. |
| 4004 | 14.12.5.3 | Where a record is stored compressed, the validator shall … | n/a | ZIP and WARC collections are not read. |
| 4004 | 14.12.5.3 | To bound the cost of decompressing untrusted input, the … | n/a | ZIP and WARC collections are not read. |
| 4004 | 14.12.5.3 | A record failing either check shall be rejected with … | n/a | ZIP and WARC collections are not read. |
| 4015 | 14.12.6.1 | Validation of a segment hash assertion (`c2pa.hash.segment`) that has … | n/a | Segment hashes are for append-only text files; one is reported as assertion.segmentHash.mismatch. |
| 4017 | 14.12.6.1 | If the `version` field is absent, or contains a … | n/a | Segment hashes are for append-only text files; one is reported as assertion.segmentHash.mismatch. |
| 4017 | 14.12.6.1 | If the `hash`, `segmentStart` or `segmentEnd` field is absent, … | n/a | Segment hashes are for append-only text files; one is reported as assertion.segmentHash.mismatch. |
| 4017 | 14.12.6.1 | If a `predecessorSentinel` field is present but does not … | n/a | Segment hashes are for append-only text files; one is reported as assertion.segmentHash.mismatch. |
| 4017 | 14.12.6.1 | If the `sentinelLength` field is absent while the sentinel … | n/a | Segment hashes are for append-only text files; one is reported as assertion.segmentHash.mismatch. |
| 4019 | 14.12.6.1 | Once determined, hashing shall be processed as specified in … | n/a | Segment hashes are for append-only text files; one is reported as assertion.segmentHash.mismatch. |
| 4021 | 14.12.6.1 | The validator shall verify that the byte offset at … | n/a | Segment hashes are for append-only text files; one is reported as assertion.segmentHash.mismatch. |
| 4021 | 14.12.6.1 | If it is not, then the manifest shall be … | n/a | Segment hashes are for append-only text files; one is reported as assertion.segmentHash.mismatch. |
| 4023 | 14.12.6.1 | The hash shall be computed over the bytes `[segmentStart,` … | n/a | Segment hashes are for append-only text files; one is reported as assertion.segmentHash.mismatch. |
| 4023 | 14.12.6.1 | If the resultant hash does not match the value … | n/a | Segment hashes are for append-only text files; one is reported as assertion.segmentHash.mismatch. |
| 4023 | 14.12.6.1 | Otherwise, the validator shall add the success code `assertion.segmentHash.match` … | n/a | Segment hashes are for append-only text files; one is reported as assertion.segmentHash.mismatch. |
| 4028 | 14.12.6.2 | The checkpoints present in a file shall together cover … | n/a | Segment hashes are for append-only text files; one is reported as assertion.segmentHash.mismatch. |
| 4030 | 14.12.6.2 | For the active checkpoint only, the validator shall verify … | n/a | Segment hashes are for append-only text files; one is reported as assertion.segmentHash.mismatch. |
| 4030 | 14.12.6.2 | The end boundary shall be determined as follows: … | n/a | Segment hashes are for append-only text files; one is reported as assertion.segmentHash.mismatch. |
| 4037 | 14.12.6.2 | If the end boundary is not equal to the … | n/a | Segment hashes are for append-only text files; one is reported as assertion.segmentHash.mismatch. |
| 4039 | 14.12.6.2 | For a checkpoint whose segment hash assertion contains no … | n/a | Segment hashes are for append-only text files; one is reported as assertion.segmentHash.mismatch. |
| 4039 | 14.12.6.2 | If it is not, then the manifest shall be … | n/a | Segment hashes are for append-only text files; one is reported as assertion.segmentHash.mismatch. |
| 4041 | 14.12.6.2 | For every other checkpoint, the validator shall verify that … | n/a | Segment hashes are for append-only text files; one is reported as assertion.segmentHash.mismatch. |
| 4041 | 14.12.6.2 | If it is not, then the manifest shall be … | n/a | Segment hashes are for append-only text files; one is reported as assertion.segmentHash.mismatch. |
| 4049 | 14.12.6.3 | Beginning with the active checkpoint, the validator shall, for … | n/a | Segment hashes are for append-only text files; one is reported as assertion.segmentHash.mismatch. |
| 4051 | 14.12.6.3 | If the resultant hash does not match the value … | n/a | Segment hashes are for append-only text files; one is reported as assertion.segmentHash.mismatch. |
| 4058 | 14.12.6.3 | If the C2PA Manifest Store of a checkpoint other … | n/a | Segment hashes are for append-only text files; one is reported as assertion.segmentHash.mismatch. |
| 4058 | 14.12.6.3 | The active checkpoint shall not be rejected on that … | n/a | Segment hashes are for append-only text files; one is reported as assertion.segmentHash.mismatch. |
| 4573 | 16.1 | All assertions shall have a label as described in … | writer | Claim generator rule; this stage only reads. |
| 4575 | 16.1 | The Codestream content type shall not be used for … | writer | Claim generator rule; this stage only reads. |
| 4577 | 16.1 | Unless otherwise mentioned, all assertions documented in this standard … | writer | Claim generator rule; this stage only reads. |
| 4577 | 16.1 | All assertions that are serialized as CBOR shall comply … | writer | Claim generator rule; this stage only reads. |
| 4632 | 16.3.1.1 | The `alg` field, if present, shall be a string … | done | ByteHashes.Data, ContentBinding; ContentValidationTests |
| 4632 | 16.3.1.1 | If the `alg` field is not present, then the … | done | ByteHashes.Data, ContentBinding; ContentValidationTests |
| 4632 | 16.3.1.1 | The hash value shall be present in the `hash` … | done | ByteHashes.Data, ContentBinding; ContentValidationTests |
| 4634 | 16.3.1.1 | If only a portion of the asset shall be … | done | ByteHashes.Data, ContentBinding; ContentValidationTests |
| 4634 | 16.3.1.1 | These excluded ranges shall be ordered by increasing start … | done | ByteHashes.Data, ContentBinding; ContentValidationTests |
| 4636 | 16.3.1.1 | For data hash exclusion ranges, the range shall begin … | writer | Claim generator rule; this stage only reads. |
| 4636 | 16.3.1.1 | Furthermore, the claim generator shall ensure the exclusion range … | writer | Claim generator rule; this stage only reads. |
| 4638 | 16.3.1.1 | Claim generators shall not add this field to a … | done | The url field is ignored; the assertion's bytes are still hashed. |
| 4640 | 16.3.1.1 | A data hash assertion shall have a label of … | writer | Claim generator rule; this stage only reads. |
| 4642 | 16.3.1.1 | A data hash assertion shall not appear in a … | done | assertion.cloud-data.hardBinding, assertion.external-reference.malformed (ManifestValidator; ContentValidationTests) |
| 4644 | 16.3.1.1 | A data hash assertion shall not be used with … | writer | Claim generator rule; this stage only reads. |
| 4703 | 16.3.1.2 | Normally, the `start` and `length` values of an `exclusion` … | writer | Claim generator rule; this stage only reads. |
| 4703 | 16.3.1.2 | However, when a data hash assertion needs to be … | writer | Claim generator rule; this stage only reads. |
| 4705 | 16.3.1.2 | The `pad` value shall be present and shall be … | writer | Claim generator rule; this stage only reads. |
| 4705 | 16.3.1.2 | The `pad2` value, if present, shall be a zero-filled … | writer | Claim generator rule; this stage only reads. |
| 4713 | 16.3.1.3 | When hashing a JPEG 1 (.jpg) file into which … | done | JPEG: an exclusion is exactly the store's segments (ByteHashes.Data, exactLength) |
| 4739 | 16.3.2.1 | Portion(s) of a BMFF-based asset that a claim generator … | writer | Claim generator rule; this stage only reads. |
| 4741 | 16.3.2.1 | A BMFF-based hash assertion shall have a label of … | writer | Claim generator rule; this stage only reads. |
| 4743 | 16.3.2.1 | All Merkle trees used in BMFF-based hash assertions shall … | done | Null nodes add nothing; a node without a pair moves up (BmffHash.Verify; BmffHashTests) |
| 4749 | 16.3.2.1 | Validators shall ignore any `c2pa.hash.bmff` assertions, processing the manifest … | done | ContentBinding.IsHardBinding takes BMFF hashes from version 2 on |
| 4751 | 16.3.2.1 | A BMFF-based hash assertion shall not appear in a … | done | assertion.cloud-data.hardBinding, assertion.external-reference.malformed (ManifestValidator; ContentValidationTests) |
| 4753 | 16.3.2.1 | Claim generators shall not add this field to a … | done | The url field is ignored (BmffHash) |
| 4758 | 16.3.2.2 | The `alg` field, if present, shall be a string … | done | BmffHash.Run; live media are not read; BmffHashTests |
| 4758 | 16.3.2.2 | If the `alg` field is not present, then the … | done | BmffHash.Run; live media are not read; BmffHashTests |
| 4760 | 16.3.2.2 | For a non-fragmented MP4 asset, the `hash` field, the … | done | BmffHash.Run; live media are not read; BmffHashTests |
| 4760 | 16.3.2.2 | For a fragmented MP4 asset validated using a Merkle … | done | BmffHash.Run; live media are not read; BmffHashTests |
| 4760 | 16.3.2.2 | For live media segments used by any of the … | done | BmffHash.Run; live media are not read; BmffHashTests |
| 4764 | 16.3.2.2 | These `subset` ranges shall be ordered by increasing `offset` … | done | BmffHash.Exclude; BmffHashTests.ABadAssertionIsMalformed |
| 4766 | 16.3.2.2 | The offset shall not be included for Merkle tree … | done | Leaf hashes of mdat blocks take no offsets (BmffHash.Blocks; BmffHashTests.AMerkleTreeCoversTheBlocksOfMdat) |
| 4791 | 16.3.2.2 | The `xpath` field’s string syntax shall be limited to … | writer | Claim generator rule; this stage only reads. |
| 4793 | 16.3.2.2 | Only abbreviated syntax shall be used. | writer | Claim generator rule; this stage only reads. |
| 4795 | 16.3.2.2 | Only full paths shall be used. | writer | Claim generator rule; this stage only reads. |
| 4797 | 16.3.2.2 | Only node selection via `node` or `node[integer]` shall be … | writer | Claim generator rule; this stage only reads. |
| 4799 | 16.3.2.2 | Descendent syntax, i.e., `//`, shall NOT be used. | writer | Claim generator rule; this stage only reads. |
| 4801 | 16.3.2.2 | All nodes shall be BMFF `4cc` codes. | writer | Claim generator rule; this stage only reads. |
| 4819 | 16.3.2.2 | A non-leaf xpath node shall only point to a … | writer | Claim generator rule; this stage only reads. |
| 4819 | 16.3.2.2 | If a child box of such an unusual box … | writer | Claim generator rule; this stage only reads. |
| 4819 | 16.3.2.2 | For example, the `'sgpd'` box contains other boxes but … | writer | Claim generator rule; this stage only reads. |
| 4821 | 16.3.2.2 | If the C2PA Manifest is embedded into the file, … | writer | Claim generator rule; this stage only reads. |
| 4823 | 16.3.2.2 | If a non-root excluded box is removed after the … | writer | Claim generator rule; this stage only reads. |
| 4823 | 16.3.2.2 | If C2PA Manifest store size is reduced by using … | writer | Claim generator rule; this stage only reads. |
| 4823 | 16.3.2.2 | If it is expected that a non-root excluded box … | writer | Claim generator rule; this stage only reads. |
| 4823 | 16.3.2.2 | When the excluded box is added or the C2PA … | writer | Claim generator rule; this stage only reads. |
| 4823 | 16.3.2.2 | However if there is insufficient space in the `'free'` … | writer | Claim generator rule; this stage only reads. |
| 4825 | 16.3.2.2 | Those boxes and offsets shall be included in the … | writer | Claim generator rule; this stage only reads. |
| 4865 | 16.3.2.2 | When present, the Manifest Store with box `box_purpose` `update` … | writer | Claim generator rule; this stage only reads. |
| 4867 | 16.3.2.2 | If a standard manifest is later added when a … | writer | Claim generator rule; this stage only reads. |
| 4871 | 16.3.2.2 | The Manifest Store with box `box_purpose` `original` shall be … | writer | Claim generator rule; this stage only reads. |
| 5330 | 16.3.3.1 | A general box hash assertion shall have a label … | writer | Claim generator rule; this stage only reads. |
| 5330 | 16.3.3.1 | The boxes shall appear in the assertion in the … | writer | Claim generator rule; this stage only reads. |
| 5332 | 16.3.3.1 | If this field is absent, or the field is … | writer | Claim generator rule; this stage only reads. |
| 5334 | 16.3.3.1 | Each exclusion range shall be a map with `start` … | done | ByteHashes.Boxes; ContentValidationTests.ABoxHashListsEveryChunk |
| 5334 | 16.3.3.1 | These ranges shall be ordered by increasing start offset … | done | ByteHashes.Boxes; ContentValidationTests.ABoxHashListsEveryChunk |
| 5336 | 16.3.3.1 | For box hash exclusion ranges, the range shall begin … | writer | Claim generator rule; this stage only reads. |
| 5336 | 16.3.3.1 | Furthermore, the claim generator shall ensure the exclusion range … | writer | Claim generator rule; this stage only reads. |
| 5338 | 16.3.3.1 | If both fields are present, the `excluded` field is … | done | ByteHashes.Boxes; ContentValidationTests.ABoxHashListsEveryChunk |
| 5338 | 16.3.3.1 | When the `excluded` field is set to `false` or … | done | ByteHashes.Boxes; ContentValidationTests.ABoxHashListsEveryChunk |
| 5340 | 16.3.3.1 | In the case where there are multiple instances of … | done | ByteHashes.Boxes; ContentValidationTests.ABoxHashListsEveryChunk |
| 5342 | 16.3.3.1 | The `alg` field in `box-hash-map`, if present, shall be … | done | ByteHashes.Boxes; ContentValidationTests.ABoxHashListsEveryChunk |
| 5342 | 16.3.3.1 | If the `alg` field is not present in `box-hash-map`, … | done | ByteHashes.Boxes; ContentValidationTests.ABoxHashListsEveryChunk |
| 5344 | 16.3.3.1 | The creation of the hashes is described in Section … | done | ByteHashes.Boxes; ContentValidationTests.ABoxHashListsEveryChunk |
| 5344 | 16.3.3.1 | The hash value for a range of boxes shall … | done | ByteHashes.Boxes; ContentValidationTests.ABoxHashListsEveryChunk |
| 5349 | 16.3.3.1 | `caBX` for PNG, or `21FF` for GIF) shall also … | done | ByteHashes.Boxes; ContentValidationTests.ABoxHashListsEveryChunk |
| 5349 | 16.3.3.1 | In order to clearly identify it as the C2PA … | done | ByteHashes.Boxes; ContentValidationTests.ABoxHashListsEveryChunk |
| 5349 | 16.3.3.1 | The C2PA Manifest Store shall be represented as a … | done | ByteHashes.Boxes; ContentValidationTests.ABoxHashListsEveryChunk |
| 5354 | 16.3.3.1 | The optional `pad` and `pad2` values, if present, shall … | writer | Claim generator rule; this stage only reads. |
| 5359 | 16.3.3.1 | A General Box Hash assertion shall not appear in … | done | assertion.cloud-data.hardBinding, assertion.external-reference.malformed (ManifestValidator; ContentValidationTests) |
| 5364 | 16.3.3.2 | This box shall be labelled `c2pa.after` (for arbitrary data … | done | ByteHashes.Boxes; ContentValidationTests.ABoxHashListsEveryChunk |
| 5364 | 16.3.3.2 | The `c2pa.after` box, if present, shall be the last … | done | ByteHashes.Boxes; ContentValidationTests.ABoxHashListsEveryChunk |
| 5366 | 16.3.3.2 | The hard binding assertion, which covers the whole asset, … | done | ByteHashes.Boxes; ContentValidationTests.ABoxHashListsEveryChunk |
| 5366 | 16.3.3.2 | A hash assertion for an individual part shall cover … | done | ByteHashes.Boxes; ContentValidationTests.ABoxHashListsEveryChunk |
| 5374 | 16.3.3.3.1 | In those situations, all non-C2PA `APP11` boxes shall be … | done | AssetBoxes names the boxes of JPEG, PNG, GIF, RIFF and JPEG XL |
| 5374 | 16.3.3.3.1 | The `APP11` boxes containing the C2PA Manifest Store shall … | done | AssetBoxes names the boxes of JPEG, PNG, GIF, RIFF and JPEG XL |
| 5374 | 16.3.3.3.1 | All other boxes shall be identified by the symbol … | done | AssetBoxes names the boxes of JPEG, PNG, GIF, RIFF and JPEG XL |
| 5381 | 16.3.3.3.1 | However, if the claim generator plans to treat the … | writer | Claim generator rule; this stage only reads. |
| 5399 | 16.3.3.3.4 | For all boxes containing a block label, the naming … | done | AssetBoxes names the boxes of JPEG, PNG, GIF, RIFF and JPEG XL |
| 5461 | 16.3.3.3.5 | For the purposes of calculating a general box hash, … | done | AssetBoxes names the boxes of JPEG, PNG, GIF, RIFF and JPEG XL |
| 5461 | 16.3.3.3.5 | Each non-`LIST` **L1** chunk shall be treated as a … | done | AssetBoxes names the boxes of JPEG, PNG, GIF, RIFF and JPEG XL |
| 5461 | 16.3.3.3.5 | Each `LIST` **L1** chunk shall be treated as a … | done | AssetBoxes names the boxes of JPEG, PNG, GIF, RIFF and JPEG XL |
| 5461 | 16.3.3.3.5 | All chunks nested within a `LIST` **L1** chunk (**L2** … | done | AssetBoxes names the boxes of JPEG, PNG, GIF, RIFF and JPEG XL |
| 5463 | 16.3.3.3.5 | In all cases, padding bytes shall be treated as … | done | AssetBoxes names the boxes of JPEG, PNG, GIF, RIFF and JPEG XL |
| 5474 | 16.3.3.3.6 | The `checkSumAdjustment` value shall be treated as zero (`0`) … | n/a | Fonts and Ogg are not read. |
| 5480 | 16.3.3.3.6 | Because font consumers shall not react to tables they … | n/a | Fonts and Ogg are not read. |
| 5487 | 16.3.3.3.7 | The box-name for each non-C2PA logical bitstream shall be … | n/a | Fonts and Ogg are not read. |
| 5489 | 16.3.3.3.7 | The bitstream\_serial\_number in the box name shall be the … | n/a | Fonts and Ogg are not read. |
| 5788 | 16.3.3.4 | Normally, the `start` and `length` values of an `exclusion` … | writer | Claim generator rule; this stage only reads. |
| 5788 | 16.3.3.4 | However, when a box hash assertion needs to be … | writer | Claim generator rule; this stage only reads. |
| 5796 | 16.3.4.1 | In workflows where it is known in advance that … | done | ContentBinding.Collection; ContentValidationTests.ACollectionHashChecksTheFilesBesideTheManifest |
| 5801 | 16.3.4.1 | A collection data hash assertion shall have a label … | writer | Claim generator rule; this stage only reads. |
| 5803 | 16.3.4.1 | A collection data hash assertion shall not appear in … | done | assertion.cloud-data.hardBinding, assertion.external-reference.malformed (ManifestValidator; ContentValidationTests) |
| 5904 | 16.3.4.3 | The `alg` field, if present, shall be a string … | done | ContentBinding.Collection; ContentValidationTests.ACollectionHashChecksTheFilesBesideTheManifest |
| 5904 | 16.3.4.3 | If the `alg` field is not present, then the … | done | ContentBinding.Collection; ContentValidationTests.ACollectionHashChecksTheFilesBesideTheManifest |
| 5906 | 16.3.4.3 | For each `uri-hashed-data-map`, the `uri` field shall be present. | writer | Claim generator rule; this stage only reads. |
| 5906 | 16.3.4.3 | Except in the container formats described below, whose members … | writer | Claim generator rule; this stage only reads. |
| 5906 | 16.3.4.3 | Such relative URIs shall be considered as relative to … | writer | Claim generator rule; this stage only reads. |
| 5906 | 16.3.4.3 | A claim generator shall validate or sanitize the URIs … | writer | Claim generator rule; this stage only reads. |
| 5908 | 16.3.4.3 | The `uri` field shall not contain a query component. | done | ContentBinding.Collection; ContentValidationTests.ACollectionHashChecksTheFilesBesideTheManifest |
| 5910 | 16.3.4.3 | For container formats whose members are identified by an … | n/a | Containers that name members by URI (ZIP, WARC) are not read. |
| 5912 | 16.3.4.3 | The hash shall be over all bytes (from 0 … | done | ContentBinding.Collection; ContentValidationTests.ACollectionHashChecksTheFilesBesideTheManifest |
| 5919 | 16.3.4.4 | Each file in the collection shall be hashed individually … | done | ContentBinding.Collection; ContentValidationTests.ACollectionHashChecksTheFilesBesideTheManifest |
| 5919 | 16.3.4.4 | The resultant hash value shall be stored in the … | done | ContentBinding.Collection; ContentValidationTests.ACollectionHashChecksTheFilesBesideTheManifest |
| 5950 | 16.3.5.2 | A multi-asset hash assertion shall have a label of … | writer | Claim generator rule; this stage only reads. |
| 5952 | 16.3.5.2 | A multi-asset hash assertion shall not appear in a … | done | assertion.cloud-data.hardBinding, assertion.external-reference.malformed (ManifestValidator; ContentValidationTests) |
| 5959 | 16.3.5.2 | Each part, including the primary part, shall be represented … | done | ContentBinding.Parts |
| 5959 | 16.3.5.2 | The `location` field shall contain a `locator` object that … | done | ContentBinding.Parts |
| 5959 | 16.3.5.2 | The `locator` object shall contain either a `bmffBox` field … | done | ContentBinding.Parts |
| 5959 | 16.3.5.2 | The `byteOffset` field shall contain the byte offset (from … | done | ContentBinding.Parts |
| 5959 | 16.3.5.2 | The `bmffBox` field shall contain the BMFF box of … | done | ContentBinding.Parts |
| 5959 | 16.3.5.2 | For a part described by a `bmffBox` field, the … | done | ContentBinding.Parts |
| 5961 | 16.3.5.2 | The parts within the `parts` array shall be listed … | done | ContentBinding.Parts |
| 5966 | 16.3.5.2 | The `hashAssertion` field shall contain a hashed URI to … | done | ContentBinding.Parts |
| 5966 | 16.3.5.2 | A part’s hash assertion shall be a standard hard … | done | ContentBinding.Parts |
| 5966 | 16.3.5.2 | Any uses of absolute byte offsets in a part’s … | done | ContentBinding.Parts |
| 5971 | 16.3.5.2 | The `optional` field shall be a boolean indicating if … | done | ContentBinding.Parts |
| 6109 | 16.3.6.2 | A segment hash assertion shall have a label of … | writer | Claim generator rule; this stage only reads. |
| 6109 | 16.3.6.2 | It is a hard binding, and shall be used … | writer | Claim generator rule; this stage only reads. |
| 6111 | 16.3.6.2 | The `version` field shall be present and shall have … | n/a | Segment hashes are for append-only text files; one is reported as assertion.segmentHash.mismatch. |
| 6113 | 16.3.6.2 | The `alg` field, if present, shall be a string … | n/a | Segment hashes are for append-only text files; one is reported as assertion.segmentHash.mismatch. |
| 6113 | 16.3.6.2 | If the `alg` field is not present, then the … | n/a | Segment hashes are for append-only text files; one is reported as assertion.segmentHash.mismatch. |
| 6115 | 16.3.6.2 | The `segmentStart` field shall contain the byte offset of … | n/a | Segment hashes are for append-only text files; one is reported as assertion.segmentHash.mismatch. |
| 6115 | 16.3.6.2 | For the first checkpoint in a file, `segmentStart` shall … | n/a | Segment hashes are for append-only text files; one is reported as assertion.segmentHash.mismatch. |
| 6115 | 16.3.6.2 | The `hash` field shall contain the hash of the … | n/a | Segment hashes are for append-only text files; one is reported as assertion.segmentHash.mismatch. |
| 6117 | 16.3.6.2 | The `sentinelLength` field shall contain the byte length of … | n/a | Segment hashes are for append-only text files; one is reported as assertion.segmentHash.mismatch. |
| 6117 | 16.3.6.2 | It shall be present when the sentinel line references … | n/a | Segment hashes are for append-only text files; one is reported as assertion.segmentHash.mismatch. |
| 6122 | 16.3.6.2 | The `predecessorSentinel` field shall be present for every checkpoint … | n/a | Segment hashes are for append-only text files; one is reported as assertion.segmentHash.mismatch. |
| 6122 | 16.3.6.2 | Its `start` and `length` fields shall locate the sentinel … | n/a | Segment hashes are for append-only text files; one is reported as assertion.segmentHash.mismatch. |
| 6124 | 16.3.6.2 | A segment hash assertion shall not appear in a … | done | assertion.cloud-data.hardBinding, assertion.external-reference.malformed (ManifestValidator; ContentValidationTests) |
| 6212 | 16.3.7.1 | If a claim generator will be providing a soft … | writer | Claim generator rule; this stage only reads. |
| 6214 | 16.3.7.1 | Claim generators shall not add this field to a … | done | Ignored: soft bindings are not looked up. |
| 6216 | 16.3.7.1 | Claim generators shall not add this field to a … | done | Ignored: soft bindings are not looked up. |
| 6218 | 16.3.7.1 | A soft binding assertion shall have a label of … | writer | Claim generator rule; this stage only reads. |
| 6335 | 16.3.7.3 | The soft binding algorithm used shall be present as … | writer | Claim generator rule; this stage only reads. |
| 6339 | 16.3.7.3 | The optional `pad` and `pad2` values, if present, shall … | writer | Claim generator rule; this stage only reads. |
| 6344 | 16.3.7.3.1 | Custom fields shall conform to the same syntax as … | writer | Claim generator rule; this stage only reads. |
| 6358 | 16.3.7.4 | Entries in the soft binding algorithm list that have … | n/a | Soft binding algorithm list and discovery; not part of reading a file. |
| 6379 | 16.3.7.4 | Deprecated algorithms shall not be used for creating soft … | n/a | Soft binding algorithm list and discovery; not part of reading a file. |
| 6384 | 16.3.7.4 | "description": "Entity-specific namespace as specified for C2PA Assertions labels … | n/a | Soft binding algorithm list and discovery; not part of reading a file. |
| 6426 | 16.3.7.4 | The format of these categories follows the entity-specific namespace … | n/a | Soft binding algorithm list and discovery; not part of reading a file. |
| 6550 | 16.3.7.4 | The unique name of the algorithm is given in … | n/a | Soft binding algorithm list and discovery; not part of reading a file. |
| 6550 | 16.3.7.4 | The name shall follow the namespacing requirements and represent … | n/a | Soft binding algorithm list and discovery; not part of reading a file. |
| 6550 | 16.3.7.4 | If different versions of an algorithm are provided, then … | n/a | Soft binding algorithm list and discovery; not part of reading a file. |
| 6552 | 16.3.7.4 | The type of the algorithm shall be either 'watermark' … | n/a | Soft binding algorithm list and discovery; not part of reading a file. |
| 6554 | 16.3.7.4 | C2PA Manifests shall not be written using deprecated soft … | n/a | Soft binding algorithm list and discovery; not part of reading a file. |
| 6556 | 16.3.7.4 | The soft binding algorithm list entry shall contain a … | n/a | Soft binding algorithm list and discovery; not part of reading a file. |
| 6556 | 16.3.7.4 | The supported media types for `decodedMediaTypes` shall correspond to … | n/a | Soft binding algorithm list and discovery; not part of reading a file. |
| 6556 | 16.3.7.4 | The supported media types for `encodedMediaTypes` shall correspond to … | n/a | Soft binding algorithm list and discovery; not part of reading a file. |
| 6558 | 16.3.7.4 | Additional information shall accompany each entry in the soft … | n/a | Soft binding algorithm list and discovery; not part of reading a file. |
| 6560 | 16.3.7.4 | The contact details of the owner of the entry … | n/a | Soft binding algorithm list and discovery; not part of reading a file. |
| 6560 | 16.3.7.4 | An informational URL (`informationalUrl`, required) shall be provided that … | n/a | Soft binding algorithm list and discovery; not part of reading a file. |
| 6574 | 16.3.7.5.1 | Discovery of the C2PA Manifest shall be performed using … | n/a | Soft binding algorithm list and discovery; not part of reading a file. |
| 6576 | 16.3.7.5.1 | If a C2PA Manifest is found in a manifest … | n/a | Soft binding algorithm list and discovery; not part of reading a file. |
| 6578 | 16.3.7.5.1 | A soft binding assertion shall be considered a match … | n/a | Soft binding algorithm list and discovery; not part of reading a file. |
| 6593 | 16.4.1.1 | There are two versions of the actions assertion - … | done | v2 actions read (AssertionDecoder.Actions) |
| 6597 | 16.4.1.1 | For each action present in either the `actions` or … | writer | Claim generator rule; this stage only reads. |
| 6615 | 16.4.1.1 | If the signer does not have the information to … | writer | Claim generator rule; this stage only reads. |
| 6669 | 16.4.1.2 | There shall be at least one actions assertion present … | writer | Claim generator rule; this stage only reads. |
| 6671 | 16.4.1.2 | If the asset was created _de novo_ (for example, … | writer | Claim generator rule; this stage only reads. |
| 6673 | 16.4.1.2 | For all assets, a corresponding `digitalSourceType` field, with an … | writer | Claim generator rule; this stage only reads. |
| 6673 | 16.4.1.2 | If the asset is created with no digital content, … | writer | Claim generator rule; this stage only reads. |
| 6676 | 16.4.1.2 | If the asset was created by opening an existing … | writer | Claim generator rule; this stage only reads. |
| 6676 | 16.4.1.2 | The claim generator shall also add a corresponding `c2pa.ingredient.v3` … | writer | Claim generator rule; this stage only reads. |
| 6685 | 16.4.1.2 | The full set of actions assertions in a C2PA … | done | ManifestValidator.CheckActions and CheckStandardManifest; ContentValidationTests |
| 6696 | 16.4.1.3 | The generator shall set the `actions-map-v2` field, `allActionsIncluded`, which … | writer | Claim generator rule; this stage only reads. |
| 6701 | 16.4.1.3 | In the situation where a claim generator is opening … | writer | Claim generator rule; this stage only reads. |
| 6717 | 16.4.1.4.2 | If present, the `reason` field shall contain one of … | writer | Claim generator rule; this stage only reads. |
| 6731 | 16.4.1.4.2 | When using a `c2pa.redacted` action, the `reason` field shall … | writer | Claim generator rule; this stage only reads. |
| 6736 | 16.4.1.4.3 | If included, the value of the `when` field shall … | writer | Claim generator rule; this stage only reads. |
| 6738 | 16.4.1.4.3 | It shall be interpreted as equivalent to `whenStart` and … | done | when also fills WhenStart and WhenEnd (AssertionDecoder.Action; C2paStoreTests.ReadsActionsWithTemplates) |
| 6742 | 16.4.1.4.3 | `whenStart` shall use `generator-lower-bound-time-type`, and `whenEnd` shall use `generator-upper-bound-time-type`, … | writer | Claim generator rule; this stage only reads. |
| 6744 | 16.4.1.4.3 | When both fields are present, the time represented by … | done | ManifestValidator.CheckActions and CheckStandardManifest; ContentValidationTests |
| 6746 | 16.4.1.4.3 | `when` shall not appear with `whenStart` or `whenEnd` in … | done | ManifestValidator.CheckActions and CheckStandardManifest; ContentValidationTests |
| 6754 | 16.4.1.4.4 | When multiple softwareAgents are used, as described in Section … | done | softwareAgentIndex resolved (AssertionDecoder.Action; C2paStoreTests.ReadsActionsWithTemplates) |
| 6754 | 16.4.1.4.4 | A given action shall only have one `softwareAgent` or … | done | softwareAgentIndex resolved (AssertionDecoder.Action; C2paStoreTests.ReadsActionsWithTemplates) |
| 6765 | 16.4.1.4.5 | An action may include a `digitalSourceType` key, whose value … | writer | Claim generator rule; this stage only reads. |
| 6800 | 16.4.1.4.8 | Custom fields shall conform to the same syntax as … | writer | Claim generator rule; this stage only reads. |
| 6807 | 16.4.1.4.8 | When using a `c2pa.opened` or `c2pa.placed` action, the `ingredient` … | writer | Claim generator rule; this stage only reads. |
| 6814 | 16.4.1.4.8 | When using a `c2pa.translated` action, the `sourceLanguage` and `targetLanguage` … | writer | Claim generator rule; this stage only reads. |
| 6854 | 16.4.1.4.8 | When using a `c2pa.redacted` action, the `redacted` field in … | writer | Claim generator rule; this stage only reads. |
| 6859 | 16.4.1.4.9 | If present, the value shall be an array of … | done | ManifestValidator.CheckActions and CheckStandardManifest; ContentValidationTests |
| 6861 | 16.4.1.4.9 | Each entry in `relatedAssertions` shall reference an assertion in … | done | ManifestValidator.CheckActions and CheckStandardManifest; ContentValidationTests |
| 6863 | 16.4.1.4.9 | Entries in `relatedAssertions` shall not reference an actions nor … | done | ManifestValidator.CheckActions and CheckStandardManifest; ContentValidationTests |
| 6873 | 16.4.1.5 | When using a `c2pa.watermarked.bound` action, a soft binding assertion … | writer | Claim generator rule; this stage only reads. |
| 6957 | 16.4.1.6.1 | A C2PA Manifest Consumer shall take the values from … | done | Templates overlaid, templateParameters merged (AssertionDecoder.Merge; C2paStoreTests.ReadsActionsWithTemplates) |
| 6965 | 16.4.1.6.1 | A C2PA Manifest Consumer that encounters a `templateParameters` field … | done | Templates overlaid, templateParameters merged (AssertionDecoder.Merge; C2paStoreTests.ReadsActionsWithTemplates) |
| 7028 | 16.4.1.6.3 | Since a Manifest Consumer will know about all the … | writer | Claim generator rule; this stage only reads. |
| 7030 | 16.4.1.6.3 | The value of the `icon` field, if present, shall … | writer | Claim generator rule; this stage only reads. |
| 7030 | 16.4.1.6.3 | This hashed URI shall be to either a embedded … | writer | Claim generator rule; this stage only reads. |
| 7030 | 16.4.1.6.3 | If a embedded data assertion is used, then its … | writer | Claim generator rule; this stage only reads. |
| 7040 | 16.4.1.7 | If the `metadata` of an actions assertion contains a … | writer | Claim generator rule; this stage only reads. |
| 7059 | 16.4.1.10 | If it does so, then the ingredient assertion shall … | writer | Claim generator rule; this stage only reads. |
| 7143 | 16.4.1.12.1 | As stated in Section 16.5.12, “Existing manifests”, an ingredient … | done | ManifestValidator.CheckIngredient; ContentValidationTests |
| 7169 | 16.4.1.13 | They shall no longer be written into `c2pa.actions` or … | writer | Claim generator rule; this stage only reads. |
| 7331 | 16.4.1.14 | Consumers shall treat the key-value | done | templateParameters merged as parameters (AssertionDecoder.Overlay) |
| 7518 | 16.4.2.1 | An external reference assertion shall have a label of … | writer | Claim generator rule; this stage only reads. |
| 7523 | 16.4.2.1 | When used to reference an assertion, the `label` field … | writer | Claim generator rule; this stage only reads. |
| 7523 | 16.4.2.1 | An external reference assertion shall not reference an assertion … | writer | Claim generator rule; this stage only reads. |
| 7556 | 16.4.2.1 | The `location` field shall be present and its value … | writer | Claim generator rule; this stage only reads. |
| 7561 | 16.4.2.1 | For privacy and reliability reasons, data referenced through an … | done | External references are never retrieved. |
| 7561 | 16.4.2.1 | For unhashed references, retrieved data shall be treated as … | done | External references are never retrieved. |
| 7584 | 16.4.2.2 | Entity-specific evidence types shall conform to the same syntax … | writer | Claim generator rule; this stage only reads. |
| 7748 | 16.4.3.1 | A relative URI in the `relativeResources` array shall be … | done | Every entry is reported as assertion.linkedResourceIntegrity.skipped: nothing is fetched (ManifestValidator; ContentValidationTests.LinkedResourcesAreReportedAsSkipped) |
| 7748 | 16.4.3.1 | If a validator cannot determine the location of the … | done | Every entry is reported as assertion.linkedResourceIntegrity.skipped: nothing is fetched (ManifestValidator; ContentValidationTests.LinkedResourcesAreReportedAsSkipped) |
| 7750 | 16.4.3.1 | A linked resource integrity assertion shall have a label … | done | assertion.linkedResourceIntegrity.notCreated (ManifestValidator) |
| 7750 | 16.4.3.1 | When present, a linked resource integrity assertion shall only … | done | assertion.linkedResourceIntegrity.notCreated (ManifestValidator) |
| 7893 | 16.4.4.1 | Such locations shall each be described using an asset … | writer | Claim generator rule; this stage only reads. |
| 7893 | 16.4.4.1 | The location shall be expressed via a URI. | writer | Claim generator rule; this stage only reads. |
| 7898 | 16.4.4.1 | An asset reference assertion shall have a label of … | writer | Claim generator rule; this stage only reads. |
| 7959 | 16.4.5.1 | When recorded, it shall only appear within an update … | writer | Claim generator rule; this stage only reads. |
| 7964 | 16.4.5.1 | A repository receipt assertion shall have a label of … | writer | Claim generator rule; this stage only reads. |
| 7966 | 16.4.5.1 | The assertion body shall contain a JSON content type … | writer | Claim generator rule; this stage only reads. |
| 7966 | 16.4.5.1 | The `@context` property within the JSON-LD object shall be … | writer | Claim generator rule; this stage only reads. |
| 7968 | 16.4.5.1 | The `uri` field shall contain the base URI of … | writer | Claim generator rule; this stage only reads. |
| 7968 | 16.4.5.1 | The `manifestId` field shall contain a C2PA Manifest identifier … | writer | Claim generator rule; this stage only reads. |
| 7970 | 16.4.5.1 | The `uri` field shall contain a URI at which … | writer | Claim generator rule; this stage only reads. |
| 7970 | 16.4.5.1 | The `proof` field shall contain a repository-defined JSON object … | writer | Claim generator rule; this stage only reads. |
| 8097 | 16.5.1 | There are three versions of the ingredients assertion - … | writer | Claim generator rule; this stage only reads. |
| 8105 | 16.5.2 | If the ingredient being added contains a C2PA Manifest, … | writer | Claim generator rule; this stage only reads. |
| 8105 | 16.5.2 | When the claim generator provides the optional `instanceID` field … | writer | Claim generator rule; this stage only reads. |
| 8113 | 16.5.3 | When adding an ingredient, its relationship to the current … | writer | Claim generator rule; this stage only reads. |
| 8123 | 16.5.3 | When adding an ingredient assertion, a claim generator shall … | writer | Claim generator rule; this stage only reads. |
| 8123 | 16.5.3 | Depending on the type of ingredient, one of the … | writer | Claim generator rule; this stage only reads. |
| 8125 | 16.5.3 | When adding an ingredient with a `parentOf` relationship, a … | writer | Claim generator rule; this stage only reads. |
| 8127 | 16.5.3 | When adding an ingredient with a `componentOf` relationship, a … | writer | Claim generator rule; this stage only reads. |
| 8135 | 16.5.3 | An ingredient assertion with a `parentOf` or `componentOf` relationship … | writer | Claim generator rule; this stage only reads. |
| 8135 | 16.5.3 | For example, since the actions assertion containing the mandatory … | writer | Claim generator rule; this stage only reads. |
| 8140 | 16.5.4 | If present, the value of `dc:title` shall be a … | writer | Claim generator rule; this stage only reads. |
| 8145 | 16.5.5 | If present, the value of `dc:format` shall be the … | writer | Claim generator rule; this stage only reads. |
| 8145 | 16.5.5 | It is recommended that a claim generator should provide … | writer | Claim generator rule; this stage only reads. |
| 8145 | 16.5.5 | When describing a multi-file ingredient, such as the data … | writer | Claim generator rule; this stage only reads. |
| 8482 | 16.5.10 | For that purpose, a thumbnail shall be added as … | writer | Claim generator rule; this stage only reads. |
| 8482 | 16.5.10 | If a new thumbnail assertion is created in the … | writer | Claim generator rule; this stage only reads. |
| 8489 | 16.5.11 | The value of this field shall be an array … | done | ManifestValidator.CheckRelated; ContentValidationTests |
| 8496 | 16.5.11 | Each assertion referenced by `relatedAssertions` shall have a label … | done | ManifestValidator.CheckRelated; ContentValidationTests |
| 8496 | 16.5.11 | This label component shall follow the usual rules for … | done | ManifestValidator.CheckRelated; ContentValidationTests |
| 8530 | 16.5.12.1 | If the ingredient has an existing C2PA Manifest Store, … | writer | Claim generator rule; this stage only reads. |
| 8543 | 16.5.13.1 | To determine whether or not an existing manifest from … | writer | Claim generator rule; this stage only reads. |
| 8551 | 16.5.13.1 | If the hashes match, then the claim generator shall … | writer | Claim generator rule; this stage only reads. |
| 8555 | 16.5.13.1 | The claim generator shall check if any assertions from … | writer | Claim generator rule; this stage only reads. |
| 8559 | 16.5.13.1 | If all redactions were applied against the manifest already … | writer | Claim generator rule; this stage only reads. |
| 8561 | 16.5.13.1 | If all redactions were applied against the manifest from … | writer | Claim generator rule; this stage only reads. |
| 8563 | 16.5.13.1 | If different redactions were applied against both the C2PA … | writer | Claim generator rule; this stage only reads. |
| 8566 | 16.5.13.1 | In all other cases, then the claim generator shall … | writer | Claim generator rule; this stage only reads. |
| 8589 | 16.5.13.3 | If the active manifest of the ingredient has been … | writer | Claim generator rule; this stage only reads. |
| 8591 | 16.5.13.3 | For a C2PA Manifest present in the C2PA Manifest … | writer | Claim generator rule; this stage only reads. |
| 8596 | 16.5.13.3 | However, in those cases where an ingredient is being … | writer | Claim generator rule; this stage only reads. |
| 8601 | 16.5.13.3 | An ingredient assertion shall not contain both an `activeManifest` … | done | ManifestValidator.CheckIngredient; ContentValidationTests |
| 8625 | 16.5.13.4.1 | In addition, when the ingredient assertion references a C2PA … | writer | Claim generator rule; this stage only reads. |
| 8625 | 16.5.13.4.1 | The result of that validation - all success codes, … | writer | Claim generator rule; this stage only reads. |
| 8639 | 16.5.13.4.2 | The code shall conform to the same syntax as … | writer | Claim generator rule; this stage only reads. |
| 8639 | 16.5.13.4.2 | `com.litware.malformedFrobber`) and the `validationStatus` object shall contain a `success` … | writer | Claim generator rule; this stage only reads. |
| 8644 | 16.5.13.4.3 | In a v3 ingredient assertion with an `activeManifest` field, … | done | ContentValidator: assertion.ingredient.malformed without validationResults |
| 8649 | 16.5.13.4.3 | When present, the `validationResults` field shall contain a `validation-results-map` … | writer | Claim generator rule; this stage only reads. |
| 8653 | 16.5.13.4.3 | The delta validation results for an ingredient assertion shall … | writer | Claim generator rule; this stage only reads. |
| 8657 | 16.5.13.4.3 | This status value comparison shall consider the status type … | writer | Claim generator rule; this stage only reads. |
| 8687 | 16.5.13.4.3 | Each code is represented as a `status-map` object which … | writer | Claim generator rule; this stage only reads. |
| 8689 | 16.5.13.4.3 | The code shall conform to the same syntax as … | writer | Claim generator rule; this stage only reads. |
| 8695 | 16.5.13.4.3 | If present, the `trustListUris` field shall contain one or … | writer | Claim generator rule; this stage only reads. |
| 8695 | 16.5.13.4.3 | Each `trust-list-uri-map` object in the `trustListUris` array shall contain … | writer | Claim generator rule; this stage only reads. |
| 8705 | 16.5.13.4.3 | The `type` field shall conform to the same syntax … | writer | Claim generator rule; this stage only reads. |
| 8707 | 16.5.13.4.3 | For trust lists formatted per ETSI TS 119 602 … | writer | Claim generator rule; this stage only reads. |
| 8786 | 16.5.15 | If the Claim Generator does include such a C2PA … | writer | Claim generator rule; this stage only reads. |
| 8786 | 16.5.15 | The algorithm names shall be listed with the C2PA … | writer | Claim generator rule; this stage only reads. |
| 8809 | 16.6.1.1.1 | For thumbnails created at claim creation time, the thumbnail … | writer | Claim generator rule; this stage only reads. |
| 8809 | 16.6.1.1.1 | There shall be no more than one thumbnail assertion … | writer | Claim generator rule; this stage only reads. |
| 8818 | 16.6.1.1.2 | An ingredient thumbnail assertion shall have a label that … | writer | Claim generator rule; this stage only reads. |
| 8818 | 16.6.1.1.2 | This assertion shall also be added to the ingredient’s … | writer | Claim generator rule; this stage only reads. |
| 8835 | 16.6.2.1 | It shall have a label of `c2pa.alternative-content-representation`. | writer | Claim generator rule; this stage only reads. |
| 8861 | 16.6.2.2.1 | When referencing the OPI in MPF, the location shall … | writer | Claim generator rule; this stage only reads. |
| 8866 | 16.6.2.2.1 | When moving the OPI into the C2PA Manifest, the … | writer | Claim generator rule; this stage only reads. |
| 8868 | 16.6.2.2.1 | If the OPI in the asset is removed, the … | writer | Claim generator rule; this stage only reads. |
| 8870 | 16.6.2.2.1 | A C2PA Manifest shall not contain more than one … | writer | Claim generator rule; this stage only reads. |
| 8916 | 16.6.2.2.2 | The `type` field within the alternative content representation assertion … | writer | Claim generator rule; this stage only reads. |
| 8916 | 16.6.2.2.2 | The `parameters` field shall be the `original-preservation-image-params` structure. | writer | Claim generator rule; this stage only reads. |
| 8916 | 16.6.2.2.2 | The `original-preservation-image-params` structure shall use either the `multiAssetPartIndex` field … | writer | Claim generator rule; this stage only reads. |
| 8949 | 16.6.3.1 | The asset type assertion shall have a label of … | writer | Claim generator rule; this stage only reads. |
| 8949 | 16.6.3.1 | There shall be at most one asset type assertion … | writer | Claim generator rule; this stage only reads. |
| 8954 | 16.6.3.1 | If present, the value of the `dc:format` field shall … | writer | Claim generator rule; this stage only reads. |
| 8956 | 16.6.3.1 | If present, the value of the `types` field shall … | writer | Claim generator rule; this stage only reads. |
| 8956 | 16.6.3.1 | The value of the `type` field in this map … | writer | Claim generator rule; this stage only reads. |
| 9105 | 16.6.4.1 | A Font Information assertion shall have a label of … | writer | Claim generator rule; this stage only reads. |
| 9294 | 16.6.5.1 | All depthmap assertions shall have a label that starts … | writer | Claim generator rule; this stage only reads. |
| 9296 | 16.6.5.1 | C2PA depthmap assertions shall be captured optically, not inferred … | writer | Claim generator rule; this stage only reads. |
| 9303 | 16.6.5.2 | A GDepth depthmap assertion shall have a label of … | writer | Claim generator rule; this stage only reads. |
| 9305 | 16.6.5.2 | The schema for the data stored in this assertion … | writer | Claim generator rule; this stage only reads. |
| 9420 | 16.6.5.3 | As defined by the GDepth specification, the following fields … | writer | Claim generator rule; this stage only reads. |
| 9441 | 16.6.6.1 | An embedded data assertion shall have a label that … | writer | Claim generator rule; this stage only reads. |
| 9446 | 16.6.6.2 | Since the embedded data assertion is based on a … | writer | Claim generator rule; this stage only reads. |
| 9446 | 16.6.6.2 | It shall not have the `External` toggle bit set. | writer | Claim generator rule; this stage only reads. |
| 9451 | 16.6.6.2 | The Binary Data box of the embedded data assertion … | writer | Claim generator rule; this stage only reads. |
| 9464 | 16.6.7.1 | For privacy and reliability reasons, data referenced through a … | n/a | Cloud data is never retrieved. |
| 9473 | 16.6.7.1 | A cloud data assertion shall have a label of … | writer | Claim generator rule; this stage only reads. |
| 9475 | 16.6.7.1 | A cloud data assertion shall not refer to an … | writer | Claim generator rule; this stage only reads. |
| 9504 | 16.6.7.1 | Since the cloud data assertion only contains a reference … | writer | Claim generator rule; this stage only reads. |
| 9504 | 16.6.7.1 | Because that is required to be present, the optional … | writer | Claim generator rule; this stage only reads. |
| 9504 | 16.6.7.1 | Similarly, the optional `dc:format` field in the hashed external … | writer | Claim generator rule; this stage only reads. |
| 9551 | 16.6.8.1 | In this version, there now exists a category of … | writer | Claim generator rule; this stage only reads. |
| 9559 | 16.6.8.2 | A metadata assertion shall have either a label which … | done | .metadata labels and JSON content read (AssertionDecoder.Decode; C2paStoreTests.ReadsMetadata) |
| 9564 | 16.6.8.2 | Each metadata assertion shall contain a single JSON content … | done | .metadata labels and JSON content read (AssertionDecoder.Decode; C2paStoreTests.ReadsMetadata) |
| 9564 | 16.6.8.2 | The `@context` property within the JSON-LD object shall be … | done | .metadata labels and JSON content read (AssertionDecoder.Decode; C2paStoreTests.ReadsMetadata) |
| 9569 | 16.6.8.3 | Claim generators shall include in this assertion only the … | writer | Claim generator rule; this stage only reads. |
| 9679 | 16.7.1.3 | A certificate status assertion shall have a label of … | writer | Claim generator rule; this stage only reads. |
| 9681 | 16.7.1.3 | The certificate status assertion consists of a CBOR map … | writer | Claim generator rule; this stage only reads. |
| 9681 | 16.7.1.3 | As described in Section 13.5.2, “Certificate Revocation”, the claim … | writer | Claim generator rule; this stage only reads. |
| 9720 | 16.7.2.3 | A time stamp assertion shall have a label of … | writer | Claim generator rule; this stage only reads. |
| 9722 | 16.7.2.3 | The time stamp assertion consists of a CBOR map … | writer | Claim generator rule; this stage only reads. |
| 9722 | 16.7.2.3 | The key shall be the label of the C2PA … | writer | Claim generator rule; this stage only reads. |
| 9724 | 16.7.2.3 | The value for each `time-stamp-entry` shall be the same … | writer | Claim generator rule; this stage only reads. |
| 9724 | 16.7.2.3 | The `TimeStampResp` itself shall be obtained using the same … | writer | Claim generator rule; this stage only reads. |
| 9737 | 16.7.3.2 | A session keys assertion shall have a label of … | writer | Claim generator rule; this stage only reads. |
| 9739 | 16.7.3.2 | The session keys assertion consists of a CBOR map … | writer | Claim generator rule; this stage only reads. |
| 9749 | 16.7.3.2 | A COSE key that shall include a `kid` (key … | writer | Claim generator rule; this stage only reads. |
| 9765 | 16.7.3.2 | The payload of `Sig_structure` shall be the Signer’s end-entity … | writer | Claim generator rule; this stage only reads. |
| 9767 | 16.7.3.2 | Session keys are valid from their individual `createdAt` until … | writer | Claim generator rule; this stage only reads. |
| 9769 | 16.7.3.2 | The new session keys may have overlapping validity periods … | writer | Claim generator rule; this stage only reads. |
| 9866 | 16.8.1.1 | Any such reference shall be a hashed JUMBF URI … | writer | Claim generator rule; this stage only reads. |
| 9870 | 16.8.1.1 | If the `energy_kwh` field is present, it shall contain … | writer | Claim generator rule; this stage only reads. |
| 9870 | 16.8.1.1 | The `value` shall be a non-negative number representing the … | writer | Claim generator rule; this stage only reads. |
| 9872 | 16.8.1.1 | If the `carbon_kgco2e` field is present, it shall contain … | writer | Claim generator rule; this stage only reads. |
| 9872 | 16.8.1.1 | The `value` shall be a non-negative number representing gross … | writer | Claim generator rule; this stage only reads. |
| 9874 | 16.8.1.1 | If the `water_litres` field is present, it shall contain … | writer | Claim generator rule; this stage only reads. |
| 9874 | 16.8.1.1 | The `value` shall be a non-negative number representing water … | writer | Claim generator rule; this stage only reads. |
| 9876 | 16.8.1.1 | If present within the `energy_kwh`, `carbon_kgco2e`, or `water_litres` objects, … | writer | Claim generator rule; this stage only reads. |
| 9876 | 16.8.1.1 | Custom values shall use reverse-DNS namespacing (for example, com.example.fabrikam.direct-measurement). | writer | Claim generator rule; this stage only reads. |
| 9930 | 16.8.2.2 | The AI Disclosure assertion shall have a label of … | writer | Claim generator rule; this stage only reads. |
| 9932 | 16.8.2.2 | The value of the `modelType` field is an enumeration … | writer | Claim generator rule; this stage only reads. |
| 9932 | 16.8.2.2 | If present, the value of the `scientificDomain` field shall … | writer | Claim generator rule; this stage only reads. |
| 9932 | 16.8.2.2 | All other fields are optional, but if present, they … | writer | Claim generator rule; this stage only reads. |
| 10048 | 16.9.1.2 | Such custom map keys shall be namespaced using the … | writer | Claim generator rule; this stage only reads. |
| 10089 | 16.9.1.3 | Claim generators shall not include this field. | writer | Claim generator rule; this stage only reads. |
| 10167 | 16.9.1.4 | If a `dateTime` field is present, its value shall … | writer | Claim generator rule; this stage only reads. |
| 10183 | 16.9.1.7 | A `reviewRatings` shall not be present if a `dataSource` … | writer | Claim generator rule; this stage only reads. |
| 10185 | 16.9.1.7 | The `value` field of the `rating` object shall be … | writer | Claim generator rule; this stage only reads. |
| 10185 | 16.9.1.7 | If present, the `explanation` field shall contain a human-consumable … | writer | Claim generator rule; this stage only reads. |
| 10209 | 16.9.1.9 | As defined in Section 8.9, “Specifications of time in … | writer | Claim generator rule; this stage only reads. |
| 10211 | 16.9.1.9 | When both fields are present, the time value represented … | writer | Claim generator rule; this stage only reads. |
| 10227 | 16.9.1.10.2 | A localization dictionary shall consist of a single object, … | writer | Claim generator rule; this stage only reads. |
| 10227 | 16.9.1.10.2 | If the value that requires translation is not associated … | writer | Claim generator rule; this stage only reads. |
| 10227 | 16.9.1.10.2 | Array indexing notation (`[n]`, `n>=0`) shall be used where … | writer | Claim generator rule; this stage only reads. |
| 10310 | 16.9.2.2 | This field has been deprecated and shall no longer … | writer | Claim generator rule; this stage only reads. |
| 10315 | 16.9.2.2.1 | In addition, it shall contain one of the following … | writer | Claim generator rule; this stage only reads. |
| 10336 | 16.9.2.2.3 | Absolute times, sometimes referred to as "wall clock time", … | done | Range defaults are the caller’s to apply; C2paRange.Value keeps the range as stored |
| 10341 | 16.9.2.2.3 | If no `type` field is provided, the range shall … | done | Range defaults are the caller’s to apply; C2paRange.Value keeps the range as stored |
| 10341 | 16.9.2.2.3 | If no `start` field is provided, the range shall … | done | Range defaults are the caller’s to apply; C2paRange.Value keeps the range as stored |
| 10341 | 16.9.2.2.3 | If no `end` field is provided, the range shall … | done | Range defaults are the caller’s to apply; C2paRange.Value keeps the range as stored |
| 10345 | 16.9.2.2.3 | For `npt` time ranges (expressed via a `npt-time-map`): If … | done | Range defaults are the caller’s to apply; C2paRange.Value keeps the range as stored |
| 10347 | 16.9.2.2.3 | For `wallClock` time ranges (expressed via a `wall-clock-time-map`): The … | done | Range defaults are the caller’s to apply; C2paRange.Value keeps the range as stored |
| 10347 | 16.9.2.2.3 | At least one `start` or `end` field shall be … | done | Range defaults are the caller’s to apply; C2paRange.Value keeps the range as stored |
| 10354 | 16.9.2.2.4 | If no `start` is provided, the range shall start … | done | Range defaults are the caller’s to apply; C2paRange.Value keeps the range as stored |
| 10354 | 16.9.2.2.4 | If no `end` is provided, the range shall end … | done | Range defaults are the caller’s to apply; C2paRange.Value keeps the range as stored |
| 10354 | 16.9.2.2.4 | If neither is provided, the range shall represent the … | done | Range defaults are the caller’s to apply; C2paRange.Value keeps the range as stored |
| 10363 | 16.9.2.2.5 | If no `start` is provided, the range shall start … | done | Range defaults are the caller’s to apply; C2paRange.Value keeps the range as stored |
| 10363 | 16.9.2.2.5 | If no `end` is provided, the range shall end … | done | Range defaults are the caller’s to apply; C2paRange.Value keeps the range as stored |
| 10363 | 16.9.2.2.5 | If neither is provided, the range shall represent the … | done | Range defaults are the caller’s to apply; C2paRange.Value keeps the range as stored |
| 10374 | 16.9.2.2.6 | In such a case, the `identifier` shall be the … | writer | Claim generator rule; this stage only reads. |
| 10810 | A.2 | When embedding a C2PA Manifest into a multi-part asset … | writer | Claim generator rule; this stage only reads. |
| 10810 | A.2 | The active manifest of the primary part shall contain … | writer | Claim generator rule; this stage only reads. |
| 10818 | A.3.1 | The C2PA Manifest Store shall be embedded as the … | done | APP11 segments, contiguous and numbered; MPF first image only (ContentCredentialsLocator.Jpeg; C2paFileTests.FindsTheStoreInAJpeg) |
| 10820 | A.3.1 | Since a single marker segment in JPEG 1 cannot … | done | APP11 segments, contiguous and numbered; MPF first image only (ContentCredentialsLocator.Jpeg; C2paFileTests.FindsTheStoreInAJpeg) |
| 10820 | A.3.1 | When writing multiple segments, they shall be written in … | done | APP11 segments, contiguous and numbered; MPF first image only (ContentCredentialsLocator.Jpeg; C2paFileTests.FindsTheStoreInAJpeg) |
| 10822 | A.3.1 | The same method described above shall also be applied … | done | APP11 segments, contiguous and numbered; MPF first image only (ContentCredentialsLocator.Jpeg; C2paFileTests.FindsTheStoreInAJpeg) |
| 10824 | A.3.1 | For CIPA Multi-Picture Format (MPF) assets, the C2PA Manifest … | done | APP11 segments, contiguous and numbered; MPF first image only (ContentCredentialsLocator.Jpeg; C2paFileTests.FindsTheStoreInAJpeg) |
| 10829 | A.3.2 | The C2PA Manifest Store shall be embedded using an … | done | caBX before IDAT (ContentCredentialsLocator.Png; C2paFileTests.FindsTheStoreInAPng) |
| 10829 | A.3.2 | The `'caBX'` chunk shall precede the `'IDAT'` chunks. | done | caBX before IDAT (ContentCredentialsLocator.Png; C2paFileTests.FindsTheStoreInAPng) |
| 10836 | A.3.3 | The C2PA Manifest Store shall be embedded as the … | done | c2pa:manifest in metadata (SvgDocument.ReadContentCredentials; ContentCredentialsTests) |
| 10856 | A.3.4 | When TTML is carried as a timed-text track inside … | n/a | Format not read by this package. |
| 10860 | A.3.4 | The C2PA Manifest Store shall be embedded as the … | n/a | Format not read by this package. |
| 10860 | A.3.4 | A `xmlns:c2pa = "http://c2pa.org/manifest"` namespace declaration shall be added … | n/a | Format not read by this package. |
| 10862 | A.3.4 | The presence of a `c2pa:manifest` element within `tt:metadata` shall … | n/a | Format not read by this package. |
| 10889 | A.3.4 | A claim generator embedding a manifest in a standalone … | n/a | Format not read by this package. |
| 10889 | A.3.4 | The exclusion range shall span from the opening `&lt;c2pa:manifest>` … | n/a | Format not read by this package. |
| 10894 | A.3.5 | The C2PA Manifest Store shall be embedded into a … | n/a | Format not read by this package. |
| 10894 | A.3.5 | The GEOB’s `MIME type` field shall be present and … | n/a | Format not read by this package. |
| 10907 | A.3.6.1 | The C2PA Manifest Store shall be embedded as a … | n/a | Format not read by this package. |
| 10916 | A.3.6.1 | The data field of the `FF 7F` event shall … | n/a | Format not read by this package. |
| 10921 | A.3.6.1 | Only one `FF 7F` event with the C2PA extended … | n/a | Format not read by this package. |
| 10921 | A.3.6.1 | If more than one such event is encountered, the … | n/a | Format not read by this package. |
| 10923 | A.3.6.1 | The inserted `FF 7F` event shall use a delta-time … | n/a | Format not read by this package. |
| 10923 | A.3.6.1 | If the End of Track event (`FF 2F`) that … | n/a | Format not read by this package. |
| 10931 | A.3.6.2 | A validator shall locate the C2PA Manifest Store in … | n/a | Format not read by this package. |
| 10941 | A.3.6.2 | If no such event is found, the asset shall … | n/a | Format not read by this package. |
| 10947 | A.3.6.3 | A claim generator embedding a manifest in a Standard … | n/a | Format not read by this package. |
| 10954 | A.3.6.3 | The `FF 7F` status bytes, the variable-length `&lt;length>` field … | n/a | Format not read by this package. |
| 10967 | A.3.6.4 | The variable-length `&lt;length>` field of the `FF 7F` event … | n/a | Format not read by this package. |
| 10975 | A.3.6.5 | When a new C2PA Manifest Store of a different … | n/a | Format not read by this package. |
| 10977 | A.3.6.5 | Because the designated track is identified structurally (the sole … | n/a | Format not read by this package. |
| 10994 | A.3.7 | The C2PA Manifest Store shall be embedded in its … | n/a | Format not read by this package. |
| 11001 | A.3.8 | The C2PA Manifest Store shall be embedded into a … | done | Tag 0xCD41 (ContentCredentialsLocator.Tiff; C2paFileTests.FindsTheStoreInATiff) |
| 11006 | A.3.8 | Although TIFF supports the concept of multiple pages or … | done | One store: first or last IFD (14.5.2.7) (ContentCredentialsLocator.Tiff) |
| 11006 | A.3.8 | As such, the C2PA IFD Entry shall always be … | done | One store: first or last IFD (14.5.2.7) (ContentCredentialsLocator.Tiff) |
| 11006 | A.3.8 | If only one single main IFD is present, the … | done | One store: first or last IFD (14.5.2.7) (ContentCredentialsLocator.Tiff) |
| 11006 | A.3.8 | Otherwise, the C2PA IFD Entry shall be the only … | done | One store: first or last IFD (14.5.2.7) (ContentCredentialsLocator.Tiff) |
| 11019 | A.3.9 | The C2PA Manifest Store shall be embedded into a … | done | WebP: the one C2PA chunk of the RIFF, read wherever it is so that a changed file is reported (ContentCredentialsLocator.WebpFile; C2paFileTests.FindsTheStoreInAWebp). WAV and AVI are not read |
| 11019 | A.3.9 | For compatibility reasons, this C2PA chunk shall appear as … | done | WebP: the one C2PA chunk of the RIFF, read wherever it is so that a changed file is reported (ContentCredentialsLocator.WebpFile; C2paFileTests.FindsTheStoreInAWebp). WAV and AVI are not read |
| 11024 | A.3.10 | The C2PA Manifest Store shall be broken into chunks … | done | C2PA_GIF sub-blocks before the first image (ContentCredentialsLocator.Gif; C2paFileTests.FindsTheStoreInAGif) |
| 11040 | A.3.10 | This block shall be embedded after the header and … | done | C2PA_GIF sub-blocks before the first image (ContentCredentialsLocator.Gif; C2paFileTests.FindsTheStoreInAGif) |
| 11045 | A.3.11 | A JPEG XL file that uses the box structure … | done | One top-level jumb; brob and codestream do not count (ContentCredentialsLocator.Jxl; C2paFileTests.FindsTheStoreInAJpegXl) |
| 11045 | A.3.11 | The manifest store shall exist in its own top … | done | One top-level jumb; brob and codestream do not count (ContentCredentialsLocator.Jxl; C2paFileTests.FindsTheStoreInAJpegXl) |
| 11099 | A.3.13.1 | The C2PA Manifest Store shall be embedded as the … | n/a | Format not read by this package. |
| 11124 | A.3.13.3 | The `c2pa.hash.data` assertion shall reference the entire file with … | n/a | Format not read by this package. |
| 11147 | A.3.13.4 | Only one `C2PA` block shall be present per file. | n/a | Format not read by this package. |
| 11147 | A.3.13.4 | If more than one `C2PA` block is encountered, the … | n/a | Format not read by this package. |
| 11149 | A.3.13.4 | Manifest consumers shall ignore extension block types they do … | n/a | Format not read by this package. |
| 11162 | A.3.14.1 | The C2PA Manifest Store shall therefore be Base64-encoded (per … | n/a | Format not read by this package. |
| 11164 | A.3.14.1 | Only one `KeyValue` entry with a `key` of `c2pa:manifest` … | n/a | Format not read by this package. |
| 11164 | A.3.14.1 | If more than one such entry is encountered, the … | n/a | Format not read by this package. |
| 11169 | A.3.14.2 | A claim generator embedding a manifest in a Parquet … | n/a | Format not read by this package. |
| 11203 | A.3.15.1 | The C2PA Manifest Store shall be Base64-encoded (per RFC … | n/a | Format not read by this package. |
| 11205 | A.3.15.1 | Only one entry with a `key` of `c2pa:manifest` shall … | n/a | Format not read by this package. |
| 11205 | A.3.15.1 | If more than one such entry is encountered, the … | n/a | Format not read by this package. |
| 11210 | A.3.15.2 | A claim generator embedding a manifest in an ONNX … | n/a | Format not read by this package. |
| 11215 | A.3.15.3 | To embed a C2PA Manifest Store, a two-pass approach … | n/a | Format not read by this package. |
| 11239 | A.3.16.1 | The C2PA Manifest Store shall be Base64-encoded (per RFC … | n/a | Format not read by this package. |
| 11241 | A.3.16.1 | Only one `c2pa:manifest` key shall be present in the … | n/a | Format not read by this package. |
| 11241 | A.3.16.1 | If more than one is encountered, the asset shall … | n/a | Format not read by this package. |
| 11246 | A.3.16.2 | A claim generator embedding a manifest in a SafeTensors … | n/a | Format not read by this package. |
| 11251 | A.3.16.3 | To embed a C2PA Manifest Store, a two-pass approach … | n/a | Format not read by this package. |
| 11279 | A.3.17.1 | Formats with a defined record schema that cannot accommodate … | n/a | Format not read by this package. |
| 11279 | A.3.17.1 | Such formats shall use an external manifest covering the … | n/a | Format not read by this package. |
| 11281 | A.3.17.1 | Structured text documents — source code, configuration files, Markdown, … | n/a | Format not read by this package. |
| 11283 | A.3.17.1 | A file that carries checkpoints under this section shall … | n/a | Format not read by this package. |
| 11291 | A.3.17.2 | Each checkpoint shall be represented by exactly one sentinel … | n/a | Format not read by this package. |
| 11293 | A.3.17.2 | The sentinel line shall either reference the C2PA Manifest … | n/a | Format not read by this package. |
| 11293 | A.3.17.2 | A claim generator shall use one of the two … | n/a | Format not read by this package. |
| 11295 | A.3.17.2 | For plain-text files, the sentinel line shall be delimited … | n/a | Format not read by this package. |
| 11301 | A.3.17.2 | For JSONL files, where each line is required to … | n/a | Format not read by this package. |
| 11307 | A.3.17.2 | In both forms, `&lt;manifest-reference>` shall be one of: | n/a | Format not read by this package. |
| 11322 | A.3.17.3 | A claim generator creating a checkpoint shall include a … | n/a | Format not read by this package. |
| 11322 | A.3.17.3 | A checkpoint manifest shall not use a `c2pa.hash.data` assertion … | n/a | Format not read by this package. |
| 11345 | A.3.17.4 | Each checkpoint manifest shall reference the immediately preceding checkpoint … | n/a | Format not read by this package. |
| 11345 | A.3.17.4 | The first checkpoint in a file has no predecessor … | n/a | Format not read by this package. |
| 11355 | A.3.17.5.1 | Before writing, the claim generator shall choose the URI … | n/a | Format not read by this package. |
| 11367 | A.3.17.5.1 | The file shall not be modified again for the … | n/a | Format not read by this package. |
| 11388 | A.3.17.5.2 | The `sentinelLength` field shall not be present. | n/a | Format not read by this package. |
| 11392 | A.3.17.5.2 | The file shall not be modified again for the … | n/a | Format not read by this package. |
| 11506 | A.5.1 | All BMFF-based C2PA assets, whether they are timed (e.g., … | done | Top-level uuid box (ContentCredentialsLocator.Bmff; C2paFileTests.FindsTheStoreInABmffFile, AddsTheManifestsOfAnUpdateStore) |
| 11575 | A.5.1.2 | The `first_merkle_aux_offset` shall be set to the absolute file … | writer | Claim generator rule; this stage only reads. |
| 11575 | A.5.1.2 | If the file contains no such boxes it shall … | writer | Claim generator rule; this stage only reads. |
| 11582 | A.5.2 | A `ContentProvenanceBox` with box\_purpose set to `manifest` or `original` … | writer | Claim generator rule; this stage only reads. |
| 11586 | A.5.2 | It shall appear either before the first 'mdat' or … | writer | Claim generator rule; this stage only reads. |
| 11590 | A.5.2 | It shall appear before the first 'mdat' box. | writer | Claim generator rule; this stage only reads. |
| 11592 | A.5.2 | A `ContentProvenanceBox` with a `box_purpose` of `update` shall be … | writer | Claim generator rule; this stage only reads. |
| 11594 | A.5.2 | If a `ContentProvenanceBox` with a `box_purpose` of `'manifest'` is … | writer | Claim generator rule; this stage only reads. |
| 11599 | A.5.2 | For fragmented MP4 (fMP4) files, for each initialization segment … | writer | Claim generator rule; this stage only reads. |
| 11599 | A.5.2 | For fragmented MP4 (fMP4) streams that are live media … | writer | Claim generator rule; this stage only reads. |
| 11637 | A.5.3.1 | The portion of the manifest containing the BMFF Hash … | writer | Claim generator rule; this stage only reads. |
| 11642 | A.5.3.1.1 | If the manifest contains a non-leaf row of the … | done | BmffHash.Proofs and Blocks; BmffHashTests |
| 11642 | A.5.3.1.1 | If they exist, they shall follow the last `'mdat'` … | done | BmffHash.Proofs and Blocks; BmffHashTests |
| 11644 | A.5.3.1.1 | The hash used for a given leaf node in … | done | BmffHash.Proofs and Blocks; BmffHashTests |
| 11644 | A.5.3.1.1 | The `'mdat'` is divided into sizes defined by `'fixedBlockSize'` … | done | BmffHash.Proofs and Blocks; BmffHashTests |
| 11646 | A.5.3.1.1 | All such `ContentProvenanceBox` boxes shall meet the following requirements. | done | BmffHash.Proofs and Blocks; BmffHashTests |
| 11648 | A.5.3.1.1 | They shall be in the same sequence as the … | writer | Claim generator rule; this stage only reads. |
| 11650 | A.5.3.1.1 | They shall be grouped such that a single merkle … | writer | Claim generator rule; this stage only reads. |
| 11652 | A.5.3.1.1 | The `location` value in the first box shall be … | done | BmffHash.Proofs and Blocks; BmffHashTests |
| 11660 | A.5.3.1.2 | One `ContentProvenanceBox` box with `box_purpose` set to `'merkle'` as … | done | BmffHash.Fragments; fragments in separate files are not read; BmffHashTests.FragmentsAreProvedByTheirBoxes |
| 11662 | A.5.3.1.2 | The hash used for a given leaf node in … | done | BmffHash.Fragments; fragments in separate files are not read; BmffHashTests.FragmentsAreProvedByTheirBoxes |
| 11670 | A.5.3.1.2 | One `ContentProvenanceBox` box with `box_purpose` set to `'merkle'` as … | done | BmffHash.Fragments; fragments in separate files are not read; BmffHashTests.FragmentsAreProvedByTheirBoxes |
| 11672 | A.5.3.1.2 | The hash used for a given leaf node in … | done | BmffHash.Fragments; fragments in separate files are not read; BmffHashTests.FragmentsAreProvedByTheirBoxes |
| 11672 | A.5.3.1.2 | The hash shall not cover data excluded by the … | done | BmffHash.Fragments; fragments in separate files are not read; BmffHashTests.FragmentsAreProvedByTheirBoxes |
| 11676 | A.5.3.1.2 | If both forms are desirable, the second form shall … | writer | Claim generator rule; this stage only reads. |
| 11688 | A.5.3.1.4 | Regardless of how the asset is structured, the fields … | done | BmffHash.Proofs and Blocks; BmffHashTests |
| 11692 | A.5.3.1.4 | For an auxiliary `'uuid'` C2PA box, this value shall … | done | BmffHash.Proofs and Blocks; BmffHashTests |
| 11696 | A.5.3.1.4 | When `box_purpose` is `merkle`, this value shall contain raw … | done | BmffHash.Proofs and Blocks; BmffHashTests |
| 11696 | A.5.3.1.4 | If there are multiple auxiliary `'uuid'` C2PA boxes with … | done | BmffHash.Proofs and Blocks; BmffHashTests |
| 11749 | A.5.3.2 | For non-fragmented asset, the `localId` field in the `bmff-merkle-map` … | done | BmffHash.Proofs and Blocks; BmffHashTests |
| 11749 | A.5.3.2 | For fragmented asset, the `localId` field in the `bmff-merkle-map` … | done | BmffHash.Proofs and Blocks; BmffHashTests |
| 11754 | A.5.4 | As a result, such a server shall either hash … | writer | Claim generator rule; this stage only reads. |
| 11759 | A.5.5 | For all `c2pa.hash.bmff.v2` (deprecated) and `c2pa.hash.bmff.v3` assertions, the entries … | writer | Claim generator rule; this stage only reads. |
| 11761 | A.5.5 | The entire `'uuid'` C2PA box shall be excluded. (The … | writer | Claim generator rule; this stage only reads. |
| 11770 | A.5.5 | The entire `'mfra'` box shall be excluded. | writer | Claim generator rule; this stage only reads. |
| 11779 | A.5.5 | For all `c2pa.hash.bmff.v2` (deprecated) and `c2pa.hash.bmff.v3` assertions where the … | writer | Claim generator rule; this stage only reads. |
| 11791 | A.5.5 | As indicated in the CDDL Definition above, a relative … | done | BmffHash.Proofs and Blocks; BmffHashTests |
| 11796 | A.5.6 | Timed-media streams that are neither audio nor video, such … | writer | Claim generator rule; this stage only reads. |
| 11801 | A.5.7 | Externally referenced content declared inside BMFF boxes, such as … | writer | Claim generator rule; this stage only reads. |
| 12727 | Appendix | The `c2pa.metadata` assertion shall only contain the subset of … | writer | Claim generator rule; this stage only reads. |
| 12732 | Appendix | In either case, they shall be serialized according to … | writer | Claim generator rule; this stage only reads. |
| 14605 | G.5.1 | Consumers shall treat the key-value | done | Key-value pairs kept as stored (C2paAssertion.Value) |
| 15843 | G.7.1 | Claim generators shall not include this field. | writer | Claim generator rule; this stage only reads. |
| 16031 | G.8.2 | "manifestId" => tstr, ; shall be as described in … | writer | Claim generator rule; this stage only reads. |
