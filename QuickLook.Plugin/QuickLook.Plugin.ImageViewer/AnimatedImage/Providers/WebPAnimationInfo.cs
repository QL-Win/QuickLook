// Copyright © 2017-2026 QL-Win Contributors
//
// This file is part of QuickLook program.
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.
//
// This program is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
// GNU General Public License for more details.
//
// You should have received a copy of the GNU General Public License
// along with this program.  If not, see <http://www.gnu.org/licenses/>.

using System;
using System.IO;

namespace QuickLook.Plugin.ImageViewer.AnimatedImage.Providers;

internal enum WebPAnimationInspectionStatus
{
    NotAnimated,
    Animated,
    Invalid
}

internal sealed class WebPAnimationInfo
{
    public int Width { get; set; }

    public int Height { get; set; }

    public int FrameCount { get; set; }

    public bool HasAlpha { get; set; }

    public long FirstFrameOffset { get; set; }

    public long FirstFrameLength { get; set; }
}

/// <summary>
/// Reads only the WebP container metadata needed to decide whether an animation is safe to decode.
/// Image data is deliberately skipped so a malformed file cannot allocate frame-sized buffers here.
/// </summary>
internal static class WebPAnimationInspector
{
    private const byte AnimationFlag = 0x02;
    private const byte AlphaFlag = 0x10;
    private const int RiffHeaderSize = 12;
    private const int ChunkHeaderSize = 8;
    private const int Vp8xPayloadSize = 10;
    private const int AnimPayloadSize = 6;
    private const int AnmfHeaderSize = 16;
    private const int MaxOtherChunkCount = 64;

    public static WebPAnimationInspectionStatus Inspect(
        Stream stream,
        int maxFrameCount,
        out WebPAnimationInfo info,
        out string error)
    {
        info = new WebPAnimationInfo();
        error = null;

        long riffEnd;
        long position;

        try
        {
            // Only a container whose first chunk is VP8X with the animation flag can be animated.
            // Everything else goes to the static decoder unchanged, which tolerates quirks rejected here.
            if (!ReadAnimatedCanvas(stream, info, out riffEnd, out position))
                return WebPAnimationInspectionStatus.NotAnimated;
        }
        catch (Exception e) when (IsReadError(e))
        {
            return WebPAnimationInspectionStatus.NotAnimated;
        }

        try
        {
            ReadFrames(stream, maxFrameCount, info, riffEnd, position);
            return WebPAnimationInspectionStatus.Animated;
        }
        catch (Exception e) when (e is InvalidDataException || IsReadError(e))
        {
            error = e.Message;
            return WebPAnimationInspectionStatus.Invalid;
        }
    }

    /// <summary>
    /// Copies the canvas header and the first ANMF chunk into a one-frame animated WebP,
    /// so a static preview decodes a single frame instead of the whole animation.
    /// </summary>
    public static byte[] ReadFirstFrame(Stream stream, WebPAnimationInfo info, long maxFrameBytes)
    {
        if (info.FirstFrameLength <= 0 || info.FirstFrameLength > maxFrameBytes)
            return null;

        const int prefixSize = RiffHeaderSize + ChunkHeaderSize + Vp8xPayloadSize + ChunkHeaderSize + AnimPayloadSize;
        var data = new byte[prefixSize + info.FirstFrameLength];

        WriteFourCc(data, 0, "RIFF");
        WriteUInt32LittleEndian(data, 4, (uint)(data.Length - 8));
        WriteFourCc(data, 8, "WEBP");
        WriteFourCc(data, 12, "VP8X");
        WriteUInt32LittleEndian(data, 16, Vp8xPayloadSize);
        data[20] = (byte)(AnimationFlag | (info.HasAlpha ? AlphaFlag : 0));
        WriteUInt24LittleEndian(data, 24, info.Width - 1);
        WriteUInt24LittleEndian(data, 27, info.Height - 1);
        WriteFourCc(data, 30, "ANIM");
        WriteUInt32LittleEndian(data, 34, AnimPayloadSize);

        stream.Position = info.FirstFrameOffset;
        ReadExactly(stream, data, prefixSize, (int)info.FirstFrameLength);

        return IsFourCc(data, prefixSize, "ANMF") ? data : null;
    }

    private static bool ReadAnimatedCanvas(
        Stream stream,
        WebPAnimationInfo info,
        out long riffEnd,
        out long position)
    {
        riffEnd = 0;
        position = 0;

        const int headerSize = RiffHeaderSize + ChunkHeaderSize + Vp8xPayloadSize;
        if (stream.Length < headerSize)
            return false;

        var header = new byte[headerSize];
        stream.Position = 0;
        ReadExactly(stream, header, 0, headerSize);

        if (!IsFourCc(header, 0, "RIFF") || !IsFourCc(header, 8, "WEBP") || !IsFourCc(header, 12, "VP8X"))
            return false;

        var vp8xSize = BitConverter.ToUInt32(header, 16);
        var flags = header[20];
        if (vp8xSize < Vp8xPayloadSize || (flags & AnimationFlag) == 0)
            return false;

        info.HasAlpha = (flags & AlphaFlag) != 0;
        info.Width = ReadUInt24LittleEndian(header, 24) + 1;
        info.Height = ReadUInt24LittleEndian(header, 27) + 1;

        riffEnd = 8L + BitConverter.ToUInt32(header, 4);
        position = RiffHeaderSize + ChunkHeaderSize + vp8xSize + (vp8xSize & 1);
        return true;
    }

    private static void ReadFrames(
        Stream stream,
        int maxFrameCount,
        WebPAnimationInfo info,
        long riffEnd,
        long position)
    {
        var end = Math.Min(riffEnd, stream.Length);
        var chunkHeader = new byte[AnmfHeaderSize];
        var hasAnimChunk = false;
        var otherChunkCount = 0;

        while (position + ChunkHeaderSize <= end)
        {
            stream.Position = position;
            ReadExactly(stream, chunkHeader, 0, ChunkHeaderSize);

            var chunkSize = BitConverter.ToUInt32(chunkHeader, 4);
            var dataStart = position + ChunkHeaderSize;
            var nextPosition = dataStart + chunkSize + (chunkSize & 1);

            if (nextPosition > end)
                throw new InvalidDataException("WebP chunk extends past the end of the container");

            if (IsFourCc(chunkHeader, 0, "ANMF"))
            {
                if (chunkSize < AnmfHeaderSize)
                    throw new InvalidDataException("ANMF chunk is too small");

                if (info.FrameCount >= maxFrameCount)
                    throw new InvalidDataException($"Animation has more than {maxFrameCount} frames");

                ReadExactly(stream, chunkHeader, 0, 12);

                var frameX = ReadUInt24LittleEndian(chunkHeader, 0) * 2L;
                var frameY = ReadUInt24LittleEndian(chunkHeader, 3) * 2L;
                var frameWidth = ReadUInt24LittleEndian(chunkHeader, 6) + 1L;
                var frameHeight = ReadUInt24LittleEndian(chunkHeader, 9) + 1L;

                if (frameX + frameWidth > info.Width || frameY + frameHeight > info.Height)
                    throw new InvalidDataException("Animation frame lies outside the WebP canvas");

                if (info.FrameCount == 0)
                {
                    info.FirstFrameOffset = position;
                    info.FirstFrameLength = nextPosition - position;
                }

                info.FrameCount++;

                if (!hasAnimChunk)
                    throw new InvalidDataException("ANMF chunk appears before the ANIM chunk");
            }
            else if (IsFourCc(chunkHeader, 0, "ANIM"))
            {
                if (chunkSize < AnimPayloadSize)
                    throw new InvalidDataException("ANIM chunk is too small");

                hasAnimChunk = true;
            }
            else if (IsFourCc(chunkHeader, 0, "VP8X"))
            {
                throw new InvalidDataException("WebP container has more than one VP8X chunk");
            }
            else if (++otherChunkCount > MaxOtherChunkCount)
            {
                throw new InvalidDataException($"WebP container has more than {MaxOtherChunkCount} non-frame chunks");
            }

            position = nextPosition;
        }

        if (riffEnd > stream.Length)
            throw new InvalidDataException("WebP container is truncated");

        if (info.FrameCount == 0)
            throw new InvalidDataException("Animated WebP has no frames");
    }

    private static bool IsReadError(Exception e)
    {
        return e is IOException || e is UnauthorizedAccessException || e is ArgumentException;
    }

    private static void ReadExactly(Stream stream, byte[] buffer, int offset, int count)
    {
        var end = offset + count;

        while (offset < end)
        {
            var read = stream.Read(buffer, offset, end - offset);
            if (read == 0)
                throw new EndOfStreamException("WebP data ended unexpectedly");

            offset += read;
        }
    }

    private static bool IsFourCc(byte[] buffer, int offset, string value)
    {
        return buffer[offset] == value[0]
            && buffer[offset + 1] == value[1]
            && buffer[offset + 2] == value[2]
            && buffer[offset + 3] == value[3];
    }

    private static int ReadUInt24LittleEndian(byte[] buffer, int offset)
    {
        return buffer[offset]
            | (buffer[offset + 1] << 8)
            | (buffer[offset + 2] << 16);
    }

    private static void WriteFourCc(byte[] buffer, int offset, string value)
    {
        for (var i = 0; i < 4; i++)
            buffer[offset + i] = (byte)value[i];
    }

    private static void WriteUInt24LittleEndian(byte[] buffer, int offset, int value)
    {
        buffer[offset] = (byte)value;
        buffer[offset + 1] = (byte)(value >> 8);
        buffer[offset + 2] = (byte)(value >> 16);
    }

    private static void WriteUInt32LittleEndian(byte[] buffer, int offset, uint value)
    {
        buffer[offset] = (byte)value;
        buffer[offset + 1] = (byte)(value >> 8);
        buffer[offset + 2] = (byte)(value >> 16);
        buffer[offset + 3] = (byte)(value >> 24);
    }
}
