using System;
using System.IO;

using Egami.Formats.Extended.MacGraphics;
using Egami.Formats.Extended.QuickDraw;

namespace Egami.Formats.Extended.Pict;

/// <summary>
/// Records the drawing calls made on a <see cref="QuickDrawPort"/> as a PICT version 2 picture (<c>OpenPicture</c> …
/// <c>ClosePicture</c>), the opcodes the chosen QuickDraw writes. The pen is hidden while a picture is open, so
/// nothing reaches the canvas unless <see cref="QuickDrawPort.ShowPen"/> is called; a pen hidden once more (an open region
/// recording) records nothing but comments. A port records one picture at a time.
/// </summary>
/// <remarks>
/// The picture is held in memory while it is recorded and may grow to the canvas's budget (256 MiB), past which a
/// drawing call throws <see cref="LimitExceededException"/>. Load the result as a raster with
/// <c>Raster.Load&lt;Rgba8&gt;(bytes, PictFormat.Info)</c>.
/// </remarks>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/FormatsExtended.cs" region="pict-record"/>
/// </example>
public sealed class PictureRecorder : IDisposable
{
    private readonly QuickDrawPort port;
    private PictureRecording? recording;

    private PictureRecorder(QuickDrawPort port, PictureRecording recording)
    {
        this.port = port;
        this.recording = recording;
    }

    /// <summary>Opens a picture of a frame on a port (<c>OpenPicture</c>): version 2, with the version −1 header.</summary>
    /// <param name="port">The port whose calls are recorded.</param>
    /// <param name="frame">The picture's frame, in the port's local coordinates.</param>
    /// <returns>The recorder.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="port"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The frame is outside −32,768 to 32,767.</exception>
    /// <exception cref="InvalidOperationException">A picture is already open on the port.</exception>
    public static PictureRecorder Open(QuickDrawPort port, Rect frame)
    {
        ArgumentNullException.ThrowIfNull(port);
        return new PictureRecorder(port, PictureRecording.OpenPicture(port.Engine, QuickDrawPort.ToMac(frame)));
    }

    /// <summary>
    /// Opens a picture of a source rectangle at a resolution (<c>OpenCPicture</c>): the extended version 2 header, the
    /// frame the rectangle at 72 dpi.
    /// </summary>
    /// <param name="port">The port whose calls are recorded.</param>
    /// <param name="sourceRect">The area recorded, in the port's local coordinates.</param>
    /// <param name="horizontalResolution">Dots per inch across, 1 to 32,767.</param>
    /// <param name="verticalResolution">Dots per inch down, 1 to 32,767.</param>
    /// <returns>The recorder.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="port"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The rectangle is outside −32,768 to 32,767, or a resolution is outside 1 to 32,767.</exception>
    /// <exception cref="InvalidOperationException">A picture is already open on the port.</exception>
    public static PictureRecorder OpenWithResolution(QuickDrawPort port, Rect sourceRect, double horizontalResolution = 72, double verticalResolution = 72)
    {
        ArgumentNullException.ThrowIfNull(port);
        Check(horizontalResolution, nameof(horizontalResolution));
        Check(verticalResolution, nameof(verticalResolution));
        return new PictureRecorder(port, PictureRecording.OpenCPicture(port.Engine, QuickDrawPort.ToMac(sourceRect), horizontalResolution, verticalResolution));

        static void Check(double dpi, string name)
        {
            if (!(dpi >= 1 && dpi <= short.MaxValue))
            {
                throw new ArgumentOutOfRangeException(name, dpi, "A resolution is 1 to 32,767 dots per inch.");
            }
        }
    }

    /// <summary>Gets a value indicating whether the picture is still open.</summary>
    public bool IsOpen => recording is not null;

    /// <summary>Ends the recording (<c>ClosePicture</c>), shows the pen again and returns the picture.</summary>
    /// <param name="fileHeader">Whether to put the 512-byte application header of a <c>.pict</c> file in front.</param>
    /// <returns>The picture's bytes.</returns>
    /// <exception cref="InvalidOperationException">The picture is closed already.</exception>
    public byte[] Close(bool fileHeader = false)
    {
        PictureRecording open = recording ?? throw new InvalidOperationException("The picture is closed.");
        byte[] picture = open.ClosePicture();
        recording = null;
        return fileHeader ? [.. new byte[PictHeader.FileHeaderSize], .. picture] : picture;
    }

    /// <summary>Ends the recording as <see cref="Close(bool)"/> does and writes the picture to a stream.</summary>
    /// <param name="output">Where the picture goes.</param>
    /// <param name="fileHeader">Whether to start with the 512-byte application header of a <c>.pict</c> file.</param>
    /// <exception cref="ArgumentNullException"><paramref name="output"/> is null.</exception>
    /// <exception cref="InvalidOperationException">The picture is closed already.</exception>
    public void Close(Stream output, bool fileHeader = true)
    {
        ArgumentNullException.ThrowIfNull(output);
        output.Write(Close(fileHeader));
    }

    /// <summary>Abandons a picture that is still open: the pen is shown again and nothing is kept. Does nothing once closed.</summary>
    public void Dispose()
    {
        if (recording is not null)
        {
            recording.Abandon();
            recording = null;
        }
    }
}
