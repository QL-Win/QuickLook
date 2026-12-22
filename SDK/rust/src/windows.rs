//! Windows implementation: overlapped named pipe I/O and one reader thread per client.

use crate::json::{self, Value};
use crate::{
    ClientOptions, CloseReason, Error, ErrorKind, Event, Op, PreviewResult, Request, Result, ServerInfo, State,
};
use std::ffi::{c_void, OsString};
use std::os::windows::ffi::OsStringExt;
use std::path::{Path, PathBuf};
use std::ptr;
use std::sync::mpsc;
use std::sync::{Arc, Condvar, Mutex, MutexGuard};
use std::thread::JoinHandle;
use std::time::{Duration, Instant};

type Handle = *mut c_void;
type Bool = i32;

const INVALID_HANDLE_VALUE: Handle = -1isize as Handle;
const GENERIC_READ: u32 = 0x8000_0000;
const GENERIC_WRITE: u32 = 0x4000_0000;
const OPEN_EXISTING: u32 = 3;
const FILE_FLAG_OVERLAPPED: u32 = 0x4000_0000;
const ERROR_FILE_NOT_FOUND: i32 = 2;
const ERROR_SEM_TIMEOUT: i32 = 121;
const ERROR_PIPE_BUSY: i32 = 231;
const ERROR_IO_PENDING: i32 = 997;
const WAIT_OBJECT_0: u32 = 0;
const WAIT_TIMEOUT: u32 = 258;
const INFINITE: u32 = u32::MAX;
const TOKEN_QUERY: u32 = 0x0008;
const TOKEN_USER_CLASS: i32 = 1;
const RRF_RT_REG_SZ: u32 = 0x0002;
const HKEY_CURRENT_USER: isize = 0x8000_0001u32 as i32 as isize;

const PROTOCOL_VERSION: u32 = 2;
const MAX_MESSAGE: usize = 1024 * 1024;
const RECONNECT_INTERVAL_MS: u32 = 2000;

#[repr(C)]
struct Overlapped {
    internal: usize,
    internal_high: usize,
    offset: u32,
    offset_high: u32,
    event: Handle,
}

#[link(name = "kernel32")]
extern "system" {
    fn CreateFileW(name: *const u16, access: u32, share: u32, security: *mut c_void, disposition: u32, flags: u32, template: Handle) -> Handle;
    fn ReadFile(file: Handle, buffer: *mut u8, length: u32, read: *mut u32, overlapped: *mut Overlapped) -> Bool;
    fn WriteFile(file: Handle, buffer: *const u8, length: u32, written: *mut u32, overlapped: *mut Overlapped) -> Bool;
    fn GetOverlappedResult(file: Handle, overlapped: *mut Overlapped, transferred: *mut u32, wait: Bool) -> Bool;
    fn CancelIoEx(file: Handle, overlapped: *mut Overlapped) -> Bool;
    fn CloseHandle(handle: Handle) -> Bool;
    fn CreateEventW(security: *mut c_void, manual_reset: Bool, initial_state: Bool, name: *const u16) -> Handle;
    fn SetEvent(event: Handle) -> Bool;
    fn WaitForSingleObject(handle: Handle, milliseconds: u32) -> u32;
    fn WaitForMultipleObjects(count: u32, handles: *const Handle, wait_all: Bool, milliseconds: u32) -> u32;
    fn WaitNamedPipeW(name: *const u16, timeout: u32) -> Bool;
    fn GetCurrentProcess() -> Handle;
    fn LocalFree(memory: *mut c_void) -> *mut c_void;
}

#[link(name = "advapi32")]
extern "system" {
    fn OpenProcessToken(process: Handle, access: u32, token: *mut Handle) -> Bool;
    fn GetTokenInformation(token: Handle, class: i32, info: *mut c_void, length: u32, returned: *mut u32) -> Bool;
    fn ConvertSidToStringSidW(sid: *mut c_void, string_sid: *mut *mut u16) -> Bool;
    fn RegGetValueW(key: isize, sub_key: *const u16, value: *const u16, flags: u32, kind: *mut u32, data: *mut c_void, size: *mut u32) -> i32;
}

/// Owned kernel handle, closed on drop.
struct OwnedHandle(Handle);

// Kernel handles may be used from any thread
unsafe impl Send for OwnedHandle {}
unsafe impl Sync for OwnedHandle {}

impl OwnedHandle {
    fn event(manual_reset: bool) -> OwnedHandle {
        let handle = unsafe { CreateEventW(ptr::null_mut(), manual_reset as Bool, 0, ptr::null()) };
        assert!(!handle.is_null(), "CreateEventW failed");
        OwnedHandle(handle)
    }
}

impl Drop for OwnedHandle {
    fn drop(&mut self) {
        unsafe { CloseHandle(self.0) };
    }
}

fn last_error() -> i32 {
    std::io::Error::last_os_error().raw_os_error().unwrap_or(0)
}

fn wide(s: &str) -> Vec<u16> {
    s.encode_utf16().chain(std::iter::once(0)).collect()
}

fn millis(duration: Duration) -> u32 {
    duration.as_millis().min(u128::from(INFINITE - 1)) as u32
}

fn remaining(deadline: Instant) -> u32 {
    millis(deadline.saturating_duration_since(Instant::now()))
}

fn user_sid() -> Option<String> {
    unsafe {
        let mut token = ptr::null_mut();
        if OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &mut token) == 0 {
            return None;
        }
        let token = OwnedHandle(token);
        let mut length = 0;
        GetTokenInformation(token.0, TOKEN_USER_CLASS, ptr::null_mut(), 0, &mut length);
        // usize elements keep the buffer pointer-aligned for TOKEN_USER
        let word = std::mem::size_of::<usize>();
        let mut buffer = vec![0usize; ((length as usize + word - 1) / word).max(1)];
        if GetTokenInformation(token.0, TOKEN_USER_CLASS, buffer.as_mut_ptr().cast(), length, &mut length) == 0 {
            return None;
        }
        // TOKEN_USER starts with SID_AND_ATTRIBUTES, whose first field is the SID pointer
        let sid = buffer[0] as *mut c_void;
        let mut string_sid = ptr::null_mut();
        if ConvertSidToStringSidW(sid, &mut string_sid) == 0 {
            return None;
        }
        let mut len = 0;
        while *string_sid.add(len) != 0 {
            len += 1;
        }
        let result = String::from_utf16_lossy(std::slice::from_raw_parts(string_sid, len));
        LocalFree(string_sid.cast());
        Some(result)
    }
}

struct PipeNames {
    v2: Vec<u16>,
    v1: Vec<u16>,
}

fn pipe_names() -> Result<PipeNames> {
    let sid = user_sid().ok_or_else(|| Error::new(ErrorKind::Io, "Cannot determine the current user"))?;
    Ok(PipeNames {
        v2: wide(&format!(r"\\.\pipe\QuickLook.App.Pipe.v2.{sid}")),
        v1: wide(&format!(r"\\.\pipe\QuickLook.App.Pipe.{sid}")),
    })
}

/// Checks for a pipe without connecting to it.
fn pipe_exists(name: &[u16]) -> bool {
    let exists = unsafe { WaitNamedPipeW(name.as_ptr(), 1) != 0 };
    exists || last_error() == ERROR_SEM_TIMEOUT
}

/// Opens a pipe, waiting while it is busy.
fn open_pipe(name: &[u16], access: u32, flags: u32, timeout: Duration) -> Result<OwnedHandle> {
    let deadline = Instant::now() + timeout;
    loop {
        let handle = unsafe { CreateFileW(name.as_ptr(), access, 0, ptr::null_mut(), OPEN_EXISTING, flags, ptr::null_mut()) };
        if handle != INVALID_HANDLE_VALUE {
            return Ok(OwnedHandle(handle));
        }
        match last_error() {
            ERROR_FILE_NOT_FOUND => return Err(not_running()),
            ERROR_PIPE_BUSY => {}
            _ => return Err(Error::io(std::io::Error::last_os_error())),
        }
        let left = remaining(deadline);
        if left == 0 {
            return Err(Error::new(ErrorKind::Busy, "QuickLook stayed busy"));
        }
        unsafe { WaitNamedPipeW(name.as_ptr(), left) };
    }
}

enum ReadOutcome {
    Data(usize),
    Closed,
    Timeout,
}

/// Overlapped read that waits for completion before returning, so `overlapped` never outlives the call.
fn read(pipe: Handle, event: Handle, abort: Option<Handle>, buffer: &mut [u8], timeout: u32) -> ReadOutcome {
    unsafe {
        let mut overlapped: Overlapped = std::mem::zeroed();
        overlapped.event = event;
        let mut got = 0;
        if ReadFile(pipe, buffer.as_mut_ptr(), buffer.len() as u32, ptr::null_mut(), &mut overlapped) == 0 {
            if last_error() != ERROR_IO_PENDING {
                return ReadOutcome::Closed;
            }
            let handles = [event, abort.unwrap_or(ptr::null_mut())];
            let count = if abort.is_some() { 2 } else { 1 };
            let wait = WaitForMultipleObjects(count, handles.as_ptr(), 0, timeout);
            if wait != WAIT_OBJECT_0 {
                CancelIoEx(pipe, &mut overlapped);
                if GetOverlappedResult(pipe, &mut overlapped, &mut got, 1) != 0 && got > 0 {
                    return ReadOutcome::Data(got as usize);
                }
                return if wait == WAIT_TIMEOUT { ReadOutcome::Timeout } else { ReadOutcome::Closed };
            }
        }
        if GetOverlappedResult(pipe, &mut overlapped, &mut got, 0) == 0 || got == 0 {
            return ReadOutcome::Closed;
        }
        ReadOutcome::Data(got as usize)
    }
}

fn write(pipe: Handle, event: Handle, mut data: &[u8], timeout: u32) -> bool {
    while !data.is_empty() {
        unsafe {
            let mut overlapped: Overlapped = std::mem::zeroed();
            overlapped.event = event;
            let mut written = 0;
            if WriteFile(pipe, data.as_ptr(), data.len() as u32, ptr::null_mut(), &mut overlapped) == 0 {
                if last_error() != ERROR_IO_PENDING {
                    return false;
                }
                if WaitForSingleObject(event, timeout) != WAIT_OBJECT_0 {
                    CancelIoEx(pipe, &mut overlapped);
                    GetOverlappedResult(pipe, &mut overlapped, &mut written, 1);
                    return false;
                }
            }
            if GetOverlappedResult(pipe, &mut overlapped, &mut written, 0) == 0 || written == 0 {
                return false;
            }
            data = &data[written as usize..];
        }
    }
    true
}

/// One line on the v1 pipe: connect, write, close.
fn send_v1(name: &[u16], message: &str, path: &str, options: &str, timeout: Duration) -> Result<()> {
    // Built before connecting: an older QuickLook stops listening if a client connects without writing a line
    let line = format!("QuickLook.App.PipeMessages.{message}|{path}|{options}\n");
    let pipe = open_pipe(name, GENERIC_WRITE, 0, timeout)?;
    let mut written = 0;
    let ok = unsafe { WriteFile(pipe.0, line.as_ptr(), line.len() as u32, &mut written, ptr::null_mut()) };
    if ok == 0 || written as usize != line.len() {
        return Err(Error::io(std::io::Error::last_os_error()));
    }
    Ok(())
}

fn not_running() -> Error {
    Error::new(ErrorKind::NotRunning, "QuickLook is not running")
}

fn path_str(path: &Path) -> Result<&str> {
    if path.as_os_str().is_empty() {
        return Err(Error::new(ErrorKind::InvalidArg, "A path is required"));
    }
    path.to_str().ok_or_else(|| Error::new(ErrorKind::InvalidArg, "The path is not valid Unicode"))
}

fn error_from(response: &Value) -> Error {
    let error = response.get("error");
    let message = error.and_then(|e| e.get("message")).and_then(Value::as_str).unwrap_or("QuickLook reported an error");
    let kind = match error.and_then(|e| e.get("code")).and_then(Value::as_str) {
        Some("invalid_request") => ErrorKind::InvalidRequest,
        Some("unknown_op") => ErrorKind::UnknownOp,
        Some("invalid_arg") => ErrorKind::InvalidArg,
        Some("not_found") => ErrorKind::NotFound,
        Some("filtered") => ErrorKind::Filtered,
        None if error.is_none() => ErrorKind::Protocol,
        _ => ErrorKind::Internal,
    };
    Error::new(kind, message)
}

/// Ok if the response says `"ok": true`.
fn check(response: &Value) -> Result<()> {
    match response.get("ok").and_then(Value::as_bool) {
        Some(true) => Ok(()),
        Some(false) => Err(error_from(response)),
        None => Err(Error::new(ErrorKind::Protocol, "Malformed response")),
    }
}

struct Pipe(OwnedHandle);

impl Pipe {
    fn raw(&self) -> Handle {
        (self.0).0
    }
}

/// Held while a request runs. Only its holder replaces the pipe.
struct Call {
    event: OwnedHandle,
    next_id: u64,
}

#[derive(Default)]
struct Shared {
    pipe: Option<Arc<Pipe>>,
    /// Set by the reader when the connection failed; the next call drops the pipe
    broken: bool,
    closing: bool,
    waiting_id: u64,
    response: Option<String>,
    server: Option<ServerInfo>,
    /// Bytes read during hello that belong to the reader
    leftover: Vec<u8>,
}

struct Inner {
    options: ClientOptions,
    names: Option<PipeNames>,
    call: Mutex<Call>,
    shared: Mutex<Shared>,
    changed: Condvar,
    wake: OwnedHandle,
    stop: OwnedHandle,
    events: Mutex<Option<mpsc::Sender<Event>>>,
}

pub(crate) struct Client {
    inner: Arc<Inner>,
    reader: Option<JoinHandle<()>>,
}

impl Client {
    pub(crate) fn new(options: ClientOptions) -> Client {
        let keyboard_host = options.keyboard_host;
        let inner = Arc::new(Inner {
            options,
            names: pipe_names().ok(),
            call: Mutex::new(Call { event: OwnedHandle::event(true), next_id: 0 }),
            shared: Mutex::new(Shared::default()),
            changed: Condvar::new(),
            wake: OwnedHandle::event(false),
            stop: OwnedHandle::event(true),
            events: Mutex::new(None),
        });

        let reader_inner = Arc::clone(&inner);
        let reader = std::thread::Builder::new()
            .name("quicklook-reader".into())
            .spawn(move || reader_inner.read_loop())
            .expect("cannot start the QuickLook reader thread");

        if keyboard_host {
            unsafe { SetEvent(inner.wake.0) };
        }
        Client { inner, reader: Some(reader) }
    }

    pub(crate) fn send(&self, request: &Request) -> Result<PreviewResult> {
        let path = request.path.as_deref().map(path_str).transpose()?;

        let mut body = String::from("\"op\":");
        json::write_string(&mut body, request.op.name());
        if let Some(path) = path {
            body.push_str(",\"path\":");
            json::write_string(&mut body, path);
        }
        if matches!(request.op, Op::Toggle | Op::Open) {
            if request.topmost {
                body.push_str(",\"topmost\":true");
            }
            if request.pin {
                body.push_str(",\"pin\":true");
            }
        }

        let mut call = self.inner.lock_call();
        let pipe = match self.inner.ensure(&mut call) {
            Ok(pipe) => pipe,
            Err(e) if e.kind() == ErrorKind::NotRunning => return self.inner.fallback(request, path),
            Err(e) => return Err(e),
        };

        let Some(response) = self.inner.request(&mut call, &pipe, &body, request.wait)? else {
            return Ok(PreviewResult::Sent);
        };
        check(&response)?;
        Ok(match response.get("result").and_then(Value::as_str) {
            Some("opened") => PreviewResult::Opened,
            Some("closed") => PreviewResult::Closed,
            Some("unchanged") => PreviewResult::Unchanged,
            Some("ignored") => PreviewResult::Ignored,
            Some("superseded") => PreviewResult::Superseded,
            _ => PreviewResult::Done,
        })
    }

    pub(crate) fn state(&self) -> Result<State> {
        let mut call = self.inner.lock_call();
        let pipe = match self.inner.ensure(&mut call) {
            Ok(pipe) => pipe,
            Err(e) if e.kind() == ErrorKind::NotRunning && self.inner.v1_exists() => {
                return Err(Error::new(ErrorKind::Unsupported, "This QuickLook version does not report its state"));
            }
            Err(e) => return Err(e),
        };
        let response = self.inner.request(&mut call, &pipe, "\"op\":\"state.get\"", true)?.expect("waited for a response");
        check(&response)?;
        Ok(State {
            visible: response.get("visible").and_then(Value::as_bool).unwrap_or(false),
            owned: response.get("owned").and_then(Value::as_bool).unwrap_or(false),
            path: response.get("path").and_then(Value::as_str).map(PathBuf::from),
        })
    }

    pub(crate) fn server_info(&self) -> Result<ServerInfo> {
        let mut call = self.inner.lock_call();
        match self.inner.ensure(&mut call) {
            Ok(_) => Ok(self.inner.lock_shared().server.clone().expect("set by hello")),
            Err(e) if e.kind() == ErrorKind::NotRunning && self.inner.v1_exists() => {
                Ok(ServerInfo { protocol: 1, pid: 0, version: String::new() })
            }
            Err(e) => Err(e),
        }
    }

    pub(crate) fn connect(&self) -> Result<()> {
        let mut call = self.inner.lock_call();
        match self.inner.ensure(&mut call) {
            Ok(_) => Ok(()),
            Err(e) if e.kind() == ErrorKind::NotRunning && self.inner.v1_exists() => {
                Err(Error::new(ErrorKind::Unsupported, "Only an older QuickLook is running"))
            }
            Err(e) => Err(e),
        }
    }

    pub(crate) fn events(&self) -> mpsc::Receiver<Event> {
        let (sender, receiver) = mpsc::channel();
        *self.inner.events.lock().unwrap_or_else(|e| e.into_inner()) = Some(sender);
        receiver
    }
}

impl Drop for Client {
    fn drop(&mut self) {
        self.inner.lock_shared().closing = true;
        self.inner.changed.notify_all();
        unsafe { SetEvent(self.inner.stop.0) };
        if let Some(reader) = self.reader.take() {
            let _ = reader.join();
        }
    }
}

impl Inner {
    fn lock_call(&self) -> MutexGuard<'_, Call> {
        self.call.lock().unwrap_or_else(|e| e.into_inner())
    }

    fn lock_shared(&self) -> MutexGuard<'_, Shared> {
        self.shared.lock().unwrap_or_else(|e| e.into_inner())
    }

    fn names(&self) -> Result<&PipeNames> {
        self.names.as_ref().ok_or_else(|| Error::new(ErrorKind::Io, "Cannot determine the current user"))
    }

    fn v1_exists(&self) -> bool {
        self.options.v1_fallback && self.names.as_ref().is_some_and(|n| pipe_exists(&n.v1))
    }

    fn emit(&self, event: Event) {
        if self.lock_shared().closing {
            return;
        }
        let mut events = self.events.lock().unwrap_or_else(|e| e.into_inner());
        if let Some(sender) = events.as_ref() {
            if sender.send(event).is_err() {
                *events = None;
            }
        }
    }

    /// Returns a usable connection, connecting if needed. Requires the call lock.
    fn ensure(&self, call: &mut Call) -> Result<Arc<Pipe>> {
        {
            let mut shared = self.lock_shared();
            if shared.broken {
                shared.pipe = None;
                shared.broken = false;
            }
            if let Some(pipe) = &shared.pipe {
                return Ok(Arc::clone(pipe));
            }
        }

        let started = Instant::now();
        let pipe = Arc::new(Pipe(open_pipe(&self.names()?.v2, GENERIC_READ | GENERIC_WRITE, FILE_FLAG_OVERLAPPED, self.options.timeout)?));
        let (server, leftover) = self.hello(call, &pipe, started + self.options.timeout)?;

        {
            let mut shared = self.lock_shared();
            shared.pipe = Some(Arc::clone(&pipe));
            shared.broken = false;
            shared.server = Some(server);
            shared.leftover = leftover;
        }
        unsafe { SetEvent(self.wake.0) };
        Ok(pipe)
    }

    /// Sends hello and reads its response before the reader takes over the pipe.
    fn hello(&self, call: &mut Call, pipe: &Pipe, deadline: Instant) -> Result<(ServerInfo, Vec<u8>)> {
        call.next_id += 1;
        let id = call.next_id;
        let mut hello = format!("{{\"id\":{id},\"op\":\"hello\",\"protocol\":{PROTOCOL_VERSION},\"client\":{{\"name\":");
        json::write_string(&mut hello, &self.options.app_name);
        hello.push_str(",\"version\":");
        json::write_string(&mut hello, &self.options.app_version);
        hello.push_str("},\"keyboard\":");
        hello.push_str(if self.options.keyboard_host { "\"host\"" } else { "\"quicklook\"" });
        hello.push_str(",\"events\":true}\n");

        if !write(pipe.raw(), call.event.0, hello.as_bytes(), remaining(deadline)) {
            return Err(Error::new(ErrorKind::Disconnected, "QuickLook closed the connection"));
        }

        let mut buffer = Vec::new();
        let mut chunk = [0u8; 4096];
        loop {
            while let Some(end) = buffer.iter().position(|&b| b == b'\n') {
                let line: Vec<u8> = buffer.drain(..=end).collect();
                let Some(response) = parse_line(&line) else { continue };
                if response.get("id").and_then(Value::as_i64) != Some(id as i64) {
                    continue;
                }
                check(&response)?;
                let server = response.get("server");
                let info = ServerInfo {
                    protocol: response.get("protocol").and_then(Value::as_i64).unwrap_or(PROTOCOL_VERSION as i64) as u32,
                    pid: server.and_then(|s| s.get("pid")).and_then(Value::as_i64).unwrap_or(0) as u32,
                    version: server.and_then(|s| s.get("version")).and_then(Value::as_str).unwrap_or("").to_string(),
                };
                return Ok((info, buffer));
            }
            if buffer.len() > MAX_MESSAGE {
                return Err(Error::new(ErrorKind::Protocol, "Message too large"));
            }
            let left = remaining(deadline);
            if left == 0 {
                return Err(Error::new(ErrorKind::Timeout, "QuickLook did not answer hello"));
            }
            match read(pipe.raw(), call.event.0, None, &mut chunk, left) {
                ReadOutcome::Data(n) => buffer.extend_from_slice(&chunk[..n]),
                ReadOutcome::Timeout => return Err(Error::new(ErrorKind::Timeout, "QuickLook did not answer hello")),
                ReadOutcome::Closed => return Err(Error::new(ErrorKind::Disconnected, "QuickLook closed the connection")),
            }
        }
    }

    /// Sends one request; without `wait` it has no id and gets no response. Requires the call lock.
    fn request(&self, call: &mut Call, pipe: &Pipe, body: &str, wait: bool) -> Result<Option<Value>> {
        let mut line = String::from("{");
        let mut id = 0;
        if wait {
            call.next_id += 1;
            id = call.next_id;
            line.push_str(&format!("\"id\":{id},"));
            let mut shared = self.lock_shared();
            shared.waiting_id = id;
            shared.response = None;
        }
        line.push_str(body);
        line.push_str("}\n");

        if !write(pipe.raw(), call.event.0, line.as_bytes(), millis(self.options.timeout)) {
            // Let the reader notice the broken connection
            unsafe { CancelIoEx(pipe.raw(), ptr::null_mut()) };
            self.lock_shared().waiting_id = 0;
            return Err(Error::new(ErrorKind::Disconnected, "QuickLook closed the connection"));
        }
        if !wait {
            return Ok(None);
        }

        let deadline = Instant::now() + self.options.timeout;
        let mut shared = self.lock_shared();
        while shared.response.is_none() && !shared.broken && !shared.closing {
            let left = deadline.saturating_duration_since(Instant::now());
            if left.is_zero() {
                break;
            }
            shared = self.changed.wait_timeout(shared, left).unwrap_or_else(|e| e.into_inner()).0;
        }
        shared.waiting_id = 0;
        match shared.response.take() {
            Some(text) => json::parse(&text)
                .map(Some)
                .ok_or_else(|| Error::new(ErrorKind::Protocol, "Malformed response")),
            None if shared.broken || shared.closing => Err(Error::new(ErrorKind::Disconnected, "QuickLook closed the connection")),
            None => Err(Error::new(ErrorKind::Timeout, format!("QuickLook did not answer request {id}"))),
        }
    }

    /// Used while the v2 pipe does not exist. Requires the call lock.
    fn fallback(&self, request: &Request, path: Option<&str>) -> Result<PreviewResult> {
        if !self.v1_exists() {
            // No preview can be open
            return match request.op {
                Op::Toggle | Op::Open => Err(not_running()),
                _ => Ok(PreviewResult::Ignored),
            };
        }

        let mut message = match request.op {
            Op::Toggle => "Toggle",
            Op::Open => "Invoke",
            Op::Switch => "Switch",
            Op::Close => "Close",
            Op::Reload => "Reload",
            Op::Fullscreen => "Fullscreen",
            Op::Pin => "Forget",
        };
        let mut options = "";
        if matches!(request.op, Op::Toggle | Op::Open) && (request.topmost || request.pin) {
            // v1 Toggle with options always opens
            message = "Toggle";
            options = match (request.topmost, request.pin) {
                (true, true) => "/top,/pin",
                (true, false) => "/top",
                _ => "/pin",
            };
        }
        send_v1(&self.names()?.v1, message, path.unwrap_or(""), options, self.options.timeout)?;
        Ok(PreviewResult::Sent)
    }

    fn handle_line(&self, line: &[u8]) {
        let Some(message) = parse_line(line) else { return };

        if let Some(event) = message.get("event").and_then(Value::as_str) {
            if event == "preview.closed" {
                let reason = match message.get("reason").and_then(Value::as_str) {
                    Some("replaced") => CloseReason::Replaced,
                    Some("detached") => CloseReason::Detached,
                    _ => CloseReason::Closed,
                };
                self.emit(Event::PreviewClosed(reason));
            }
            return;
        }

        if let Some(id) = message.get("id").and_then(Value::as_i64) {
            let mut shared = self.lock_shared();
            if id != 0 && id as u64 == shared.waiting_id && shared.response.is_none() {
                shared.response = Some(String::from_utf8_lossy(line).into_owned());
                drop(shared);
                self.changed.notify_all();
            }
        }
    }

    fn read_loop(&self) {
        let event = OwnedHandle::event(true);
        let mut chunk = [0u8; 4096];
        loop {
            let (pipe, mut buffer) = {
                let mut shared = self.lock_shared();
                if shared.closing {
                    return;
                }
                let pipe = if shared.broken { None } else { shared.pipe.clone() };
                (pipe, std::mem::take(&mut shared.leftover))
            };

            let Some(pipe) = pipe else {
                let handles = [self.wake.0, self.stop.0];
                let timeout = if self.options.keyboard_host { RECONNECT_INTERVAL_MS } else { INFINITE };
                if unsafe { WaitForMultipleObjects(2, handles.as_ptr(), 0, timeout) } == WAIT_OBJECT_0 + 1 {
                    continue;
                }
                // QuickLook only ignores its hotkeys for processes with an open connection
                if self.options.keyboard_host {
                    if let Ok(mut call) = self.call.try_lock() {
                        let _ = self.ensure(&mut call);
                    }
                }
                continue;
            };

            self.emit(Event::Connected);
            loop {
                while let Some(end) = buffer.iter().position(|&b| b == b'\n') {
                    let line: Vec<u8> = buffer.drain(..=end).collect();
                    self.handle_line(&line);
                }
                if buffer.len() > MAX_MESSAGE {
                    break;
                }
                match read(pipe.raw(), event.0, Some(self.stop.0), &mut chunk, INFINITE) {
                    ReadOutcome::Data(n) => buffer.extend_from_slice(&chunk[..n]),
                    _ => break,
                }
            }

            self.lock_shared().broken = true;
            self.changed.notify_all();
            self.emit(Event::Disconnected);
        }
    }
}

/// Parses one line, without its line break.
fn parse_line(line: &[u8]) -> Option<Value> {
    let line = line.strip_suffix(b"\n").unwrap_or(line);
    let line = line.strip_suffix(b"\r").unwrap_or(line);
    json::parse(std::str::from_utf8(line).ok()?)
}

pub(crate) fn is_running() -> bool {
    pipe_names().is_ok_and(|n| pipe_exists(&n.v2) || pipe_exists(&n.v1))
}

pub(crate) fn launch(path: &Path) -> Result<()> {
    path_str(path)?;
    let mut buffer = vec![0u16; 32768];
    let mut size = (buffer.len() * 2) as u32;
    let status = unsafe {
        RegGetValueW(
            HKEY_CURRENT_USER,
            wide(r"Software\QuickLook").as_ptr(),
            wide("ExePath").as_ptr(),
            RRF_RT_REG_SZ,
            ptr::null_mut(),
            buffer.as_mut_ptr().cast(),
            &mut size,
        )
    };
    let not_installed = || Error::new(ErrorKind::NotInstalled, "QuickLook is not installed");
    if status != 0 {
        return Err(not_installed());
    }
    let length = buffer.iter().position(|&c| c == 0).unwrap_or(buffer.len());
    let exe = PathBuf::from(OsString::from_wide(&buffer[..length]));
    if !exe.is_file() {
        return Err(not_installed());
    }

    // A GUI process must not keep a command-line client's output pipes open.
    std::process::Command::new(exe)
        .arg(path)
        .arg("/autorun")
        .stdin(std::process::Stdio::null())
        .stdout(std::process::Stdio::null())
        .stderr(std::process::Stdio::null())
        .spawn()
        .map_err(Error::io)?;
    Ok(())
}

pub(crate) fn toggle_once(path: &Path) -> Result<()> {
    let path = path_str(path)?;
    let names = pipe_names()?;
    let timeout = Duration::from_secs(3);

    let mut line = String::from("{\"op\":\"preview.toggle\",\"path\":");
    json::write_string(&mut line, path);
    line.push_str("}\n");

    match open_pipe(&names.v2, GENERIC_WRITE, 0, timeout) {
        Ok(pipe) => {
            let mut written = 0;
            let ok = unsafe { WriteFile(pipe.0, line.as_ptr(), line.len() as u32, &mut written, ptr::null_mut()) };
            if ok == 0 || written as usize != line.len() {
                return Err(Error::io(std::io::Error::last_os_error()));
            }
            Ok(())
        }
        Err(e) if e.kind() == ErrorKind::NotRunning => send_v1(&names.v1, "Toggle", path, "", timeout),
        Err(e) => Err(e),
    }
}
