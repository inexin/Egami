using Egami.Quantization;

namespace Egami.Formats;

/// <summary>A reader that can give a file's palette indices, for <see cref="IndexedImage.Load(Stream, EgamiContext?, ReaderOptions?)"/>.</summary>
internal interface IIndexedFormatReader
{
    /// <summary>Decodes the indices, or throws <see cref="NotSupportedException"/> when this image has none.</summary>
    IndexedImage ReadIndexed(EgamiInput input, ReaderOptions options);
}

/// <summary>A reader that can also give every frame's indices, for <see cref="IndexedAnimation.Load(Stream, EgamiContext?, ReaderOptions?)"/>.</summary>
internal interface IIndexedAnimationReader : IIndexedFormatReader
{
    /// <summary>Decodes every frame's indices, or throws <see cref="NotSupportedException"/> when this image has none.</summary>
    IndexedAnimation ReadIndexedAnimation(EgamiInput input, ReaderOptions options);
}
