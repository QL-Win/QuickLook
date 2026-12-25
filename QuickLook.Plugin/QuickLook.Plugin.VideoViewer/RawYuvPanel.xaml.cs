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

using QuickLook.Common.Helpers;
using QuickLook.Common.Plugin;
using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace QuickLook.Plugin.VideoViewer;

public partial class RawYuvPanel : UserControl, IDisposable
{
    private readonly string _path;
    private readonly ContextObject _context;
    private readonly RawYuvProbe _probe;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Stopwatch _clock = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(8) };

    private FileStream _stream;
    private RawYuvReader _reader;
    private RawYuvFormat _format;
    private WriteableBitmap _bitmap;
    private long _count, _index, _start;
    private double _fps;
    private bool _rendering, _updating, _autoPlay;
    private string _truncation;

    internal RawYuvPanel(string path, ContextObject context, RawYuvProbe probe)
    {
        InitializeComponent();
        _path = path;
        _context = context;
        _probe = probe;
        _timer.Tick += Tick;
        FrameWidth.ToolTip = T("Width");
        FrameHeight.ToolTip = T("Height");
        Layout.ItemsSource = YuvPixelFormat.All;
        PitchLabel.Text = T("Stride");
        PitchPanel.ToolTip = T("StrideHelp");
        Previous.ToolTip = T("Previous");
        Next.ToolTip = T("Next");
        Play.ToolTip = T("PlayPause");
        Range.Items.Add(T("Limited"));
        Range.Items.Add(T("Full"));
        Range.SelectedIndex = 0;
        Apply.Content = T("Apply");
    }

    private static string T(string key) => TranslationHelper.Get("YUV_" + key,
        Path.Combine(Path.GetDirectoryName(typeof(RawYuvPanel).Assembly.Location), "Translations.config"));

    internal async void LoadPreview()
    {
        var token = _lifetime.Token;
        try
        {
            _stream = await Task.Run(() => RawYuvFormat.Open(_path), token);
            if (token.IsCancellationRequested)
            {
                _stream.Dispose();
                return;
            }
            await Task.Run(() => _probe.Detect(_stream, token), token);
            if (token.IsCancellationRequested)
                return;

            FrameWidth.Text = _probe.Width == 0 ? "" : _probe.Width.ToString();
            FrameHeight.Text = _probe.Height == 0 ? "" : _probe.Height.ToString();
            Layout.SelectedItem = _probe.Pixel ?? YuvPixelFormat.All[0];
            Pitch.Text = _probe.Strides;
            Matrix.SelectedIndex = (int)_probe.Matrix;
            Range.SelectedIndex = _probe.FullRange ? 1 : 0;
            Rate.Text = (_probe.Fps ?? 30).ToString(CultureInfo.InvariantCulture);

            if (_probe.Warning != null)
                Warn(_probe.Warning);
            else
                Configure(true);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception e)
        {
            if (!token.IsCancellationRequested)
                Failed(e);
        }
    }

    private void Configure(bool initial)
    {
        Pause();
        if (!int.TryParse(FrameWidth.Text, out int width) || !int.TryParse(FrameHeight.Text, out int height)
            || !RawYuvFormat.ValidSize(width, height))
        {
            Warn("Size");
            return;
        }

        var format = RawYuvFormat.Create(width, height, (YuvPixelFormat)Layout.SelectedItem, Pitch.Text);
        if (format == null)
        {
            Warn("StrideHelp");
            return;
        }

        long count = _probe.Length / format.FrameBytes;
        if (count == 0)
        {
            Warn("Check");
            return;
        }

        RatePanel.Visibility = count > 1 ? Visibility.Visible : Visibility.Collapsed;
        if (!RawYuvProbe.TryParseRate(Rate.Text, out double fps))
        {
            RatePanel.Visibility = Visibility.Visible;
            Warn("Rate");
            return;
        }

        string layout = $"{width}×{height}  {format.Pixel.Name}";
        string confirmation = layout + "/" + Pitch.Text;
        if (_probe.Length % format.FrameBytes != 0 && _truncation != confirmation)
        {
            _truncation = confirmation;
            Warn("Truncated");
            return;
        }

        _truncation = null;
        bool sameLayout = format.SameLayout(_format);
        if (!sameLayout)
        {
            Picture.Source = null;
            _bitmap = null;
        }
        _format = format;
        _reader = new RawYuvReader(_stream, format, (YuvMatrix)Matrix.SelectedIndex, Range.SelectedIndex == 1);
        _fps = fps;
        _count = count;
        _index = sameLayout ? _index : 0;
        _autoPlay = initial && count > 1;
        _updating = true;
        Timeline.Maximum = count - 1;
        _updating = false;
        Settings.Visibility = Message.Visibility = Visibility.Collapsed;
        Controls.Visibility = Visibility.Visible;
        Playback.Visibility = count > 1 ? Visibility.Visible : Visibility.Collapsed;
        bool assumed = !_probe.Fps.HasValue && fps == 30;
        Parameters.Content = layout + (count > 1 ? $"  {(assumed ? "≈" : "")}{fps:g} fps" : "") + "  ⚙";
        Parameters.ToolTip = count > 1 && assumed ? T("Assumed") : layout;
        Render();
    }

    private void Warn(string key)
    {
        Pause();
        Message.Text = T(key);
        Settings.Visibility = Message.Visibility = Visibility.Visible;
        _context.IsBusy = false;
    }

    private void Failed(Exception e)
    {
        Debug.WriteLine(e);
        Warn(e is InvalidDataException ? "Check" : "Failed");
    }

    // Serialize work. A seek during decoding supersedes the pending frame, never the displayed bitmap.
    private async void Render()
    {
        if (_rendering || _lifetime.IsCancellationRequested)
            return;

        _rendering = true;
        var token = _lifetime.Token;
        try
        {
            while (!token.IsCancellationRequested)
            {
                var reader = _reader;
                long index = _index;
                int[] pixels;
                try
                {
                    pixels = await Task.Run(() => reader.Read(index, token), token);
                }
                catch (Exception) when (reader != _reader || index != _index)
                {
                    continue;
                }

                if (token.IsCancellationRequested)
                    return;
                if (reader != _reader || index != _index)
                    continue;

                int w = _format.Width, h = _format.Height;
                if (_bitmap == null || _bitmap.PixelWidth != w || _bitmap.PixelHeight != h)
                {
                    _bitmap = new WriteableBitmap(w, h, 96, 96, PixelFormats.Bgr32, null);
                    Picture.Source = _bitmap;
                }
                _bitmap.WritePixels(new Int32Rect(0, 0, w, h), pixels, w * 4, 0);
                _updating = true;
                Timeline.Value = index;
                _updating = false;
                Counter.Text = $"{index + 1} / {_count}";
                Previous.IsEnabled = index > 0;
                Next.IsEnabled = index < _count - 1;
                _context.IsBusy = false;
                if (_autoPlay)
                    Start();
                else if (index == _count - 1)
                    Pause();
                break;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception e)
        {
            if (!token.IsCancellationRequested)
                Failed(e);
        }
        finally
        {
            _rendering = false;
        }
    }

    private void Start()
    {
        _autoPlay = false;
        _start = _index;
        _clock.Restart();
        _timer.Start();
        Play.Content = "\uE769";
    }

    private void Pause()
    {
        _autoPlay = false;
        _timer.Stop();
        _clock.Stop();
        Play.Content = "\uE768";
    }

    private void Tick(object sender, EventArgs e)
    {
        if (_rendering)
            return;

        long target = Math.Min(_count - 1, _start + (long)(_clock.Elapsed.TotalSeconds * _fps));
        if (target == _index)
            return;

        _index = target;
        Render();
    }

    private void Play_Click(object sender, RoutedEventArgs e)
    {
        if (_timer.IsEnabled || _autoPlay)
            Pause();
        else if (_index == _count - 1)
        {
            _index = 0;
            _autoPlay = true;
            Render();
        }
        else
            Start();
    }

    private void Seek(long index)
    {
        Pause();
        _index = Math.Max(0, Math.Min(index, _count - 1));
        Render();
    }

    private void Previous_Click(object sender, RoutedEventArgs e) => Seek(_index - 1);

    private void Next_Click(object sender, RoutedEventArgs e) => Seek(_index + 1);

    private void Timeline_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_updating && _reader != null)
            Seek((long)Math.Round(e.NewValue));
    }

    private void Parameters_Click(object sender, RoutedEventArgs e)
    {
        Pause();
        Settings.Visibility = Settings.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        Message.Visibility = Visibility.Collapsed;
    }

    private void Controls_SizeChanged(object sender, SizeChangedEventArgs e) =>
        DockPanel.SetDock(Parameters, e.NewSize.Width < 560 ? Dock.Bottom : Dock.Right);

    private void Apply_Click(object sender, RoutedEventArgs e) => Configure(false);

    private void Settings_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            Configure(false);
        }
    }

    public void Dispose()
    {
        if (_lifetime.IsCancellationRequested)
            return;

        Pause();
        _timer.Tick -= Tick;
        _lifetime.Cancel();
        _stream?.Dispose();
        _lifetime.Dispose();
        Picture.Source = null;
        _reader = null;
        _bitmap = null;
    }
}
