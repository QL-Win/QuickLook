using Microsoft.Win32;
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using WPFMediaKit.DirectShow.Controls;
using WPFMediaKit.DirectShow.MediaPlayers;

namespace QuickLook.Plugin.VideoViewer;

public partial class TrimPanel : UserControl, IDisposable, INotifyPropertyChanged
{
    private readonly string _filePath;
    private readonly MediaUriElement _mediaElement;
    private readonly DispatcherTimer _updateTimer;

    private TimeSpan _duration;
    private TimeSpan _startTime;
    private TimeSpan _endTime;
    private bool _isPlaying;
    private bool _isDraggingStart;
    private bool _isDraggingEnd;
    private bool _isDraggingPlayhead;
    private bool _isRendering;
    private bool _disposed;

    private const double MIN_SELECTION_TICKS = TimeSpan.TicksPerSecond;
    private const double HANDLE_WIDTH = 4;
    private const double HANDLE_HEIGHT = 10;
    private const double TRACK_HEIGHT = 6;
    private const double TRACK_TOP = 13;

    public bool IsPlaying
    {
        get => _isPlaying;
        private set
        {
            if (value == _isPlaying) return;
            _isPlaying = value;
            OnPropertyChanged();
        }
    }

    public bool IsRendering
    {
        get => _isRendering;
        private set
        {
            _isRendering = value;
            RunOnUi(() =>
            {
                buttonReplaceOriginal.IsEnabled = !value;
                buttonExportAs.IsEnabled = !value;
                buttonCancelTrim.IsEnabled = !value;
                progressRow.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
                if (!value)
                    progressBar.Value = 0;
            });
        }
    }

    internal Action<bool> TrimToggled { get; set; }
    internal Action<string, string> NotifyAction { get; set; }
    internal Action DisableDragAction { get; set; }
    internal Action EnableDragAction { get; set; }

    public TrimPanel(string filePath, MediaUriElement mediaElement)
    {
        InitializeComponent();

        _filePath = filePath;
        _mediaElement = mediaElement;
        _mediaElement.MediaUriPlayer.PlayerStateChanged += OnPlayerStateChanged;

        _duration = TimeSpan.FromTicks(_mediaElement.MediaDuration);
        if (_duration.Ticks <= 0)
            _duration = TimeSpan.FromSeconds(10);

        _startTime = TimeSpan.Zero;
        _endTime = _duration;

        buttonPlayPauseTrim.Click += (_, _) => TogglePlayPause();
        buttonReplaceOriginal.Click += (_, _) => TrimAndReplace();
        buttonExportAs.Click += (_, _) => TrimAndExport();
        buttonCancelTrim.Click += (_, _) => { ExitTrimMode(); TrimToggled?.Invoke(false); };

        var canvas = (Canvas)handleStart.Parent;
        canvas.MouseDown += OnCanvasMouseDown;
        canvas.MouseMove += OnCanvasMouseMove;
        canvas.MouseUp += (_, _) => EndDrag();
        canvas.LostMouseCapture += (_, _) => EndDrag();

        SizeChanged += (_, _) => UpdatePositions();

        _updateTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        _updateTimer.Tick += (_, _) => UpdatePlayhead();

        timeTotal.Text = FormatTime(_duration);
    }

    private void TrimPanel_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.I)
        {
            var pos = _mediaElement.MediaPosition;
            var maxStart = TimeSpan.FromTicks(_endTime.Ticks - (long)MIN_SELECTION_TICKS);
            _startTime = TimeSpan.FromTicks(pos) > maxStart ? maxStart : TimeSpan.FromTicks(pos);
            if (_startTime < TimeSpan.Zero) _startTime = TimeSpan.Zero;
            UpdatePositions();
            e.Handled = true;
        }
        else if (e.Key == Key.O)
        {
            var pos = _mediaElement.MediaPosition;
            var minEnd = TimeSpan.FromTicks(_startTime.Ticks + (long)MIN_SELECTION_TICKS);
            _endTime = TimeSpan.FromTicks(pos) < minEnd ? minEnd : TimeSpan.FromTicks(pos);
            if (_endTime > _duration) _endTime = _duration;
            UpdatePositions();
            e.Handled = true;
        }
    }

    public void Dispose()
    {
        // From here on, render callbacks must not touch the UI, the player, or
        // the shared ContextObject (which may already belong to another file).
        _disposed = true;

        TrimToggled = null;
        NotifyAction = null;
        DisableDragAction = null;
        EnableDragAction = null;

        // Stop UI tracking and unsubscribe even while a render is running:
        // the render keeps going on its own thread, but it must not touch a
        // disposed player through this timer.
        _updateTimer?.Stop();

        if (_mediaElement?.MediaUriPlayer != null)
            _mediaElement.MediaUriPlayer.PlayerStateChanged -= OnPlayerStateChanged;

        if (_isRendering)
            TrimLog.Write("[LIFECYCLE] App closed during render — process continues in background.");
    }

    public void EnterTrimMode()
    {
        // The media can have been replaced since this panel was created.
        _duration = TimeSpan.FromTicks(_mediaElement.MediaDuration);
        if (_duration.Ticks <= 0)
            _duration = TimeSpan.FromSeconds(10);
        timeTotal.Text = FormatTime(_duration);

        _startTime = TimeSpan.Zero;
        _endTime = _duration;
        _mediaElement.MediaPosition = 0;
        _updateTimer.Start();
        UpdatePositions();
        Keyboard.Focus(this);
        DisableDragAction?.Invoke();
    }

    public void ExitTrimMode()
    {
        _updateTimer.Stop();
        EnableDragAction?.Invoke();
    }

    private void TogglePlayPause()
    {
        if (_mediaElement.IsPlaying)
            _mediaElement.Pause();
        else
            _mediaElement.Play();
    }

    private void OnPlayerStateChanged(PlayerState _, PlayerState newState)
    {
        IsPlaying = newState == PlayerState.Playing;
    }

    private void OnCanvasMouseDown(object sender, MouseButtonEventArgs e)
    {
        var pos = e.GetPosition((Canvas)sender);

        if (IsHit(pos, Canvas.GetLeft(handleStart), HANDLE_WIDTH))
        {
            _isDraggingStart = true;
            Mouse.Capture((Canvas)sender);
            e.Handled = true;
            return;
        }
        if (IsHit(pos, Canvas.GetLeft(handleEnd), HANDLE_WIDTH))
        {
            _isDraggingEnd = true;
            Mouse.Capture((Canvas)sender);
            e.Handled = true;
            return;
        }
        if (IsHit(pos, Canvas.GetLeft(playheadLine), 6))
        {
            _isDraggingPlayhead = true;
            Mouse.Capture((Canvas)sender);
            e.Handled = true;
            return;
        }

        SeekToPosition(pos);
    }

    private void OnCanvasMouseMove(object sender, MouseEventArgs e)
    {
        if (!_isDraggingStart && !_isDraggingEnd && !_isDraggingPlayhead)
            return;

        var pos = e.GetPosition((Canvas)sender);
        var totalWidth = ((Canvas)sender).ActualWidth;
        if (totalWidth <= 0) return;

        var ratio = Math.Max(0, Math.Min(1, pos.X / totalWidth));
        var time = TimeSpan.FromTicks((long)(_duration.Ticks * ratio));

        if (_isDraggingStart)
        {
            var maxStart = TimeSpan.FromTicks(_endTime.Ticks - (long)MIN_SELECTION_TICKS);
            _startTime = time > maxStart ? maxStart : time;
            if (_startTime < TimeSpan.Zero) _startTime = TimeSpan.Zero;
        }
        else if (_isDraggingEnd)
        {
            var minEnd = TimeSpan.FromTicks(_startTime.Ticks + (long)MIN_SELECTION_TICKS);
            _endTime = time < minEnd ? minEnd : time;
            if (_endTime > _duration) _endTime = _duration;
        }
        else if (_isDraggingPlayhead)
        {
            SeekToPosition(pos);
        }

        UpdatePositions();
    }

    private void EndDrag()
    {
        if (!_isDraggingStart && !_isDraggingEnd && !_isDraggingPlayhead)
            return;

        _isDraggingStart = false;
        _isDraggingEnd = false;
        _isDraggingPlayhead = false;
        Mouse.Capture(null);
    }

    private void SeekToPosition(Point pos)
    {
        var canvas = (Canvas)handleStart.Parent;
        var totalWidth = canvas.ActualWidth;
        if (totalWidth <= 0) return;

        var ratio = Math.Max(0, Math.Min(1, pos.X / totalWidth));
        var seekTime = TimeSpan.FromTicks((long)(_duration.Ticks * ratio));

        _mediaElement.MediaPosition = seekTime.Ticks;
    }

    private void UpdatePositions()
    {
        var canvas = (Canvas)handleStart.Parent;
        var totalWidth = canvas.ActualWidth;
        if (totalWidth <= 0) return;

        var startRatio = _duration.Ticks > 0 ? _startTime.Ticks / (double)_duration.Ticks : 0;
        var endRatio = _duration.Ticks > 0 ? _endTime.Ticks / (double)_duration.Ticks : 1;

        var left = totalWidth * startRatio;
        var right = totalWidth * endRatio;

        Canvas.SetLeft(selectionRegion, left);
        selectionRegion.Width = Math.Max(2, right - left);

        Canvas.SetLeft(handleStart, left - HANDLE_WIDTH / 2);
        Canvas.SetLeft(handleEnd, right - HANDLE_WIDTH / 2);

        labelStartTime.Text = FormatTime(_startTime);
        labelEndTime.Text = FormatTime(_endTime);

        labelStartTime.Margin = new Thickness(left, 0, 0, 0);
        labelEndTime.Margin = new Thickness(Math.Max(0, right - 30), 0, 0, 0);
    }

    private void UpdatePlayhead()
    {
        var canvas = (Canvas)handleStart.Parent;
        var totalWidth = canvas.ActualWidth;
        if (totalWidth <= 0 || _mediaElement == null) return;

        var posTicks = _mediaElement.MediaPosition;
        var ratio = _duration.Ticks > 0 ? posTicks / (double)_duration.Ticks : 0;
        var left = totalWidth * ratio;

        Canvas.SetLeft(playheadLine, left);
        timeCurrent.Text = FormatTime(TimeSpan.FromTicks(posTicks));
    }

    private static bool IsHit(Point pos, double elementLeft, double elementWidth)
    {
        return pos.X >= elementLeft && pos.X <= elementLeft + elementWidth;
    }

    // Render callbacks can arrive after the panel was disposed (preview closed
    // while FFmpeg is still encoding): never touch UI or the player then.
    private void RunOnUi(Action action)
    {
        if (_disposed) return;

        Dispatcher.InvokeAsync(() =>
        {
            if (_disposed) return;
            action();
        });
    }

    private static string FormatTime(TimeSpan t)
    {
        return t.Ticks < 0 ? "00:00" :
            t.Hours > 0 ? $"{t.Hours:D2}:{t.Minutes:D2}:{t.Seconds:D2}" :
            $"{t.Minutes:D2}:{t.Seconds:D2}";
    }

    private void TrimAndReplace()
    {
        if (!ConfirmTrim()) return;

        // GetTempFileName would leave an empty .tmp behind for every trim.
        var tempPath = Path.Combine(
            Path.GetTempPath(),
            Path.GetFileNameWithoutExtension(_filePath) + "_" + Guid.NewGuid().ToString("N") + Path.GetExtension(_filePath));
        var originalPath = _filePath;

        FFmpegHelper.TrimMedia(originalPath, tempPath, _startTime, _endTime,
            onProgress: (p) =>
            {
                RunOnUi(() =>
                {
                    progressBar.Value = p;
                    statusText.Text = $"{(int)(p * 100)}%";
                });
            },
            onComplete: () =>
            {
                TrimLog.Write("[REPLACE] Trim complete, replacing original.");
                RunOnUi(() =>
                {
                    try
                    {
                        _mediaElement.Close();
                        File.Copy(tempPath, originalPath, true);
                        File.Delete(tempPath);

                        _mediaElement.Source = new Uri(originalPath);
                        _mediaElement.Play();

                        IsRendering = false;
                        NotifyAction?.Invoke("Replace Complete", "File has been replaced.");
                        ExitTrimMode(); TrimToggled?.Invoke(false);
                    }
                    catch (Exception ex)
                    {
                        TrimLog.Write($"[REPLACE] Error: {ex.Message}");
                        MessageBox.Show($"Failed to replace file: {ex.Message}", "Error",
                            MessageBoxButton.OK, MessageBoxImage.Error);
                    }
                });
            },
            onError: (err) =>
            {
                TrimLog.Write($"[REPLACE] Failed: {err}");
                RunOnUi(() =>
                {
                    IsRendering = false;
                    MessageBox.Show($"Trim failed: {err}",
                        "FFmpeg Error", MessageBoxButton.OK, MessageBoxImage.Error);
                });
            });

        IsRendering = true;
        statusText.Text = "Encoding...";
    }

    private void TrimAndExport()
    {
        if (!ConfirmTrim()) return;

        var sfd = new SaveFileDialog
        {
            FileName = Path.GetFileNameWithoutExtension(_filePath) + "_trimmed",
            DefaultExt = Path.GetExtension(_filePath),
            Filter = $"{Path.GetExtension(_filePath).TrimStart('.').ToUpper()} Files|*{Path.GetExtension(_filePath)}|All Files|*.*",
        };

        if (sfd.ShowDialog() != true) return;

        // FFmpeg opens the input first and then truncates the output: exporting
        // onto the source file would destroy it.
        if (string.Equals(Path.GetFullPath(sfd.FileName), Path.GetFullPath(_filePath), StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show("Choose a different file: exporting over the original is not allowed.",
                "Export", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        IsRendering = true;
        statusText.Text = "Encoding...";
        TrimLog.Write($"[EXPORT] Start: {_startTime:hh\\:mm\\:ss} → {_endTime:hh\\:mm\\:ss} | output: {sfd.FileName}");

        FFmpegHelper.TrimMedia(_filePath, sfd.FileName, _startTime, _endTime,
            onProgress: (p) =>
            {
                RunOnUi(() =>
                {
                    progressBar.Value = p;
                    statusText.Text = $"{(int)(p * 100)}%";
                });
            },
            onComplete: () =>
            {
                TrimLog.Write("[EXPORT] Completed successfully.");
                RunOnUi(() =>
                {
                    IsRendering = false;
                    NotifyAction?.Invoke("Export Complete", "Trimmed file saved.");
                    ExitTrimMode(); TrimToggled?.Invoke(false);
                });
            },
            onError: (err) =>
            {
                TrimLog.Write($"[EXPORT] Failed: {err}");
                RunOnUi(() =>
                {
                    IsRendering = false;
                    MessageBox.Show($"Export failed: {err}",
                        "FFmpeg Error", MessageBoxButton.OK, MessageBoxImage.Error);
                });
            });
    }

    private bool ConfirmTrim()
    {
        return MessageBox.Show(
            $"{(_startTime.Ticks == 0 && _endTime == _duration ? "No selection was made. Trim entire file?" : "")}" +
            $"\nStart: {FormatTime(_startTime)}\nEnd: {FormatTime(_endTime)}\nDuration: {FormatTime(_endTime - _startTime)}" +
            $"\n\nProceed?",
            "Confirm Trim",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question) == MessageBoxResult.Yes;
    }

    public event PropertyChangedEventHandler PropertyChanged;
    protected virtual void OnPropertyChanged([CallerMemberName] string n = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
}
