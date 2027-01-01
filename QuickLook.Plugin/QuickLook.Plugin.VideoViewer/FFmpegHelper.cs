using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace QuickLook.Plugin.VideoViewer;

internal static class FFmpegHelper
{
    private static string _ffmpegPath;
    private static bool? _hasNvenc;

    internal static string FindFFmpeg()
    {
        if (_ffmpegPath != null)
            return _ffmpegPath;

        var baseDir = AppDomain.CurrentDomain.BaseDirectory;
        var candidates = new[]
        {
            @"C:\ffmpeg\bin\ffmpeg.exe",
            Path.Combine(baseDir, @"FFmpeg\ffmpeg.exe"),
            Path.Combine(baseDir, @"Build\Appx\FFmpeg\ffmpeg.exe"),
            Path.Combine(Path.GetDirectoryName(baseDir) ?? "", @"FFmpeg\ffmpeg.exe"),
        };

        foreach (var path in candidates)
        {
            var full = Path.GetFullPath(path);
            if (File.Exists(full))
            {
                _ffmpegPath = full;
                return full;
            }
        }

        try
        {
            var psi = new ProcessStartInfo("where", "ffmpeg.exe")
            {
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using var p = Process.Start(psi);
            if (p != null)
            {
                var output = p.StandardOutput.ReadLine();
                if (!string.IsNullOrEmpty(output) && File.Exists(output))
                {
                    _ffmpegPath = output;
                    return output;
                }
            }
        }
        catch { }

        return null;
    }

    internal static bool HasNvenc()
    {
        if (_hasNvenc.HasValue)
            return _hasNvenc.Value;

        var ffmpeg = FindFFmpeg();
        if (ffmpeg == null)
        {
            _hasNvenc = false;
            return false;
        }

        try
        {
            var psi = new ProcessStartInfo(ffmpeg, "-encoders")
            {
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using var p = Process.Start(psi);
            if (p != null)
            {
                var output = p.StandardOutput.ReadToEnd();
                _hasNvenc = output.IndexOf("nvenc", StringComparison.OrdinalIgnoreCase) >= 0;
                return _hasNvenc.Value;
            }
        }
        catch { }

        _hasNvenc = false;
        return false;
    }

    internal static void TrimMedia(string inputPath, string outputPath, TimeSpan start, TimeSpan end,
        Action onComplete, Action<string> onError, Action<double> onProgress = null)
    {
        var ffmpeg = FindFFmpeg();
        if (ffmpeg == null)
        {
            // Report asynchronously: callers set IsRendering = true right after
            // calling TrimMedia and would be left stuck in that state.
            Task.Run(() => onError?.Invoke("FFmpeg non trovato. Installa FFmpeg in C:\\ffmpeg\\bin oppure nel PATH."));
            return;
        }

        var duration = end - start;
        var totalMs = duration.TotalMilliseconds;

        Task.Run(() =>
        {
            // A generic FFmpeg build lists nvenc even without an NVIDIA GPU, so a
            // failed NVENC attempt falls back to libx264 instead of failing the trim.
            var encoders = new List<string>();
            if (HasNvenc())
                encoders.Add("h264_nvenc -preset p7 -cq 23");
            encoders.Add("libx264 -preset fast -crf 23");

            string lastError = null;

            foreach (var vcodec in encoders)
            {
                var args = $"-ss {start:hh\\:mm\\:ss\\.fff} -i \"{inputPath}\" -t {duration:hh\\:mm\\:ss\\.fff} -c:v {vcodec} -c:a aac -y \"{outputPath}\"";

                TrimLog.Write($"[START] ffmpeg {args}");

                var psi = new ProcessStartInfo(ffmpeg, args)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardError = true,
                };

                using var process = new Process { StartInfo = psi };
                var timedOut = false;

                try
                {
                    process.Start();

                    process.ErrorDataReceived += (_, e) =>
                    {
                        if (string.IsNullOrEmpty(e.Data)) return;

                        var match = Regex.Match(e.Data, @"time=(\d+):(\d+):(\d+)\.(\d+)");
                        if (match.Success && onProgress != null)
                        {
                            var h = int.Parse(match.Groups[1].Value);
                            var m = int.Parse(match.Groups[2].Value);
                            var s = int.Parse(match.Groups[3].Value);
                            var ms = int.Parse(match.Groups[4].Value);
                            var elapsedMs = (h * 3600 + m * 60 + s) * 1000 + ms;

                            var progress = totalMs > 0 ? Math.Min(1.0, elapsedMs / totalMs) : 0;
                            onProgress(progress);
                        }
                    };

                    process.BeginErrorReadLine();

                    if (!process.WaitForExit(600000))
                    {
                        try { process.Kill(); } catch { }
                        timedOut = true;
                    }

                    process.CancelErrorRead();

                    if (timedOut)
                    {
                        lastError = "FFmpeg non ha risposto entro 10 minuti.";
                        TrimLog.Write("[TIMEOUT] FFmpeg timed out (10 min).");
                        break;
                    }

                    if (process.ExitCode == 0 && File.Exists(outputPath) && new FileInfo(outputPath).Length > 0)
                    {
                        TrimLog.Write($"[DONE] Output: {outputPath} ({new FileInfo(outputPath).Length} bytes)");
                        onProgress?.Invoke(1.0);
                        onComplete?.Invoke();
                        return;
                    }

                    lastError = $"FFmpeg è uscito con codice {process.ExitCode}" +
                        (File.Exists(outputPath) ? " (file di output vuoto)" : "");
                    TrimLog.Write($"[FAIL] {vcodec}: exit code {process.ExitCode}");

                    // Remove a partial output before retrying with the next encoder.
                    try { if (File.Exists(outputPath)) File.Delete(outputPath); } catch { }
                }
                catch (Win32Exception ex)
                {
                    lastError = $"Impossibile avviare FFmpeg: {ex.Message}";
                    TrimLog.Write($"[ERROR] {ex.Message}");
                    break;
                }
                catch (Exception ex)
                {
                    lastError = $"Errore inatteso: {ex.Message}";
                    TrimLog.Write($"[ERROR] {ex.Message}");
                    break;
                }
            }

            onError?.Invoke(lastError ?? "FFmpeg non ha prodotto alcun file.");
        });
    }
}

internal static class TrimLog
{
    private static readonly List<string> _entries = new();
    private static readonly object _lock = new();

    internal static void Write(string entry)
    {
        var line = $"[{DateTime.Now:HH:mm:ss}] {entry}";
        lock (_lock)
        {
            _entries.Add(line);
        }
        Debug.WriteLine(line);
    }

    internal static string[] GetLog()
    {
        lock (_lock)
        {
            return _entries.ToArray();
        }
    }
}
