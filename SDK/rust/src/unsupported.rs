//! QuickLook only runs on Windows; elsewhere every request reports `Unsupported`.

use crate::{ClientOptions, Error, ErrorKind, Event, PreviewResult, Request, Result, ServerInfo, State};
use std::path::Path;
use std::sync::mpsc;

fn unsupported() -> Error {
    Error::new(ErrorKind::Unsupported, "QuickLook only runs on Windows")
}

pub(crate) struct Client;

impl Client {
    pub(crate) fn new(_options: ClientOptions) -> Client {
        Client
    }

    pub(crate) fn send(&self, _request: &Request) -> Result<PreviewResult> {
        Err(unsupported())
    }

    pub(crate) fn state(&self) -> Result<State> {
        Err(unsupported())
    }

    pub(crate) fn server_info(&self) -> Result<ServerInfo> {
        Err(unsupported())
    }

    pub(crate) fn connect(&self) -> Result<()> {
        Err(unsupported())
    }

    pub(crate) fn events(&self) -> mpsc::Receiver<Event> {
        mpsc::channel().1
    }
}

pub(crate) fn is_running() -> bool {
    false
}

pub(crate) fn launch(_path: &Path) -> Result<()> {
    Err(unsupported())
}

pub(crate) fn toggle_once(_path: &Path) -> Result<()> {
    Err(unsupported())
}
