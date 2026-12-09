// Path-UP Audio Metadata 1.4.2 | Frantisek Zustin, Path-UP s.r.o.
// SPDX-License-Identifier: GPL-3.0-or-later
// Build: MSBuild, .NET Framework 4.6.2, NAudio 2.2.1.
// Usage: QuickLook.WaveformWorker.exe <audio-path>; binary peak envelope to stdout.
// Invoked only by the VideoViewer plugin. No UI or audio output.
using NAudio.Wave;
using System;
using System.Diagnostics;
using System.IO;

namespace QuickLook.WaveformWorker
{
    internal static class Program
    {
        // ######## Main ########
        // Input: one file path. Output: 240 float32 peaks on stdout, or nonzero exit.
        [MTAThread]
        private static int Main(string[] args)
        {
            if (args.Length != 1) return 1;
            try
            {
                var peaks = ReadWaveform(args[0]);
                if (peaks == null) return 2;
                using (var writer = new BinaryWriter(Console.OpenStandardOutput()))
                {
                    foreach (float peak in peaks) writer.Write(peak);
                }
                return 0;
            }
            catch (Exception)
            {
                return 3;
            }
        }

        // ######## ReadWaveform ########
        // Input: audio path. Output: full-file peak envelope or null.
        // Memory is constant: 240 bins + 64 KiB PCM buffer. No audio playback from this reader.
        private static float[] ReadWaveform(string path)
        {
            const int bins = 240;
            const long maximumDecodedBytes = 256L * 1024 * 1024;
            if (new FileInfo(path).Length > maximumDecodedBytes) return null;
            var watch = Stopwatch.StartNew();
            using (var reader = new MediaFoundationReader(path))
            {
                var format = reader.WaveFormat;
                if (format.Encoding != WaveFormatEncoding.Pcm || format.BitsPerSample != 16 || format.Channels < 1 || format.BlockAlign != format.Channels * 2 || format.BlockAlign > 65536) return null;
                if (reader.TotalTime.TotalMinutes > 20 || reader.Length <= 0 || reader.Length > maximumDecodedBytes) return null;
                long expectedFrames = Math.Max(1, reader.Length / format.BlockAlign);
                var peaks = new float[bins];
                var buffer = new byte[65536 - 65536 % format.BlockAlign];
                long frame = 0;
                while (true)
                {
                    if (watch.Elapsed.TotalSeconds > 8 || frame * format.BlockAlign > maximumDecodedBytes) return null;
                    int count = reader.Read(buffer, 0, buffer.Length);
                    if (count == 0) break;
                    if (frame * format.BlockAlign + count > maximumDecodedBytes) return null;
                    if (count % format.BlockAlign != 0) return null;
                    for (int i = 0; i < count; i += format.BlockAlign, frame++)
                    {
                        int bin = (int)Math.Min(bins - 1, frame * bins / expectedFrames);
                        int peak = 0;
                        for (int channel = 0; channel < format.Channels; channel++)
                        {
                            int j = i + channel * 2;
                            int value = (short)(buffer[j] | (buffer[j + 1] << 8));
                            peak = Math.Max(peak, Math.Abs(value));
                        }
                        peaks[bin] = Math.Max(peaks[bin], peak / 32768f);
                    }
                }
                // Avoid misleading alignment if the decoder's duration estimate is substantially wrong.
                if (frame == 0 || Math.Abs((double)frame / expectedFrames - 1) > 0.05) return null;
                return peaks;
            }
        }
    }
}
