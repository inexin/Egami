# Sony ARW6: SMPTE RDD 34 checklist

Every section of SMPTE RDD 34:2015 (LLVC, 32 pages) that `SonyLlvc.cs` uses or leaves out, checked against the pages of the
PDF, figures and tables included. Status: done (in the code, with a test), pending (the decoder needs to know how Sony's
files differ first) or not used.

| Section | What it says | In Egami | Test | Status |
| --- | --- | --- | --- | --- |
| 4 | Codec overview and block diagram | | | not used |
| 5.1, Table 5.1 | Picture_info: HS, VS, BBD, NC, NW, NP. Sony puts it in a tile's first 16-byte word | `ReadHeader` | `ADamagedTileReadsAsBlackAndTheOthersDecode` | done |
| 5.2 to 5.4, Tables 5.2 and 5.3 | Transmission unit and coding unit headers. Sony has its own group, stream and index layout instead | `ReadHeader`, `ReadIndex` | `ALosslessTileRoundTrips` | not used |
| 6.1 | Order of decoding. Sony orders by stream, then half unit, then band (HL, LH, HH) | `DecodeHalf` | `ALosslessTileRoundTrips` | done |
| 6.2 | Lines are read in sets of four coefficients; values past the line are discarded | `DecodeLine` | `RandomLinesRoundTrip` | done |
| 6.3, 6.3.1, 6.3.2 | Parameters and their initial values | `DecodeLine` | `DecodesTheExampleOfFigure69` | done |
| 6.3.3, Figure 6.6 | Bit depth (DPT) codes and the zero runs. Sony: a zero set at depth 0 also starts a run | `Depth` | `DecodesTheExampleOfFigure69`, `ARunCanEndAtEveryPosition` | done |
| 6.3.4, Figure 6.7 | A sign bit for each value that is not zero | `Signs` | `DecodesTheExampleOfFigure69` | done |
| 6.3.5, Figure 6.8 | Four values of DPT bits each | `DecodeLine` | `RandomLinesRoundTrip` | done |
| 6.3.6, Figure 6.9 | Worked example, 32 values | | `DecodesTheExampleOfFigure69` | done |
| 6.4 | Dequantiser. Sony replaces the plain shift with ((2|q| + 1) << (QI - 1)) - (|q| & 1) | `Dequantise` | `DequantisesAsSonyDoes`, `QuantisedBandsAreDequantised` | done |
| 6.5, Figures 6.10 to 6.13 | Two-step 5/3 lifting with symmetric extension | `LiftAcross`, `LiftAlong` | `LiftingInPlaceUndoesTheForwardTransform` | done |
| 6.5, 6.6, Figures 6.10 and 6.14 | Three levels in two dimensions, vertical before horizontal. Sony shifts each level's phase with the tile's first-half shift | `Inverse`, `Phases` | `ALosslessTileRoundTrips` | done |
| 6.7 | Which coding units make each component of 4:2:2 and 4:4:4 video | | | not used |
| 7, Annexes | RTP packets and bibliography | | | not used |

## Where the RDD's text and figures disagree

- Figure 6.5 starts DPTe at 1. That would end a line after its second set; the example of Figure 6.9 starts it at 0.
- Figure 6.7 tests "ABTv", a name the RDD defines nowhere; it is ABSv of Figure 6.8.
- A set's signs are read after the next set's depth (Figures 6.4 and 6.9), not right after its own values.
- The RDD does not say in which order the bits of a 128-bit word are read. The decoder takes the first byte's most
  significant bit first.
