//! A file manager that handles its own keys: it registers with QuickLook as soon as QuickLook
//! starts, and prints connection events until it is stopped.

use quicklook_win::{Client, ClientOptions, Event};
use std::time::Instant;

fn main() {
    let client = Client::new(ClientOptions::new("keyboard-host-example").keyboard_host(true));
    let events = client.events();
    let started = Instant::now();

    println!("waiting for QuickLook; press Ctrl+C to stop");
    for event in events {
        let seconds = started.elapsed().as_secs_f32();
        match event {
            Event::Connected => println!("{seconds:6.1}s connected, QuickLook now ignores its hotkeys in this process"),
            Event::Disconnected => println!("{seconds:6.1}s disconnected"),
            Event::PreviewClosed(reason) => println!("{seconds:6.1}s preview closed: {reason:?}"),
        }
    }
}
