using QuickLook.Plugin.VideoViewer;
using Xunit;

namespace QuickLook.Plugin.VideoViewer.Tests;

public class VideoDecodePolicyTests
{
    [Theory]
    [InlineData("VP9", "1", "RGB", "")] // Wallpaper Engine gbrp preview
    [InlineData("VP9", "1", "YUV", "4:4:4")]
    [InlineData("VP9", "3", "YUV", "4:4:4")]
    [InlineData("vp9", " 1 ", " RGB ", null)]
    public void SelectsSoftwareForVp9444(string format, string profile, string colorSpace, string chromaSubsampling)
    {
        Assert.True(VideoDecodePolicy.RequiresSoftwareDecoding(format, profile, colorSpace, chromaSubsampling));
    }

    [Theory]
    [InlineData("VP9", "0", "", "4:2:0")]
    [InlineData("VP9", "2", "YUV", "4:2:0")]
    [InlineData("AV1", "Main@L5.0", "YUV", "4:2:0")]
    [InlineData("VP8", "", "", "")]
    [InlineData("HEVC", "Main 10", "YUV", "4:2:0")]
    [InlineData("", "", "", "")]
    [InlineData(null, null, null, null)]
    public void KeepsHardwareForOtherFormats(string format, string profile, string colorSpace, string chromaSubsampling)
    {
        Assert.False(VideoDecodePolicy.RequiresSoftwareDecoding(format, profile, colorSpace, chromaSubsampling));
    }
}
