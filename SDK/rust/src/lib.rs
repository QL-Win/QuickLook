//! Drive the [QuickLook](https://github.com/QL-Win/QuickLook) preview window from a file manager
//! or any other application, using QuickLook interop protocol 2
//! ([specification](https://github.com/QL-Win/QuickLook/blob/master/sdk/protocol/PROTOCOL.md)).
//!
//! ```no_run
//! let client = quicklook_win::Client::new(quicklook_win::ClientOptions::new("MyFileManager"));
//!
//! // Space pressed on a file
//! client.toggle(r"C:\Photos\cat.jpg")?;
//!
//! // Selection changed; ignored unless a preview is open
//! client.switch(r"C:\Photos\dog.jpg")?;
//! # Ok::<(), quicklook_win::Error>(())
//! ```
//!
//! QuickLook does not have to be running when the client is created: it connects on the first
//! request and reconnects after QuickLook restarts. Older QuickLook versions are driven through
//! their v1 pipe, which reports no results ([`PreviewResult::Sent`]). On platforms other than
//! Windows the crate compiles, and every request fails with [`ErrorKind::Unsupported`].

#![warn(missing_docs)]

use std::fmt;
use std::io;
use std::path::{Path, PathBuf};
use std::sync::mpsc;
use std::time::Duration;

mod json;

#[cfg(windows)]
mod windows;
#[cfg(windows)]
use windows as imp;

#[cfg(not(windows))]
mod unsupported;
#[cfg(not(windows))]
use unsupported as imp;

/// Result type of this crate.
pub type Result<T> = std::result::Result<T, Error>;

/// Options for [`Client::new`].
#[derive(Debug, Clone)]
pub struct ClientOptions {
    pub(crate) app_name: String,
    pub(crate) app_version: String,
    pub(crate) keyboard_host: bool,
    pub(crate) v1_fallback: bool,
    pub(crate) timeout: Duration,
}

impl ClientOptions {
    /// Options for an application with the given name, which appears in QuickLook's logs.
    pub fn new(app_name: impl Into<String>) -> Self {
        ClientOptions {
            app_name: app_name.into(),
            app_version: String::new(),
            keyboard_host: false,
            v1_fallback: true,
            timeout: Duration::from_secs(3),
        }
    }

    /// Version of the application.
    pub fn app_version(mut self, version: impl Into<String>) -> Self {
        self.app_version = version.into();
        self
    }

    /// This process handles its own keys, so QuickLook ignores its hotkeys while a window of this
    /// process is in the foreground. Only needed by file managers that QuickLook supports natively.
    /// The client then keeps reconnecting in the background.
    pub fn keyboard_host(mut self, yes: bool) -> Self {
        self.keyboard_host = yes;
        self
    }

    /// Use the v1 pipe of older QuickLook versions. On by default.
    pub fn v1_fallback(mut self, yes: bool) -> Self {
        self.v1_fallback = yes;
        self
    }

    /// Connect and response timeout. Three seconds by default.
    pub fn timeout(mut self, timeout: Duration) -> Self {
        self.timeout = timeout;
        self
    }
}

/// Outcome of a preview request.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash)]
pub enum PreviewResult {
    /// Delivered without waiting, by [`Request::no_wait`] or to an older QuickLook.
    Sent,
    /// The preview window shows the file.
    Opened,
    /// The preview window was closed.
    Closed,
    /// The preview window already showed the file.
    Unchanged,
    /// Nothing to do, for example a switch while no preview is open.
    Ignored,
    /// Skipped because a newer show request on the same client followed.
    Superseded,
    /// The request was carried out.
    Done,
}

impl PreviewResult {
    /// The protocol name, for example `"opened"`.
    pub fn as_str(self) -> &'static str {
        match self {
            PreviewResult::Sent => "sent",
            PreviewResult::Opened => "opened",
            PreviewResult::Closed => "closed",
            PreviewResult::Unchanged => "unchanged",
            PreviewResult::Ignored => "ignored",
            PreviewResult::Superseded => "superseded",
            PreviewResult::Done => "done",
        }
    }
}

/// Why this client no longer owns the preview.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash)]
pub enum CloseReason {
    /// The window was closed.
    Closed,
    /// Another source, such as Explorer or another client, now shows a different file.
    Replaced,
    /// The window was pinned and is no longer controlled.
    Detached,
}

/// Notification from QuickLook, see [`Client::events`].
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash)]
pub enum Event {
    /// Connected to QuickLook.
    Connected,
    /// The connection was lost, for example because QuickLook exited. Any preview is gone.
    Disconnected,
    /// This client no longer owns the preview.
    PreviewClosed(CloseReason),
}

/// State of the preview window.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct State {
    /// Whether the preview window is open. Detached windows do not count.
    pub visible: bool,
    /// Whether this client owns the preview.
    pub owned: bool,
    /// The previewed file, or `None` when no preview is visible.
    pub path: Option<PathBuf>,
}

impl State {
    /// Encodes the preview state as a single JSON object, as printed by `quicklook-cli state`.
    pub fn to_json(&self) -> String {
        let mut out = format!(r#"{{"visible":{},"owned":{},"path":"#, self.visible, self.owned);
        match &self.path {
            Some(path) => json::write_string(&mut out, &path.to_string_lossy()),
            None => out.push_str("null"),
        }
        out.push('}');
        out
    }
}

/// The running QuickLook.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct ServerInfo {
    /// 2, or 1 when only an older QuickLook is running.
    pub protocol: u32,
    /// Process ID, or 0 with protocol 1.
    pub pid: u32,
    /// QuickLook version, or empty with protocol 1.
    pub version: String,
}

/// Error codes shared by all QuickLook SDKs.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash)]
#[non_exhaustive]
pub enum ErrorKind {
    /// QuickLook is not running.
    NotRunning,
    /// The pipe stayed busy for the whole timeout.
    Busy,
    /// No response arrived in time.
    Timeout,
    /// QuickLook closed the connection; the next request reconnects.
    Disconnected,
    /// Not available with this QuickLook version or platform.
    Unsupported,
    /// [`launch`] found no usable QuickLook.exe.
    NotInstalled,
    /// QuickLook could not parse the request.
    InvalidRequest,
    /// QuickLook does not implement the operation.
    UnknownOp,
    /// A parameter is missing or invalid, for example a relative path.
    InvalidArg,
    /// The path does not exist.
    NotFound,
    /// The file type is excluded by the extension filter in the user's QuickLook settings.
    Filtered,
    /// Unexpected failure inside QuickLook.
    Internal,
    /// QuickLook sent a malformed message.
    Protocol,
    /// An operating system call failed.
    Io,
}

impl ErrorKind {
    /// The protocol name, for example `"not_found"`.
    pub fn as_str(self) -> &'static str {
        match self {
            ErrorKind::NotRunning => "not_running",
            ErrorKind::Busy => "busy",
            ErrorKind::Timeout => "timeout",
            ErrorKind::Disconnected => "disconnected",
            ErrorKind::Unsupported => "unsupported",
            ErrorKind::NotInstalled => "not_installed",
            ErrorKind::InvalidRequest => "invalid_request",
            ErrorKind::UnknownOp => "unknown_op",
            ErrorKind::InvalidArg => "invalid_arg",
            ErrorKind::NotFound => "not_found",
            ErrorKind::Filtered => "filtered",
            ErrorKind::Internal => "internal",
            ErrorKind::Protocol => "protocol",
            ErrorKind::Io => "io",
        }
    }
}

/// A failed request.
#[derive(Debug)]
pub struct Error {
    kind: ErrorKind,
    message: String,
    source: Option<io::Error>,
}

impl Error {
    pub(crate) fn new(kind: ErrorKind, message: impl Into<String>) -> Self {
        Error { kind, message: message.into(), source: None }
    }

    pub(crate) fn io(source: io::Error) -> Self {
        Error { kind: ErrorKind::Io, message: source.to_string(), source: Some(source) }
    }

    /// The reason of the failure.
    pub fn kind(&self) -> ErrorKind {
        self.kind
    }

    /// Description of the failure; for errors reported by QuickLook, the message it sent.
    pub fn message(&self) -> &str {
        &self.message
    }
}

impl fmt::Display for Error {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        write!(f, "{}: {}", self.kind.as_str(), self.message)
    }
}

impl std::error::Error for Error {
    fn source(&self) -> Option<&(dyn std::error::Error + 'static)> {
        self.source.as_ref().map(|e| e as _)
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub(crate) enum Op {
    Toggle,
    Open,
    Switch,
    Close,
    Reload,
    Fullscreen,
    Pin,
}

impl Op {
    pub(crate) fn name(self) -> &'static str {
        match self {
            Op::Toggle => "preview.toggle",
            Op::Open => "preview.open",
            Op::Switch => "preview.switch",
            Op::Close => "preview.close",
            Op::Reload => "preview.reload",
            Op::Fullscreen => "preview.fullscreen",
            Op::Pin => "preview.pin",
        }
    }
}

/// A preview request with options, for [`Client::send`].
///
/// ```no_run
/// # let client = quicklook_win::Client::new(quicklook_win::ClientOptions::new("MyFileManager"));
/// use quicklook_win::Request;
///
/// client.send(&Request::open(r"C:\Photos\cat.jpg").topmost())?;
/// client.send(&Request::switch(r"C:\Photos\dog.jpg").no_wait())?;
/// # Ok::<(), quicklook_win::Error>(())
/// ```
#[derive(Debug, Clone)]
pub struct Request {
    pub(crate) op: Op,
    pub(crate) path: Option<PathBuf>,
    pub(crate) topmost: bool,
    pub(crate) pin: bool,
    pub(crate) wait: bool,
}

impl Request {
    fn new(op: Op, path: Option<PathBuf>) -> Self {
        Request { op, path, topmost: false, pin: false, wait: true }
    }

    /// Closes the preview if it is showing `path`, otherwise opens it. Bind it to Space.
    pub fn toggle(path: impl Into<PathBuf>) -> Self {
        Request::new(Op::Toggle, Some(path.into()))
    }

    /// Shows `path`, opening the window if needed.
    pub fn open(path: impl Into<PathBuf>) -> Self {
        Request::new(Op::Open, Some(path.into()))
    }

    /// Shows `path` if a preview is open. Send it whenever the selection changes.
    pub fn switch(path: impl Into<PathBuf>) -> Self {
        Request::new(Op::Switch, Some(path.into()))
    }

    /// Closes the preview window.
    pub fn close() -> Self {
        Request::new(Op::Close, None)
    }

    /// Reloads the previewed file.
    pub fn reload() -> Self {
        Request::new(Op::Reload, None)
    }

    /// Switches fullscreen on or off.
    pub fn fullscreen() -> Self {
        Request::new(Op::Fullscreen, None)
    }

    /// Detaches the preview window, which then stays open on its own.
    pub fn pin() -> Self {
        Request::new(Op::Pin, None)
    }

    /// Toggle and open: keep the window above other windows.
    pub fn topmost(mut self) -> Self {
        self.topmost = true;
        self
    }

    /// Toggle and open: detach the window right after opening.
    pub fn pinned(mut self) -> Self {
        self.pin = true;
        self
    }

    /// Do not wait for the result, which is then [`PreviewResult::Sent`].
    pub fn no_wait(mut self) -> Self {
        self.wait = false;
        self
    }
}

/// Drives the QuickLook preview window. Thread-safe; share it with `Arc`.
///
/// While QuickLook is not running, [`switch`](Client::switch), [`close`](Client::close),
/// [`reload`](Client::reload), [`fullscreen`](Client::fullscreen) and [`pin`](Client::pin)
/// succeed with [`PreviewResult::Ignored`], because no preview can be open.
pub struct Client {
    inner: imp::Client,
}

impl Client {
    /// Creates a client. Never connects or fails here.
    pub fn new(options: ClientOptions) -> Self {
        Client { inner: imp::Client::new(options) }
    }

    /// Sends a request built with [`Request`].
    pub fn send(&self, request: &Request) -> Result<PreviewResult> {
        self.inner.send(request)
    }

    /// Closes the preview if it is showing `path`, otherwise opens it.
    pub fn toggle(&self, path: impl AsRef<Path>) -> Result<PreviewResult> {
        self.send(&Request::toggle(path.as_ref()))
    }

    /// Shows `path`, opening the window if needed.
    pub fn open(&self, path: impl AsRef<Path>) -> Result<PreviewResult> {
        self.send(&Request::open(path.as_ref()))
    }

    /// Shows `path` if a preview is open.
    pub fn switch(&self, path: impl AsRef<Path>) -> Result<PreviewResult> {
        self.send(&Request::switch(path.as_ref()))
    }

    /// Closes the preview window.
    pub fn close(&self) -> Result<PreviewResult> {
        self.send(&Request::close())
    }

    /// Reloads the previewed file.
    pub fn reload(&self) -> Result<PreviewResult> {
        self.send(&Request::reload())
    }

    /// Switches fullscreen on or off.
    pub fn fullscreen(&self) -> Result<PreviewResult> {
        self.send(&Request::fullscreen())
    }

    /// Detaches the preview window.
    pub fn pin(&self) -> Result<PreviewResult> {
        self.send(&Request::pin())
    }

    /// Reads the state of the preview window. [`ErrorKind::Unsupported`] with an older QuickLook.
    pub fn state(&self) -> Result<State> {
        self.inner.state()
    }

    /// Describes the running QuickLook.
    pub fn server_info(&self) -> Result<ServerInfo> {
        self.inner.server_info()
    }

    /// Connects now instead of on the first request. [`ErrorKind::Unsupported`] means only an
    /// older QuickLook is running; previews still work then.
    pub fn connect(&self) -> Result<()> {
        self.inner.connect()
    }

    /// Starts delivering events to the returned receiver, replacing any earlier receiver.
    /// Events that occur before this call are dropped.
    pub fn events(&self) -> mpsc::Receiver<Event> {
        self.inner.events()
    }
}

/// Whether QuickLook is running, any version.
pub fn is_running() -> bool {
    imp::is_running()
}

/// Starts QuickLook and previews `path`. Only call this when the user asked for it.
/// Fails with [`ErrorKind::NotInstalled`] if no QuickLook.exe is registered.
pub fn launch(path: impl AsRef<Path>) -> Result<()> {
    imp::launch(path.as_ref())
}

/// Toggles the preview of `path` without a client and without waiting for the result.
pub fn toggle_once(path: impl AsRef<Path>) -> Result<()> {
    imp::toggle_once(path.as_ref())
}
