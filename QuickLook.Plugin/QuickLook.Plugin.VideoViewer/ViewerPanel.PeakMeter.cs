// Path-UP Audio Metadata 1.3.0 | Frantisek Zustin, Path-UP s.r.o.
// GPL-3.0-or-later. Build: Build-AudioMetadata.ps1 / .NET Framework 4.6.2.
using QuickLook.Plugin.VideoViewer.AudioTrack;
using System;
using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace QuickLook.Plugin.VideoViewer;

public partial class ViewerPanel
{
    private bool _peakDisposed;
    private PlaybackPeakMeter _peakMeter;
    private DispatcherTimer _peakTimer;
    private readonly double[] _hold = { -60, -60 };
    private readonly double[] _maximum = { double.NegativeInfinity, double.NegativeInfinity };
    private readonly long[] _holdUntil = new long[2];
    private static readonly Brush PeakGreen = MakeBrush(66, 197, 119);
    private static readonly Brush PeakAmber = MakeBrush(244, 190, 62);
    private static readonly Brush PeakRed = MakeBrush(242, 92, 83);

    private static readonly Brush PeakSegments = CreatePeakSegments();

    // ######## CreatePeakSegments ########
    // Fixed dBFS colour boundaries across the entire meter; output: frozen brush.
    private static Brush CreatePeakSegments()
    {
        var brush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
        brush.GradientStops.Add(new GradientStop(((SolidColorBrush)PeakGreen).Color, 0));
        brush.GradientStops.Add(new GradientStop(((SolidColorBrush)PeakGreen).Color, 51.0 / 60));
        brush.GradientStops.Add(new GradientStop(((SolidColorBrush)PeakAmber).Color, 51.0 / 60));
        brush.GradientStops.Add(new GradientStop(((SolidColorBrush)PeakAmber).Color, 59.0 / 60));
        brush.GradientStops.Add(new GradientStop(((SolidColorBrush)PeakRed).Color, 59.0 / 60));
        brush.GradientStops.Add(new GradientStop(((SolidColorBrush)PeakRed).Color, 1));
        brush.Freeze();
        return brush;
    }

    // ######## MakeBrush ########
    // RGB input; frozen brush output for low-cost UI updates.
    private static Brush MakeBrush(byte r, byte g, byte b)
    { var brush = new SolidColorBrush(Color.FromRgb(r, g, b)); brush.Freeze(); return brush; }

    // ######## StartPeakMeter ########
    // Called after audio opens; starts a background sampler and 12.5 Hz display timer.
    private void StartPeakMeter()
    {
        if (_peakDisposed || _peakTimer != null || HasVideo || _midiPlayer != null) return;
        peakPanel.Visibility = Visibility.Visible;
        try
        {
            _peakMeter = new PlaybackPeakMeter();
            _peakTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(80) };
            _peakTimer.Tick += UpdatePeakMeter;
            _peakTimer.Start();
        }
        catch (Exception ex) { Debug.WriteLine(ex); StopPeakMeter(); }
    }

    // ######## StopPeakMeter ########
    // Stops updates, signals the sampler, hides the meter; safe to call repeatedly.
    private void StopPeakMeter()
    {
        if (_peakTimer != null) { _peakTimer.Stop(); _peakTimer.Tick -= UpdatePeakMeter; _peakTimer = null; }
        _peakMeter?.Dispose(); _peakMeter = null;
        ResetPeakHold();
        for (int i = 0; i < 2; i++) _maximum[i] = double.NegativeInfinity;
        peakMaxL.Text = peakMaxR.Text = "—";
        peakMaxL.ClearValue(TextBlock.ForegroundProperty);
        peakMaxR.ClearValue(TextBlock.ForegroundProperty);
        peakPanel.Visibility = Visibility.Collapsed;
    }

    // ######## ResetPeakHold ########
    // Clears both display channels and their retained maxima.
    private void ResetPeakHold()
    { for (int i = 0; i < 2; i++) { _hold[i] = -60; _holdUntil[i] = 0; } }

    // ######## UpdatePeakMeter ########
    // Renders actual session readings or an explicit unavailable/paused state.
    private void UpdatePeakMeter(object sender, EventArgs e)
    {
        if (HasVideo || mediaElement == null) { StopPeakMeter(); return; }
        var reading = _peakMeter?.Latest;
        if (!IsPlaying || reading == null)
        {
            ResetPeakHold();
            peakStatus.Text = IsPlaying ? "Playback peak · waiting for session" : "Playback peak · paused";
            if (reading == null && double.IsNegativeInfinity(_maximum[1]))
            { peakLabelL.Text = "P"; peakRightRow.Visibility = Visibility.Collapsed; }
            DrawPeak(0, 0, peakTrackL, peakFillL, peakHoldL, peakValueL, false);
            DrawPeak(1, 0, peakTrackR, peakFillR, peakHoldR, peakValueR, false);
            return;
        }
        peakStatus.Text = reading.Stereo ? "Playback peak · dBFS" : "Playback peak · combined dBFS";
        peakLabelL.Text = reading.Stereo ? "L" : "P";
        peakRightRow.Visibility = reading.Stereo ? Visibility.Visible : Visibility.Collapsed;
        DrawPeak(0, reading.Left, peakTrackL, peakFillL, peakHoldL, peakValueL, true);
        if (reading.Stereo) DrawPeak(1, reading.Right, peakTrackR, peakFillR, peakHoldR, peakValueR, true);
        else { _hold[1] = -60; _holdUntil[1] = 0; }
    }

    // ######## FormatPeak ########
    // Input: measured dBFS; output: localized value or silence marker.
    private static string FormatPeak(double db) => double.IsNegativeInfinity(db)
        ? "−∞" : db.ToString("0.0", CultureInfo.CurrentCulture);

    // ######## PeakScale_SizeChanged ########
    // Input: scale canvas layout change; output: correctly positioned dBFS tick labels.
    private void PeakScale_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var canvas = (Canvas)sender;
        canvas.Children.Clear();
        double width = canvas.ActualWidth;
        if (width <= 0) return;
        foreach (int db in new[] { -60, -48, -36, -24, -12, -6, 0 })
        {
            // Avoid overlapping tick labels when a preview is narrowed.
            if (width < 170 && (db == -48 || db == -24 || db == -6)) continue;
            var label = new TextBlock { Text = db.ToString(CultureInfo.InvariantCulture), FontSize = 9 };
            label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double labelWidth = label.DesiredSize.Width;
            Canvas.SetLeft(label, Math.Max(0, Math.Min(width - labelWidth, width * (db + 60) / 60 - labelWidth / 2)));
            canvas.Children.Add(label);
        }
    }

    // ######## DrawPeak ########
    // Converts a normalized reading to dBFS; draws -60..0 dBFS bar and 800 ms peak hold.
    private void DrawPeak(int index, float amplitude, Grid track, Rectangle fill, Rectangle marker, TextBlock value, bool available)
    {
        double db = amplitude > 0 && !float.IsInfinity(amplitude) && !float.IsNaN(amplitude)
            ? Math.Min(0, 20 * Math.Log10(amplitude)) : double.NegativeInfinity;
        if (available)
        {
            _maximum[index] = Math.Max(_maximum[index], db);
            var maxText = index == 0 ? peakMaxL : peakMaxR;
            maxText.Text = FormatPeak(_maximum[index]);
            if (_maximum[index] >= 0) maxText.Foreground = PeakRed;
            else maxText.ClearValue(TextBlock.ForegroundProperty);
        }
        double level = Math.Max(-60, db);
        long now = Stopwatch.GetTimestamp();
        if (level >= _hold[index] || now >= _holdUntil[index])
        { _hold[index] = level; _holdUntil[index] = now + (long)(Stopwatch.Frequency * 0.8); }
        double width = Math.Max(0, track.ActualWidth);
        fill.Width = width;
        fill.Fill = PeakSegments;
        var clip = fill.Clip as RectangleGeometry;
        if (clip == null) { clip = new RectangleGeometry(); fill.Clip = clip; }
        clip.Rect = new Rect(0, 0, width * (level + 60) / 60, Math.Max(0, track.ActualHeight));
        marker.Margin = new Thickness(Math.Max(0, (width - 2) * (_hold[index] + 60) / 60), 0, 0, 0);
        marker.Visibility = available && _hold[index] > -60 ? Visibility.Visible : Visibility.Collapsed;
        value.Text = !available ? "—" : FormatPeak(db);
    }
}
