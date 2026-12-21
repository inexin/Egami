using System;
using System.IO;
using System.Threading;

using Egami.Formats.Extended.QuickDraw;

namespace Egami.Formats.Extended.Pict;

/// <summary>Playing pictures into a <see cref="QuickDrawPort"/>.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/FormatsExtended.cs" region="pict-record"/>
/// </example>
public static class PictPortExtensions
{
    /// <summary>
    /// Plays a picture into a port, its frame mapped to a rectangle, as <c>DrawPicture</c> does. The port's pen, colors,
    /// patterns, text and clip come back unchanged afterwards. The picture starts from <c>DrawPicture</c>'s defaults and
    /// draws only inside its own clip and the port's. A picture drawn into a port that is recording is recorded.
    /// </summary>
    /// <param name="port">The port drawn into.</param>
    /// <param name="picture">A picture, bare or with a <c>.pict</c> file's 512-byte header.</param>
    /// <param name="destination">Where the picture's frame goes, in local coordinates; null for the whole port.</param>
    /// <param name="cancellationToken">Cancels playback between opcodes.</param>
    /// <exception cref="ArgumentNullException"><paramref name="port"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The destination is outside −32,768 to 32,767.</exception>
    /// <exception cref="CorruptDataException">The picture is truncated or damaged.</exception>
    /// <exception cref="NotSupportedException">The picture uses a feature this reader does not play.</exception>
    /// <exception cref="LimitExceededException">The picture asks for more memory than the port's budget.</exception>
    public static void DrawPicture(this QuickDrawPort port, ReadOnlyMemory<byte> picture, Rect? destination = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(port);
        MacGraphics.MacRect to = QuickDrawPort.ToMac(destination ?? port.PortRect);
        byte[] data = picture.ToArray();
        try
        {
            try
            {
                PictHeader.ReadInfo(new MemoryStream(data, writable: false));          // a header that is no picture's is corrupt data
            }
            catch (NotSupportedException e)
            {
                throw new CorruptDataException("PICT", -1, e.Message, e);
            }

            port.Engine.DrawPicture(data, to, null, cancellationToken);
        }
        catch (Exception e) when (e is EndOfStreamException or InvalidDataException)
        {
            throw new CorruptDataException("PICT", -1, e.Message, e);
        }
    }
}
