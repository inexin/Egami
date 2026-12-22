# Classic QuickTime

Internal source compiled into Egami.Formats.Extended (PICT and QTIF stills) and Egami.Video (movies), so both decode the
same way. Add it to a package with `<Compile Include="..\Shared\QuickTime\*.cs" ... />`; it depends on nothing but .NET.

The decoders write into a canvas (`IQuickTimeCanvas`). A still decodes into a blank canvas. Video keeps the canvas from
frame to frame: what a delta frame skips stays as it was. Graphics keeps its palette indices instead, in buffers the caller
owns. A `CinepakDecoder` holds the codebooks, which carry over from frame to frame.
