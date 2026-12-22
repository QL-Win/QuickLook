// SPDX-License-Identifier: 0BSD

using System;

namespace QuickLook.Sdk;

/// <summary>Outcome of a preview request.</summary>
public enum PreviewResult
{
    /// <summary>Delivered to an older QuickLook that reports no outcome.</summary>
    Sent,

    /// <summary>The preview window shows the file.</summary>
    Opened,

    /// <summary>The preview window was closed.</summary>
    Closed,

    /// <summary>The preview window already showed the file.</summary>
    Unchanged,

    /// <summary>Nothing to do, for example a switch while no preview is open.</summary>
    Ignored,

    /// <summary>Skipped because a newer show request on the same client followed.</summary>
    Superseded,

    /// <summary>The request was carried out.</summary>
    Done,
}

/// <summary>Why this client no longer owns the preview.</summary>
public enum CloseReason
{
    /// <summary>The window was closed.</summary>
    Closed,

    /// <summary>Another source, such as Explorer or another client, now shows a different file.</summary>
    Replaced,

    /// <summary>The window was pinned and is no longer controlled.</summary>
    Detached,
}

/// <summary>Error codes shared by all QuickLook SDKs.</summary>
public enum QuickLookError
{
    /// <summary>QuickLook is not running.</summary>
    NotRunning,

    /// <summary>The pipe stayed busy for the whole timeout.</summary>
    Busy,

    /// <summary>No response arrived in time.</summary>
    Timeout,

    /// <summary>QuickLook closed the connection; the next call reconnects.</summary>
    Disconnected,

    /// <summary>Not available with this QuickLook version or platform.</summary>
    Unsupported,

    /// <summary><see cref="QuickLookClient.Launch"/> found no usable QuickLook.exe.</summary>
    NotInstalled,

    /// <summary>QuickLook could not parse the request.</summary>
    InvalidRequest,

    /// <summary>QuickLook does not implement the operation.</summary>
    UnknownOp,

    /// <summary>A parameter is missing or invalid, for example a relative path.</summary>
    InvalidArgument,

    /// <summary>The path does not exist.</summary>
    NotFound,

    /// <summary>The file type is excluded by the extension filter in the user's QuickLook settings.</summary>
    Filtered,

    /// <summary>Unexpected failure inside QuickLook.</summary>
    Internal,

    /// <summary>QuickLook sent a malformed message.</summary>
    Protocol,
}

/// <summary>A request to QuickLook failed.</summary>
public sealed class QuickLookException : Exception
{
    /// <summary>Creates the exception.</summary>
    public QuickLookException(QuickLookError error, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        Error = error;
    }

    /// <summary>The reason of the failure.</summary>
    public QuickLookError Error { get; }
}

/// <summary>Options for <see cref="QuickLookClient.ToggleAsync"/> and <see cref="QuickLookClient.OpenAsync"/>.</summary>
public sealed class PreviewOptions
{
    /// <summary>Keep the window above other windows.</summary>
    public bool Topmost { get; set; }

    /// <summary>Detach the window right after opening, as if the user clicked "prevent closing".</summary>
    public bool Pin { get; set; }
}

/// <summary>State of the preview window.</summary>
public sealed class QuickLookState
{
    internal QuickLookState(bool isVisible, bool isOwned, string? path)
    {
        IsVisible = isVisible;
        IsOwned = isOwned;
        Path = path;
    }

    /// <summary>Whether the preview window is open. Detached windows do not count.</summary>
    public bool IsVisible { get; }

    /// <summary>Whether this client owns the preview.</summary>
    public bool IsOwned { get; }

    /// <summary>The previewed file, or null when no preview is visible.</summary>
    public string? Path { get; }
}

/// <summary>The running QuickLook.</summary>
public sealed class QuickLookServerInfo
{
    internal QuickLookServerInfo(int protocol, int processId, string version)
    {
        Protocol = protocol;
        ProcessId = processId;
        Version = version;
    }

    /// <summary>2, or 1 when only an older QuickLook is running.</summary>
    public int Protocol { get; }

    /// <summary>Process ID, or 0 with protocol 1.</summary>
    public int ProcessId { get; }

    /// <summary>QuickLook version, or an empty string with protocol 1.</summary>
    public string Version { get; }
}

/// <summary>Data of <see cref="QuickLookClient.PreviewClosed"/>.</summary>
public sealed class PreviewClosedEventArgs : EventArgs
{
    internal PreviewClosedEventArgs(CloseReason reason)
    {
        Reason = reason;
    }

    /// <summary>Why this client no longer owns the preview.</summary>
    public CloseReason Reason { get; }
}

/// <summary>Options for <see cref="QuickLookClient"/>.</summary>
public sealed class QuickLookClientOptions
{
    /// <summary>Name of the application, shown in QuickLook's logs.</summary>
    public string? AppName { get; set; }

    /// <summary>Version of the application.</summary>
    public string? AppVersion { get; set; }

    /// <summary>
    /// This process handles its own keys, so QuickLook ignores its hotkeys while a window of this process
    /// is in the foreground. Only needed by file managers that QuickLook supports natively.
    /// </summary>
    public bool KeyboardHost { get; set; }

    /// <summary>Use the v1 pipe of older QuickLook versions. On by default.</summary>
    public bool V1Fallback { get; set; } = true;

    /// <summary>Connect and response timeout. Three seconds by default.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(3);
}
