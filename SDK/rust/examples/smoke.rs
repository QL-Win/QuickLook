//! Runs the SDK smoke scenario against a running QuickLook.

use quicklook_win::{Client, ClientOptions, CloseReason, Event, PreviewResult, Request};
use std::sync::mpsc::Receiver;
use std::thread::sleep;
use std::time::Duration;

fn report(label: &str, result: quicklook_win::Result<PreviewResult>) {
    match result {
        Ok(result) => println!("{label}: ok {}", result.as_str()),
        Err(e) => println!("{label}: error {} {}", e.kind().as_str(), e.message()),
    }
}

fn print_events(events: &Receiver<Event>, wait: Duration) {
    let Ok(first) = events.recv_timeout(wait) else { return };
    for event in std::iter::once(first).chain(events.try_iter()) {
        match event {
            Event::Connected => println!("event: connected"),
            Event::Disconnected => println!("event: disconnected"),
            Event::PreviewClosed(reason) => println!(
                "event: preview.closed {}",
                match reason {
                    CloseReason::Closed => "closed",
                    CloseReason::Replaced => "replaced",
                    CloseReason::Detached => "detached",
                }
            ),
        }
    }
}

fn main() {
    let args: Vec<String> = std::env::args().collect();
    let first = args.get(1).map(String::as_str).unwrap_or(r"C:\Windows\win.ini");
    let second = args.get(2).map(String::as_str).unwrap_or(r"C:\Windows\system.ini");

    let client = Client::new(ClientOptions::new("smoke-rust").app_version("1.0"));
    let events = client.events();

    match client.server_info() {
        Ok(info) => println!("server: ok protocol={} version={}", info.protocol, info.version),
        Err(e) => println!("server: error {} {}", e.kind().as_str(), e.message()),
    }
    print_events(&events, Duration::from_millis(300));

    report("toggle first", client.toggle(first));
    sleep(Duration::from_millis(500));

    match client.state() {
        Ok(state) => println!(
            "state: ok visible={} owned={} path={}",
            state.visible,
            state.owned,
            state.path.map_or("null".into(), |p| p.display().to_string())
        ),
        Err(e) => println!("state: error {} {}", e.kind().as_str(), e.message()),
    }

    report("switch second", client.switch(second));
    report("open missing", client.open(r"C:\definitely\missing.txt"));
    report("toggle relative", client.toggle("relative.txt"));

    report("close", client.close());
    print_events(&events, Duration::from_secs(1));
    report("close again", client.close());
    report("switch while closed", client.switch(first));

    report("toggle no-wait", client.send(&Request::toggle(first).no_wait()));
    sleep(Duration::from_millis(800));
    report("close", client.close());
    print_events(&events, Duration::from_secs(1));
}
