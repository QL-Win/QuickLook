namespace QuickLook.Plugin.VideoViewer;

internal enum VideoPlaybackCommand
{
    None,
    SeekBackward,
    SeekForward,
    TogglePlayPause,
}

internal static class VideoPlaybackShortcuts
{
    internal const int SkipSeconds = 5;

    internal static VideoPlaybackCommand Resolve(string keyName, bool hasModifiers, bool isRepeat)
    {
        if (hasModifiers)
            return VideoPlaybackCommand.None;

        return keyName switch
        {
            "J" => VideoPlaybackCommand.SeekBackward,
            "L" => VideoPlaybackCommand.SeekForward,
            "K" when !isRepeat => VideoPlaybackCommand.TogglePlayPause,
            _ => VideoPlaybackCommand.None,
        };
    }
}
