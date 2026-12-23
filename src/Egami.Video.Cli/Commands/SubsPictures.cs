using System.Buffers.Binary;
using System.Text.Json;

using Egami.Video.Cli.Host;
using Egami.Video.Containers;
using Egami.Video.Subtitles;

namespace Egami.Video.Cli.Commands;

/// <summary>
/// What <c>egami-video subs extract</c> writes for picture subtitles: a PNG file for each picture with a JSON list of their
/// times and places, or, for Blu-ray subtitles, a <c>.sup</c> file of the packets as they are.
/// </summary>
internal static class SubsPictures
{
    /// <summary>
    /// Writes the pictures as <c>{basePath}-0001.png</c> and on, a second picture of one subtitle as <c>-0001-2.png</c>, and
    /// <c>{basePath}.json</c>.
    /// </summary>
    public static List<string> WritePng(VideoSession session, PictureSubtitles subtitles, string basePath)
    {
        List<string> written = [];
        using MemoryStream json = new();
        using (Utf8JsonWriter writer = new(json, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteString("codec", subtitles.CodecId);
            writer.WriteString("language", subtitles.Language);
            writer.WriteNumber("width", subtitles.Canvas.Width);
            writer.WriteNumber("height", subtitles.Canvas.Height);
            writer.WriteStartArray("subtitles");
            for (int i = 0; i < subtitles.Cues.Count; i++)
            {
                session.Cancellation.ThrowIfCancellationRequested();
                PictureSubtitleCue cue = subtitles.Cues[i];
                writer.WriteStartObject();
                writer.WriteNumber("start", Math.Round(cue.Start.Seconds, 6));
                writer.WriteNumber("end", Math.Round(cue.End.Seconds, 6));
                writer.WriteBoolean("forced", cue.Forced);
                writer.WriteStartArray("pictures");
                IReadOnlyList<SubtitlePicture> pictures = subtitles.Decode(i);
                try
                {
                    for (int p = 0; p < pictures.Count; p++)
                    {
                        SubtitlePicture picture = pictures[p];
                        string path = $"{basePath}-{i + 1:0000}{(p > 0 ? $"-{p + 1}" : string.Empty)}.png";
                        MediaIO.Write(session, path, stream => picture.Pixels.Save(stream, "png"));
                        written.Add(path);
                        writer.WriteStartObject();
                        writer.WriteString("file", Path.GetFileName(path));
                        writer.WriteNumber("x", picture.Position.X);
                        writer.WriteNumber("y", picture.Position.Y);
                        writer.WriteNumber("width", picture.Pixels.Width);
                        writer.WriteNumber("height", picture.Pixels.Height);
                        writer.WriteEndObject();
                    }
                }
                finally
                {
                    foreach (SubtitlePicture picture in pictures)
                    {
                        picture.Dispose();
                    }
                }

                writer.WriteEndArray();
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        string list = basePath + ".json";
        MediaIO.Write(session, list, stream => stream.Write(json.GetBuffer().AsSpan(0, (int)json.Length)));
        written.Add(list);
        return written;
    }

    /// <summary>
    /// Writes a Blu-ray subtitle track as a <c>.sup</c> file: each segment of its packets after "PG", the packet's time on the
    /// 90 kHz clock and a decoding time of 0.
    /// </summary>
    public static void WriteSup(VideoSession session, IDemuxer demuxer, TrackInfo track, string path, string display)
    {
        MediaIO.Write(session, path, stream =>
        {
            Span<byte> header = stackalloc byte[10];
            header[0] = (byte)'P';
            header[1] = (byte)'G';
            bool any = false, cut = false;
            while (demuxer.ReadPacket() is { } packet)
            {
                using (packet)
                {
                    session.Cancellation.ThrowIfCancellationRequested();
                    if (packet.TrackNumber != track.Number)
                    {
                        continue;
                    }

                    BinaryPrimitives.WriteUInt32BigEndian(header[2..], (uint)Math.Clamp(Math.Round(packet.Timestamp.Seconds * 90_000), 0, uint.MaxValue));
                    ReadOnlySpan<byte> data = packet.Data.Span;
                    while (data.Length >= 3 && 3 + BinaryPrimitives.ReadUInt16BigEndian(data[1..]) is int size && size <= data.Length)
                    {
                        stream.Write(header);
                        stream.Write(data[..size]);
                        data = data[size..];
                        any = true;
                    }

                    cut |= data.Length > 0;
                }
            }

            if (!any)
            {
                throw new InvalidDataException($"{display}: track {track.Number} holds no subtitles.");
            }

            if (cut)
            {
                session.Warn($"{display}: track {track.Number} has packets cut inside a segment; those parts are left out.");
            }
        });
    }
}
