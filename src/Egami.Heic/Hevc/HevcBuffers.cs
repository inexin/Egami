using System.Runtime.CompilerServices;

namespace Egami.Heic.Hevc;

// Small local buffers of the decoder's hot methods. A method with a loop and a stackalloc is compiled once, fully optimized:
// it gets no on-stack replacement and no profile-guided second compilation. An inline array is an ordinary local.

[InlineArray(2)]
internal struct HevcBuffer2<T>
{
    private T _first;
}

[InlineArray(3)]
internal struct HevcBuffer3<T>
{
    private T _first;
}

[InlineArray(4)]
internal struct HevcBuffer4<T>
{
    private T _first;
}

[InlineArray(5)]
internal struct HevcBuffer5<T>
{
    private T _first;
}

[InlineArray(16)]
internal struct HevcBuffer16<T>
{
    private T _first;
}

[InlineArray(32)]
internal struct HevcBuffer32<T>
{
    private T _first;
}

[InlineArray(64)]
internal struct HevcBuffer64<T>
{
    private T _first;
}

[InlineArray(1024)]
internal struct HevcBuffer1024<T>
{
    private T _first;
}
