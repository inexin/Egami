namespace Egami.Fonts.TeX;

/// <summary>A font a <see cref="VirtualFont"/> takes its characters from, as its file declares it.</summary>
/// <param name="Number">The number the character packets choose the font by.</param>
/// <param name="Checksum">The check sum its TFM file should have, or zero.</param>
/// <param name="Scale">The size to use it at, relative to the virtual font's design size.</param>
/// <param name="DesignSize">Its design size in TeX points.</param>
/// <param name="Area">Its directory, usually empty. The bytes are read as Latin-1.</param>
/// <param name="Name">Its name, without an extension. The bytes are read as Latin-1.</param>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/Text.cs" region="tex-virtual-font"/>
/// </example>
public sealed record VirtualFontReference(int Number, uint Checksum, TexFixWord Scale, TexFixWord DesignSize, string Area, string Name);

/// <summary>One character of a <see cref="VirtualFont"/>.</summary>
/// <param name="Code">The character code.</param>
/// <param name="Width">The advance width, relative to the design size, as the file states it.</param>
/// <param name="Packet">
/// The DVI commands that draw the character, for <see cref="DviCommandReader"/>. Loading has removed what a packet may not
/// hold and balanced <c>push</c> and <c>pop</c>. Distances are relative to the virtual font's design size, as
/// <see cref="TexFixWord"/> numbers. The first font of <see cref="VirtualFont.Fonts"/> is current at the start, the
/// distances <c>w</c>, <c>x</c>, <c>y</c> and <c>z</c> are zero, and the position and the current font are restored
/// afterwards.
/// </param>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/Text.cs" region="tex-virtual-font"/>
/// </example>
public readonly record struct VirtualCharacter(int Code, TexFixWord Width, ReadOnlyMemory<byte> Packet);
