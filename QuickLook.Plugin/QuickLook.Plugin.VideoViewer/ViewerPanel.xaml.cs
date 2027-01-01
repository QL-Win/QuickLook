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

using QuickLook.Common.Annotations;
using QuickLook.Common.Helpers;
using QuickLook.Common.Plugin;
using QuickLook.LAVFilters;
using QuickLook.MediaInfo;
using QuickLook.MediaInfo.Core;
using QuickLook.Plugin.VideoViewer.AudioTrack;
using QuickLook.Plugin.VideoViewer.LyricTrack;
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using UtfUnknown;
using WPFMediaKit.DirectShow.Controls;
using WPFMediaKit.DirectShow.MediaPlayers;

namespace QuickLook.Plugin.VideoViewer;

public partial class ViewerPanel : UserControl, IDisposable, INotifyPropertyChanged
{
    private readonly ContextObject _context;
    private BitmapSource _coverArt;
    private DispatcherTimer _lyricTimer;
    private LrcLine[] _lyricLines;
    private MidiPlayer _midiPlayer;
    private Window _window;

    private bool _hasVideo;
    private bool _isPlaying;
    private bool _wasPlaying;
    private bool _shouldLoop;
    private bool _useHardwareAcceleration;

    // Slider dragging state for continuous audio scrubbing
    private bool _isDraggingSlider;
    private DateTime _lastSeekTime;
    private const int SEEK_THROTTLE_MS = 33; // 30 FPS smooth scrubbing

    // Wheel frame stepping
    private long _frameTicks = TimeSpan.TicksPerSecond / 30;
    private double _wheelBoost = 1;
    private DateTime _lastWheelTime;
    private bool? _wheelWasPlaying;
    private DispatcherTimer _wheelResumeTimer;
    private readonly string _translationFile;

    public ViewerPanel(ContextObject context)
    {
        InitializeComponent();
        LoadAndInsertGlassLayer();

        // apply global theme
        Resources.MergedDictionaries[0].MergedDictionaries.Clear();

        _context = context;

        mediaElement.MediaUriPlayer.LAVFilterDirectory = LAVFiltersPaths.Current;
        mediaElement.MediaUriPlayer.VideoDitherMatrix = VideoDither.Ranks;

        //ShowViedoControlContainer(null, null);
        viewerPanel.PreviewMouseMove += ShowViedoControlContainer;

        mediaElement.MediaUriPlayer.PlayerStateChanged += PlayerStateChanged;
        mediaElement.MediaOpened += MediaOpened;
        mediaElement.MediaEnded += MediaEnded;
        mediaElement.MediaFailed += MediaFailed;

        ShouldLoop = SettingHelper.Get("ShouldLoop", false, "QuickLook.Plugin.VideoViewer");
        UseHardwareAcceleration = SettingHelper.Get("UseHardwareAcceleration", false, "QuickLook.Plugin.VideoViewer");

        // Apply persisted HW/SW mode to the underlying player if supported.
        HardwareAccelerationModeChanged(UseHardwareAcceleration);

        _translationFile = Path.Combine(Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location), "Translations.config");
        buttonPlayPause.ToolTip = TranslationHelper.Get("BTN_PlayPause", _translationFile, failsafe: "Play/Pause");
        buttonLoop.ToolTip = TranslationHelper.Get("BTN_Loop", _translationFile, failsafe: "Loop");
        UpdateHardwareAccelerationToolTip();
        playbackSpeedComboBox.ToolTip = TranslationHelper.Get("BTN_PlaybackSpeed", _translationFile, failsafe: "Playback speed");
        buttonMute.ToolTip = TranslationHelper.Get("BTN_Volume", _translationFile, failsafe: "Volume");
        buttonTime.ToolTip = TranslationHelper.Get("BTN_Time", _translationFile, failsafe: "Time Elapsed/Remaining");

        buttonPlayPause.Click += TogglePlayPause;
        buttonLoop.Click += ToggleShouldLoop;
        buttonHardwareAcceleration.Click += ToggleHardwareAcceleration;
        playbackSpeedComboBox.SetValue(Popup.PlacementProperty, PlacementMode.Top);
        playbackSpeedComboBox.ItemsSource = new[] { 0.25, 0.5, 0.75, 1, 1.25, 1.5, 1.75, 2 };
        playbackSpeedComboBox.SelectedItem = mediaElement.SpeedRatio;
        playbackSpeedComboBox.SelectionChanged += PlaybackSpeedChanged;
        playbackSpeedComboBox.DropDownClosed += AutoHideViedoControlContainer;
        playbackSpeedComboBox.PreviewMouseRightButtonUp += (_, e) =>
        {
            playbackSpeedComboBox.SelectedItem = 1d;
            e.Handled = true;
        };

        // Listen on the preview window without taking focus from Explorer.
        Loaded += (_, _) =>
        {
            _window = Window.GetWindow(this);
            if (_window != null)
                _window.PreviewKeyDown += OnPlaybackKeyDown;
        };
        Unloaded += (_, _) => DetachKeyboardHandler();

        buttonTime.Click += (_, _) => buttonTime.Tag = (string)buttonTime.Tag == "Time" ? "Length" : "Time";
        buttonMute.Click += (_, _) => volumeSliderLayer.Visibility = Visibility.Visible;
        volumeSliderLayer.MouseDown += (_, _) => volumeSliderLayer.Visibility = Visibility.Collapsed;

        // Continuous drag scrubbing with audio preview (macOS Quick Look style)
        sliderProgress.PreviewMouseDown += (_, e) =>
        {
            if (e.ChangedButton != MouseButton.Left) return;

            _wasPlaying = mediaElement.IsPlaying;
            _isDraggingSlider = true;
            _lastSeekTime = DateTime.Now;

            // Capture mouse to allow drag outside slider bounds
            Mouse.Capture(sliderProgress);

            // The template disables IsMoveToPointEnabled, so seek on click too.
            // SetCurrentValue keeps the binding alive: assigning .Value removes it.
            var ratio = Math.Max(0, Math.Min(1, e.GetPosition(sliderProgress).X / sliderProgress.ActualWidth));
            var seek = sliderProgress.Minimum + (sliderProgress.Maximum - sliderProgress.Minimum) * ratio;
            mediaElement.MediaPosition = (long)seek;
            sliderProgress.SetCurrentValue(Slider.ValueProperty, seek);

            // Keep playing for immediate audio feedback (don't pause)
            e.Handled = true;
        };

        // Lost capture (Alt+Tab, another capture, a dialog) must end the drag,
        // otherwise every later mouse move keeps seeking.
        sliderProgress.LostMouseCapture += (_, _) =>
        {
            if (!_isDraggingSlider) return;

            _isDraggingSlider = false;
            if (_wasPlaying && !mediaElement.IsPlaying)
                mediaElement.Play();
            else if (!_wasPlaying && mediaElement.IsPlaying)
                mediaElement.Pause();
        };

        sliderProgress.PreviewMouseMove += (sender, e) =>
        {
            if (!_isDraggingSlider) return;

            if (sender is not Slider slider) return;

            // Calculate new position based on mouse X coordinate
            var position = e.GetPosition(slider);
            var ratio = Math.Max(0, Math.Min(1, position.X / slider.ActualWidth));
            var newValue = slider.Minimum + (slider.Maximum - slider.Minimum) * ratio;

            // Throttle seeks to avoid overwhelming the media player
            var now = DateTime.Now;
            if ((now - _lastSeekTime).TotalMilliseconds > SEEK_THROTTLE_MS)
            {
                // Seek with audio - this provides the scrubbing sound
                mediaElement.MediaPosition = (long)newValue;
                _lastSeekTime = now;

                // Play a tiny bit to hear audio at this position
                if (!mediaElement.IsPlaying)
                {
                    mediaElement.Play();
                }
            }

            // Update slider visual immediately for smooth tracking, without
            // replacing the MediaPosition binding.
            slider.SetCurrentValue(Slider.ValueProperty, newValue);

            e.Handled = true;
        };

        sliderProgress.PreviewMouseUp += (_, e) =>
        {
            if (!_isDraggingSlider) return;

            _isDraggingSlider = false;
            Mouse.Capture(null); // Release mouse capture

            // Resume playback state that was active before drag started
            if (_wasPlaying && !mediaElement.IsPlaying)
            {
                mediaElement.Play();
            }
            else if (!_wasPlaying && mediaElement.IsPlaying)
            {
                mediaElement.Pause();
            }

            e.Handled = true;
        };

        PreviewMouseWheel += OnPreviewMouseWheel;
    }

    private partial void LoadAndInsertGlassLayer();

    public bool HasVideo
    {
        get => _hasVideo;
        private set
        {
            if (value == _hasVideo) return;
            _hasVideo = value;
            OnPropertyChanged();
        }
    }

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

    public bool ShouldLoop
    {
        get => _shouldLoop;
        private set
        {
            if (value == _shouldLoop) return;
            _shouldLoop = value;
            OnPropertyChanged();
        }
    }

    public bool UseHardwareAcceleration
    {
        get => _useHardwareAcceleration;
        private set
        {
            if (value == _useHardwareAcceleration) return;
            _useHardwareAcceleration = value;
            OnPropertyChanged();
        }
    }

    public BitmapSource CoverArt
    {
        get => _coverArt;
        private set
        {
            if (ReferenceEquals(value, _coverArt)) return;
            if (value == null) return;
            _coverArt = value;
            OnPropertyChanged();
        }
    }

    public void Dispose()
    {
        DetachKeyboardHandler();
        if (mediaElement == null)
            return;

        // old plugin use an int-typed "Volume" config key ranged from 0 to 100. Let's use a new one here.
        SettingHelper.Set("VolumeDouble", LinearVolume, "QuickLook.Plugin.VideoViewer");
        SettingHelper.Set("ShouldLoop", ShouldLoop, "QuickLook.Plugin.VideoViewer");
        SettingHelper.Set("UseHardwareAcceleration", UseHardwareAcceleration, "QuickLook.Plugin.VideoViewer");

        _wheelResumeTimer?.Stop();
        _wheelResumeTimer = null;

        try
        {
            // Close already disposes the graph and allocator on the player thread.
            mediaElement.MediaUriPlayer.PlayerStateChanged -= PlayerStateChanged;
            mediaElement.Close();
            mediaElement = null;
        }
        catch (Exception e)
        {
            Debug.WriteLine(e);
        }

        _lyricTimer?.Stop();
        _lyricTimer = null;
        _lyricLines = null;
        _midiPlayer?.Dispose();
        _midiPlayer = null;
    }

    private void Panel_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed)
        {
            var wnd = Window.GetWindow(this);
            // Do not allow dragging when window is borderless (e.g. fullscreen)
            if (wnd?.WindowStyle == WindowStyle.None)
                return;

            wnd?.DragMove();
        }
    }

    public event PropertyChangedEventHandler PropertyChanged;

    private void MediaOpened(object o, RoutedEventArgs args)
    {
        if (mediaElement == null)
            return;

        HasVideo = mediaElement.HasVideo;
        if (mediaElement.SpeedRatio != 1d)
            SyncPlaybackSpeed();

        _context.IsBusy = false;
    }

    private void MediaFailed(object sender, MediaFailedEventArgs e)
    {
        ((MediaUriElement)sender).Dispatcher.BeginInvoke(new Action(() =>
        {
            _context.ViewerContent = new TextBlock()
            {
                Text = e.Exception.ToString(),
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center,
            };
            _context.IsBusy = false;
        }));
    }

    private void MediaEnded(object sender, RoutedEventArgs e)
    {
        if (mediaElement == null)
            return;

        mediaElement.MediaPosition = 0L;
        if (ShouldLoop)
        {
            IsPlaying = true;

            mediaElement.Play();
        }
        else
        {
            IsPlaying = false;

            mediaElement.Pause();
        }
    }

    private void ShowViedoControlContainer(object sender, MouseEventArgs e)
    {
        var show = (Storyboard)videoControlContainer.FindResource("ShowControlStoryboard");
        if (videoControlContainer.Opacity == 0d || videoControlContainer.Opacity == 1d)
            show.Begin();
    }

    private void AutoHideViedoControlContainer(object sender, EventArgs e)
    {
        if (!HasVideo)
            return;

        if (videoControlContainer.IsMouseOver || playbackSpeedComboBox.IsDropDownOpen)
            return;

        var hide = (Storyboard)videoControlContainer.FindResource("HideControlStoryboard");

        hide.Begin();
    }

    private void PlayerStateChanged(PlayerState oldState, PlayerState newState)
    {
        switch (newState)
        {
            case PlayerState.Playing:
                IsPlaying = true;
                break;

            case PlayerState.Paused:
            case PlayerState.Stopped:
            case PlayerState.Closed:
                IsPlaying = false;
                break;
        }
    }

    private void UpdateMeta(string path, MediaInfoNative info)
    {
        if (HasVideo)
            return;

        try
        {
            if (info == null)
                throw new NullReferenceException();

            var title = info.Get(StreamKind.General, 0, "Title");
            var artist = info.Get(StreamKind.General, 0, "Performer");
            var album = info.Get(StreamKind.General, 0, "Album");

            metaTitle.Text = !string.IsNullOrWhiteSpace(title) ? title : Path.GetFileName(path);
            metaArtists.Text = artist;
            metaAlbum.Text = album;

            // Extract cover art
            var coverData = info.Get(StreamKind.General, 0, "Cover_Data");
            var coverBytes = CoverDataExtractor.Extract(coverData);
            CoverArt = CoverDataExtractor.Extract(coverBytes);
        }
        catch (Exception e)
        {
            Debug.WriteLine(e);
            metaTitle.Text = Path.GetFileName(path);
            metaArtists.Text = metaAlbum.Text = string.Empty;
        }

        metaArtists.Visibility = string.IsNullOrEmpty(metaArtists.Text)
            ? Visibility.Collapsed
            : Visibility.Visible;
        metaAlbum.Visibility = string.IsNullOrEmpty(metaAlbum.Text)
            ? Visibility.Collapsed
            : Visibility.Visible;

        var lyricPath = Path.ChangeExtension(path, ".lrc");

        // Stop previous timer if any.
        _lyricTimer?.Stop();
        _lyricTimer = null;
        _lyricLines = null;

        if (File.Exists(lyricPath))
        {
            var buffer = File.ReadAllBytes(lyricPath);
            var encoding = CharsetDetector.DetectFromBytes(buffer).Detected?.Encoding ?? Encoding.Default;

            _lyricLines = [.. LrcHelper.ParseText(encoding.GetString(buffer))];
        }
        else
        {
            // Use embedded lyrics from MediaInfo if present.
            // Common tag: General/Lyrics (may contain LRC formatted content).
            var embeddedLyrics = info?.Get(StreamKind.General, 0, "Lyrics");

            // Only check whether the tag of lyrics is present by MediaInfo
            if (!string.IsNullOrWhiteSpace(embeddedLyrics))
            {
                var file = TagLib.File.Create(path);
                embeddedLyrics = file.Tag.Lyrics;

                // Check whether the tag of lyrics is present by TagLib#
                if (!string.IsNullOrWhiteSpace(embeddedLyrics))
                {
                    _lyricLines = [.. LrcHelper.ParseText(embeddedLyrics)];
                }
            }
        }

        if (_lyricLines != null && _lyricLines.Length != 0)
        {
            _lyricTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            _lyricTimer.Tick += (sender, e) =>
            {
                if (_lyricLines != null && _lyricLines.Length != 0)
                {
                    var lyric = LrcHelper.GetNearestLrc(_lyricLines, new TimeSpan(mediaElement.MediaPosition));
                    metaLyric.Text = lyric?.LrcText?.Trim();
                }
                else
                {
                    metaLyric.Text = null;
                    metaLyric.Visibility = Visibility.Collapsed;
                }
            };
            _lyricTimer.Start();

            metaLyric.Visibility = Visibility.Visible;
        }
        else
        {
            metaLyric.Visibility = Visibility.Collapsed;
        }
    }

    public double LinearVolume
    {
        get => mediaElement.Volume;
        set
        {
            mediaElement.Volume = value;
            OnPropertyChanged();
        }
    }

    private void ChangeVolume(double delta)
    {
        LinearVolume = Math.Max(0d, Math.Min(1d, LinearVolume + delta));
    }

    private void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (playbackSpeedComboBox.IsDropDownOpen)
            return;

        // Ctrl+wheel keeps the old volume behaviour; audio has no frames to step.
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control) || !HasVideo || _isDraggingSlider)
        {
            ChangeVolume(e.Delta / 120d * 0.04d);
            e.Handled = true;
            return;
        }

        // Wheel forward advances the video, wheel back rewinds.
        StepFrame(e.Delta > 0 ? 1 : -1);
        e.Handled = true;
    }

    private void StepFrame(int direction)
    {
        var now = DateTime.Now;

        // Continuous scrolling accelerates the step: every notch within 300 ms
        // multiplies it, capped so a long scroll does not jump across the file.
        if ((now - _lastWheelTime).TotalMilliseconds > 300)
            _wheelBoost = 1;
        else
            _wheelBoost = Math.Min(_wheelBoost * 1.5, 8);

        _lastWheelTime = now;

        // Pause while scrubbing, remember whether to resume afterwards.
        if (_wheelWasPlaying == null)
        {
            _wheelWasPlaying = mediaElement.IsPlaying;
            if (mediaElement.IsPlaying)
                mediaElement.Pause();
        }

        var step = (long)(_frameTicks * Math.Round(_wheelBoost));
        var target = mediaElement.MediaPosition + direction * step;
        target = Math.Max(0, Math.Min(mediaElement.MediaDuration, target));
        mediaElement.MediaPosition = target;

        if (_wheelResumeTimer == null)
        {
            _wheelResumeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
            _wheelResumeTimer.Tick += WheelResumeTimer_Tick;
        }

        _wheelResumeTimer.Stop();
        _wheelResumeTimer.Start();
    }

    private void WheelResumeTimer_Tick(object sender, EventArgs e)
    {
        _wheelResumeTimer?.Stop();

        if (_wheelWasPlaying == true)
            mediaElement.Play();

        _wheelWasPlaying = null;
        _wheelBoost = 1;
    }

    private static long ParseFrameTicks(MediaInfoNative info)
    {
        // FrameRate comes as "30.000" or "29.970 (30000/1001)".
        var rate = info?.Get(StreamKind.Video, 0, "FrameRate");
        if (!string.IsNullOrWhiteSpace(rate))
        {
            var head = rate.Split(' ')[0];
            if (double.TryParse(head, NumberStyles.Float, CultureInfo.InvariantCulture, out var fps)
                && fps > 1 && fps < 300)
                return (long)(TimeSpan.TicksPerSecond / fps);
        }

        return TimeSpan.TicksPerSecond / 30;
    }

    private void TogglePlayPause(object sender, EventArgs e)
    {
        if (mediaElement.IsPlaying)
            mediaElement.Pause();
        else
            mediaElement.Play();
    }

    private void ToggleShouldLoop(object sender, EventArgs e)
    {
        ShouldLoop = !ShouldLoop;
    }

    private void DetachKeyboardHandler()
    {
        if (_window == null)
            return;

        _window.PreviewKeyDown -= OnPlaybackKeyDown;
        _window = null;
    }

    private void OnPlaybackKeyDown(object sender, KeyEventArgs e)
    {
        if (!IsVisible || playbackSpeedComboBox.IsDropDownOpen ||
            (mediaElement?.Source == null && _midiPlayer == null) ||
            (e.OriginalSource != sender && !IsKeyboardFocusWithin))
            return;

        var modifiers = Keyboard.Modifiers;
        switch (e.Key)
        {
            case Key.Left or Key.Right when modifiers is ModifierKeys.Shift or ModifierKeys.Control:
                var seconds = modifiers == ModifierKeys.Shift ? 5 : 30;
                var delta = TimeSpan.FromSeconds(e.Key == Key.Left ? -seconds : seconds);
                SeekTo((_midiPlayer?.PositionTicks ?? mediaElement.MediaPosition) + delta.Ticks);
                break;
            case Key.Home or Key.End when modifiers == ModifierKeys.None:
                SeekTo(e.Key == Key.Home ? 0 : (long)sliderProgress.Maximum);
                break;
            case Key.OemPlus when modifiers is ModifierKeys.None or ModifierKeys.Shift:
            case Key.Add when modifiers == ModifierKeys.None:
                if (playbackSpeedComboBox.SelectedIndex < playbackSpeedComboBox.Items.Count - 1)
                    playbackSpeedComboBox.SelectedIndex++;
                break;
            case Key.OemMinus or Key.Subtract when modifiers == ModifierKeys.None:
                if (playbackSpeedComboBox.SelectedIndex > 0)
                    playbackSpeedComboBox.SelectedIndex--;
                break;
            case Key.D0 or Key.NumPad0 when modifiers == ModifierKeys.None:
                playbackSpeedComboBox.SelectedItem = 1d;
                break;
            default:
                return;
        }

        e.Handled = true;
        ShowViedoControlContainer(this, null);
    }

    private void SeekTo(long ticks)
    {
        var duration = (long)sliderProgress.Maximum;
        if (duration <= 0)
            return;

        ticks = Math.Max(0, Math.Min(duration, ticks));
        if (_midiPlayer != null)
            _midiPlayer.SeekTo(ticks);
        else
            mediaElement.MediaPosition = ticks;
    }

    private void PlaybackSpeedChanged(object sender, SelectionChangedEventArgs e)
    {
        if (mediaElement == null || playbackSpeedComboBox.SelectedItem is not double rate)
            return;

        if (_midiPlayer != null)
        {
            _midiPlayer.SetSpeed(rate);
            return;
        }

        if (rate == mediaElement.SpeedRatio)
            return;

        mediaElement.SpeedRatio = rate;
        SyncPlaybackSpeed();
    }

    private void SyncPlaybackSpeed()
    {
        // WPFMediaKit queues SetRate without checking its result. Read back on the same queue.
        var player = mediaElement.MediaUriPlayer;
        var requested = mediaElement.SpeedRatio;
        player.Dispatcher.BeginInvoke(() =>
        {
            var actual = player.SpeedRatio;
            Dispatcher.BeginInvoke(() =>
            {
                if (mediaElement == null || mediaElement.SpeedRatio != requested)
                    return;

                mediaElement.SpeedRatio = playbackSpeedComboBox.Items.Contains(actual) ? actual : 1d;
                playbackSpeedComboBox.SelectedItem = mediaElement.SpeedRatio;
            });
        });
    }

    private void ToggleHardwareAcceleration(object sender, EventArgs e)
    {
        UseHardwareAcceleration = !UseHardwareAcceleration;
        SettingHelper.Set("UseHardwareAcceleration", UseHardwareAcceleration, "QuickLook.Plugin.VideoViewer");
        UpdateHardwareAccelerationToolTip();
        HardwareAccelerationModeChanged(UseHardwareAcceleration);
    }

    private void UpdateHardwareAccelerationToolTip()
    {
        buttonHardwareAcceleration.ToolTip = UseHardwareAcceleration
            ? TranslationHelper.Get("BTN_HardwareAcceleration_Hardware", _translationFile,
                failsafe: "Hardware decoding is on (click to switch to software, automatically falls back to software decoding if unsupported)")
            : TranslationHelper.Get("BTN_HardwareAcceleration_Software", _translationFile,
                failsafe: "Software decoding is on (click to switch to hardware)");
    }

    private void HardwareAccelerationModeChanged(bool enable)
    {
        try
        {
            var player = mediaElement?.MediaUriPlayer;
            if (player == null) return;

            if (mediaElement.Source == null)
            {
                // No source loaded yet – just store the flag for the next Open
                player.Dispatcher.BeginInvoke(() =>
                    player.EnableLAVHardwareAcceleration = enable);
                return;
            }

            // Rebuild the graph and restore playback on the player's MTA thread.
            player.Dispatcher.BeginInvoke(() =>
                player.ApplyHardwareAcceleration(enable));
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
        }
    }

    /// <summary>
    /// Loads media for playback and applies video rotation from its metadata.
    /// </summary>
    public void LoadAndPlay(string path, MediaInfoNative info)
    {
        // Detect whether it is other playback formats
        if (!HasVideo)
        {
            string audioCodec = info?.Get(StreamKind.Audio, 0, "Format");

            if (audioCodec?.Equals("MIDI", StringComparison.OrdinalIgnoreCase) ?? false)
            {
                _midiPlayer = new MidiPlayer(this, _context);
                _midiPlayer.LoadAndPlay(path);
                return; // Midi player will handle the playback at all
            }
        }

        UpdateMeta(path, info);

        _frameTicks = ParseFrameTicks(info);

        // detect rotation
        _ = double.TryParse(info?.Get(StreamKind.Video, 0, "Rotation"), NumberStyles.Float, CultureInfo.InvariantCulture, out var rotation);
        if (Math.Abs(rotation) > 0.1d)
            mediaElement.LayoutTransform = new RotateTransform(rotation, 0.5d, 0.5d);

        mediaElement.Source = new Uri(path);
        // old plugin use an int-typed "Volume" config key ranged from 0 to 100. Let's use a new one here.
        LinearVolume = Math.Max(0d, Math.Min(1d, SettingHelper.Get("VolumeDouble", 1d, "QuickLook.Plugin.VideoViewer")));

        mediaElement.Play();
    }

    [NotifyPropertyChangedInvocator]
    protected virtual void OnPropertyChanged([CallerMemberName] string propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
