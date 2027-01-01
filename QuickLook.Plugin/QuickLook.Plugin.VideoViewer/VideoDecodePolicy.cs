using System;

namespace QuickLook.Plugin.VideoViewer;

internal static class VideoDecodePolicy
{
    // Hardware VP9 decoding does not handle 4:4:4 (Profile 1/3, RGB/gbrp):
    // the graph opens, but no frame reaches the renderer. Use the software
    // decoder for those files only; leave the user's H/W preference untouched.
    internal static bool RequiresSoftwareDecoding(
        string format, string profile, string colorSpace, string chromaSubsampling)
    {
        if (!string.Equals(format?.Trim(), "VP9", StringComparison.OrdinalIgnoreCase))
            return false;

        profile = profile?.Trim();
        if (profile == "1" || profile == "3")
            return true;

        if (string.Equals(colorSpace?.Trim(), "RGB", StringComparison.OrdinalIgnoreCase))
            return true;

        return chromaSubsampling?.Trim().StartsWith("4:4:4", StringComparison.Ordinal) == true;
    }
}
