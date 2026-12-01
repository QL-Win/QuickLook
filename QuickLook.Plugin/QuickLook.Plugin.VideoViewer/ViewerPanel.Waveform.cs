// Path-UP Audio Metadata 1.4.0 | Frantisek Zustin, Path-UP s.r.o.
// Contact: Path-UP s.r.o. | GPL-3.0-or-later.
// Build: Build-AudioMetadata-1.4.0.ps1; .NET Framework 4.6.2, NAudio 2.2.1.
using NAudio.Wave;
using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace QuickLook.Plugin.VideoViewer;

public partial class ViewerPanel
{
    private ToolTip _waveformHoverTip;
    private long _waveformHoverSecond = -1;
    private string _waveformPath;

    // ######## WaveformHover_MouseMove ########
    // Input: pointer position on seek slider; output: time tooltip above waveform.
    // Uses the existing duration in ticks and the waveform's actual drawable width.
    private void WaveformHover_MouseMove(object sender, MouseEventArgs e)
    {
        if (_peakDisposed || HasVideo || mediaElement == null ||
            miniWaveform.Visibility != Visibility.Visible || miniWaveform.ActualWidth <= 0 ||
            mediaElement.MediaDuration <= 0 || !sliderProgress.IsMouseOver)
        {
            CloseWaveformHover();
            return;
        }
        double fraction = Math.Max(0d, Math.Min(1d,
            e.GetPosition(miniWaveform).X / miniWaveform.ActualWidth));
        long second = (long)(fraction * mediaElement.MediaDuration / TimeSpan.TicksPerSecond);
        if (_waveformHoverTip == null)
        {
            _waveformHoverTip = new ToolTip
            {
                PlacementTarget = sliderProgress,
                Placement = PlacementMode.Top,
                VerticalOffset = -4,
                IsHitTestVisible = false,
                StaysOpen = true
            };
        }
        if (_waveformHoverSecond != second)
        {
            var time = TimeSpan.FromSeconds(second);
            _waveformHoverTip.Content = time.TotalHours >= 1
                ? $"{(long)time.TotalHours:D2}:{time.Minutes:D2}:{time.Seconds:D2}"
                : $"{time.Minutes:D2}:{time.Seconds:D2}";
            _waveformHoverSecond = second;
        }
        double x = Math.Max(0d, Math.Min(sliderProgress.ActualWidth, e.GetPosition(sliderProgress).X));
        _waveformHoverTip.PlacementRectangle = new Rect(x, 0, 1, 1);
        if (!_waveformHoverTip.IsOpen) _waveformHoverTip.IsOpen = true;
    }

    // ######## WaveformHover_MouseLeave ########
    // Input: mouse leaves seek slider; output: tooltip hidden.
    private void WaveformHover_MouseLeave(object sender, MouseEventArgs e) => CloseWaveformHover();

    // ######## CloseWaveformHover ########
    // Close popup when leaving, changing media or disposing preview; no return value.
    private void CloseWaveformHover()
    {
        if (_waveformHoverTip != null) _waveformHoverTip.IsOpen = false;
        _waveformHoverSecond = -1;
    }

    private CancellationTokenSource _waveformCancellation;
    // Only one decoder at a time even during rapid preview switching.
    private static readonly SemaphoreSlim WaveformGate = new SemaphoreSlim(1, 1);

    // ######## MetaTitle_SizeChanged ########
    // Input: title width change; output: resized title.
    private void MetaTitle_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged) FitMetaTitle();
    }

    // ######## FitMetaTitle ########
    // Fit full text into available width, with ellipsis below minimum size.
    private void FitMetaTitle()
    {
        if (metaTitle == null || string.IsNullOrEmpty(metaTitle.Text)) return;
        double width = metaTitle.ActualWidth - metaTitle.Padding.Left - metaTitle.Padding.Right - 2;
        if (width <= 0) return;
        var typeface = new Typeface(metaTitle.FontFamily, metaTitle.FontStyle, metaTitle.FontWeight, metaTitle.FontStretch);
        var formatted = new FormattedText(metaTitle.Text, CultureInfo.CurrentUICulture,
            metaTitle.FlowDirection, typeface, 22, Brushes.White);
        double size = Math.Max(12, Math.Min(22, Math.Floor(22 * width / Math.Max(1, formatted.WidthIncludingTrailingWhitespace) * 2) / 2));
        if (Math.Abs(metaTitle.FontSize - size) > 0.1) metaTitle.FontSize = size;
    }

    // ######## StartWaveform ########
    // Starts a single cancellable background analysis after playback opens.
    private async void StartWaveform()
    {
        if (_peakDisposed || HasVideo || _midiPlayer != null || _waveformCancellation != null || string.IsNullOrEmpty(_waveformPath)) return;
        string path = _waveformPath;
        var cancellation = new CancellationTokenSource();
        _waveformCancellation = cancellation;
        var token = cancellation.Token;
        bool acquired = false;
        try
        {
            await WaveformGate.WaitAsync(token);
            acquired = true;
            var samples = await Task.Run(() => ReadWaveform(path, token), token);
            if (!token.IsCancellationRequested && !_peakDisposed && !HasVideo && ReferenceEquals(_waveformCancellation, cancellation) && samples != null)
            {
                miniWaveform.SetSamples(samples);
                miniWaveform.Visibility = Visibility.Visible;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Debug.WriteLine("QuickLook waveform: " + ex.Message); }
        finally
        {
            if (acquired) WaveformGate.Release();
            if (ReferenceEquals(_waveformCancellation, cancellation)) _waveformCancellation = null;
            cancellation.Dispose();
        }
    }

    // ######## StopWaveform ########
    // Cancel pending work; return to the original seek slider.
    private void StopWaveform()
    {
        CloseWaveformHover();
        var cancellation = _waveformCancellation;
        _waveformCancellation = null;
        cancellation?.Cancel();
        _waveformPath = null;
        miniWaveform.Visibility = Visibility.Collapsed;
        miniWaveform.SetSamples(null);
    }

    // ######## ReadWaveform ########
    // Input: local audio path, cancellation. Output: full-file peak envelope or null.
    // Memory is constant: 240 bins + 64 KiB PCM buffer. No audio playback from this reader.
    private static float[] ReadWaveform(string path, CancellationToken token)
    {
        const int bins = 240;
        const long maximumDecodedBytes = 256L * 1024 * 1024;
        if (new FileInfo(path).Length > maximumDecodedBytes) return null;
        token.ThrowIfCancellationRequested();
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
                token.ThrowIfCancellationRequested();
                if (watch.Elapsed.TotalSeconds > 8 || frame * format.BlockAlign > maximumDecodedBytes) return null;
                int count = reader.Read(buffer, 0, buffer.Length);
                if (count == 0) break;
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

// ######## MiniWaveform ########
// Lightweight single visual; no timer, no per-bin UI controls, no hit testing.
public sealed class MiniWaveform : FrameworkElement
{
    private float[] _samples;

    // ######## SetSamples ########
    // Input: peak envelope or null; redraw on UI thread.
    public void SetSamples(float[] samples)
    {
        _samples = samples;
        InvalidateVisual();
    }

    // ######## OnRender ########
    // Draw the envelope at the actual available width and preserve the original seek thumb.
    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        if (_samples == null || _samples.Length == 0 || ActualWidth <= 0 || ActualHeight <= 0) return;
        var brush = TryFindResource("WindowTextForeground") as Brush ?? Brushes.White;
        double step = ActualWidth / _samples.Length;
        var pen = new Pen(brush, Math.Max(0.5, step * 0.65));
        double mid = ActualHeight / 2;
        for (int i = 0; i < _samples.Length; i++)
        {
            double half = Math.Max(0.5, _samples[i] * (mid - 1));
            double x = (i + 0.5) * step;
            dc.DrawLine(pen, new Point(x, mid - half), new Point(x, mid + half));
        }
    }
}
