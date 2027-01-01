using Xunit;

namespace QuickLook.Plugin.VideoViewer;

public class VideoPlaybackShortcutsTests
{
    [Theory]
    [InlineData("J", nameof(VideoPlaybackCommand.SeekBackward))]
    [InlineData("K", nameof(VideoPlaybackCommand.TogglePlayPause))]
    [InlineData("L", nameof(VideoPlaybackCommand.SeekForward))]
    public void MapsSingleLetterShortcuts(string key, string expected)
    {
        Assert.Equal(expected, VideoPlaybackShortcuts.Resolve(key, hasModifiers: false, isRepeat: false).ToString());
    }

    [Theory]
    [InlineData("J")]
    [InlineData("K")]
    [InlineData("L")]
    public void IgnoresModifiedShortcuts(string key)
    {
        Assert.Equal(VideoPlaybackCommand.None,
            VideoPlaybackShortcuts.Resolve(key, hasModifiers: true, isRepeat: false));
    }

    [Fact]
    public void HoldingKDoesNotToggleRepeatedly()
    {
        Assert.Equal(VideoPlaybackCommand.None,
            VideoPlaybackShortcuts.Resolve("K", hasModifiers: false, isRepeat: true));
    }

    [Fact]
    public void SkipStepIsFiveSeconds()
    {
        Assert.Equal(5, VideoPlaybackShortcuts.SkipSeconds);
    }
}
