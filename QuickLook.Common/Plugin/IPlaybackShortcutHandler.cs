namespace QuickLook.Common.Plugin;

/// <summary>
/// Implemented by viewers that accept playback shortcuts forwarded while their
/// QuickLook preview window is focused.
/// </summary>
public interface IPlaybackShortcutHandler
{
    bool HandlePlaybackShortcut(string key);
}
