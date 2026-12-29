//! One-shot command-line client for hosts that can launch programs.
use quicklook_win::{Client, ClientOptions, ErrorKind, PreviewResult, Request};
use std::env;
use std::path::{Path, PathBuf};
use std::process::{Command, ExitCode, Stdio};

const USAGE: &str = "\
quicklook-cli toggle PATH [--launch [QuickLook.exe]]
quicklook-cli open PATH
quicklook-cli switch PATH [--from PREVIOUS_PATH]
quicklook-cli close | reload | fullscreen | pin | state

Use absolute paths. Only toggle --launch can start QuickLook.";

enum Action {
    Help,
    State,
    Send(Request),
    ToggleOrLaunch(PathBuf, Option<PathBuf>),
    SwitchFrom(PathBuf, PathBuf),
}

fn absolute(value: &str) -> Option<PathBuf> {
    // A v1 request uses pipes and newlines as delimiters.
    if value
        .chars()
        .any(|c| c < ' ' || matches!(c, '|' | '"' | '<' | '>'))
    {
        return None;
    }
    let path = PathBuf::from(value.replace('/', std::path::MAIN_SEPARATOR_STR));
    path.is_absolute().then_some(path)
}

fn parse(args: &[&str]) -> Option<Action> {
    Some(match args {
        ["--help" | "-h"] => Action::Help,
        ["state"] => Action::State,
        ["toggle", path] => Action::Send(Request::toggle(absolute(path)?)),
        ["toggle", path, "--launch"] => Action::ToggleOrLaunch(absolute(path)?, None),
        ["toggle", path, "--launch", exe] => {
            let exe = absolute(exe)?;
            if !exe
                .file_name()?
                .to_str()?
                .eq_ignore_ascii_case("QuickLook.exe")
            {
                return None;
            }
            Action::ToggleOrLaunch(absolute(path)?, Some(exe))
        }
        ["open", path] => Action::Send(Request::open(absolute(path)?)),
        ["switch", path] => Action::Send(Request::switch(absolute(path)?)),
        ["switch", path, "--from", previous] => {
            Action::SwitchFrom(absolute(path)?, absolute(previous)?)
        }
        ["close"] => Action::Send(Request::close()),
        ["reload"] => Action::Send(Request::reload()),
        ["fullscreen"] => Action::Send(Request::fullscreen()),
        ["pin"] => Action::Send(Request::pin()),
        _ => return None,
    })
}

// Older installations predate the SDK's ExePath registry value.
fn find_legacy_install() -> Option<PathBuf> {
    [
        ("LOCALAPPDATA", r"Programs\QuickLook\QuickLook.exe"),
        ("ProgramFiles", r"QuickLook\QuickLook.exe"),
        ("ProgramFiles(x86)", r"QuickLook\QuickLook.exe"),
        ("USERPROFILE", r"scoop\apps\quicklook\current\QuickLook.exe"),
    ]
    .iter()
    .filter_map(|(var, suffix)| Some(PathBuf::from(env::var_os(var)?).join(suffix)))
    .find(|exe| exe.is_absolute() && exe.is_file())
}

fn launch(path: &Path, executable: Option<PathBuf>) -> Result<(), ErrorKind> {
    let exe = match executable {
        Some(exe) => exe,
        None => match quicklook_win::launch(path) {
            Ok(()) => return Ok(()),
            Err(e) if e.kind() == ErrorKind::NotInstalled => {
                find_legacy_install().ok_or(ErrorKind::NotInstalled)?
            }
            Err(e) => return Err(e.kind()),
        },
    };
    if !exe.is_file() {
        return Err(ErrorKind::NotInstalled);
    }
    Command::new(exe)
        .arg(path)
        .arg("/autorun")
        .stdin(Stdio::null())
        .stdout(Stdio::null())
        .stderr(Stdio::null())
        .spawn()
        .map_err(|_| ErrorKind::Io)?;
    Ok(())
}

fn run(action: Action) -> Result<String, ErrorKind> {
    if matches!(action, Action::Help) {
        return Ok(USAGE.to_owned());
    }
    let client =
        Client::new(ClientOptions::new("quicklook-cli").app_version(env!("CARGO_PKG_VERSION")));
    let result = match action {
        Action::Help => unreachable!(),
        Action::State => return client.state().map(|s| s.to_json()).map_err(|e| e.kind()),
        Action::Send(request) => client.send(&request),
        Action::ToggleOrLaunch(path, exe) => match client.toggle(&path) {
            Err(e) if e.kind() == ErrorKind::NotRunning => {
                launch(&path, exe)?;
                return Ok("launched".into());
            }
            result => result,
        },
        Action::SwitchFrom(path, previous) => {
            // Each CLI invocation has a new connection. Ownership cannot span calls.
            match client.state() {
                Ok(state) if state.visible && state.path.as_ref() == Some(&previous) => {}
                Err(e) if e.kind() == ErrorKind::Unsupported => {} // v1 has no state.
                Err(e) if e.kind() != ErrorKind::NotRunning => return Err(e.kind()),
                _ => return Ok(PreviewResult::Ignored.as_str().into()),
            }
            client.switch(path)
        }
    };
    result.map(|r| r.as_str().to_owned()).map_err(|e| e.kind())
}

fn main() -> ExitCode {
    let args: Vec<_> = env::args_os().skip(1).collect();
    let args: Option<Vec<_>> = args.iter().map(|a| a.to_str()).collect();
    let Some(action) = args.and_then(|a| parse(&a)) else {
        eprintln!("{USAGE}");
        return ExitCode::from(2);
    };
    match run(action) {
        Ok(output) => {
            println!("{output}");
            ExitCode::SUCCESS
        }
        Err(kind) => {
            eprintln!("{}", kind.as_str());
            ExitCode::from(match kind {
                ErrorKind::InvalidArg => 2,
                ErrorKind::NotInstalled | ErrorKind::NotRunning => 3,
                _ => 1,
            })
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn reject_invalid_requests_before_connecting() {
        for args in [
            &[][..],
            &["quit"],
            &["toggle"],
            &["close", "extra"],
            &["toggle", "relative"],
            &["switch", "a", "--launch"],
            &["toggle", "C:/a|b"],
            &["open", "C:/a\nb"],
        ] {
            assert!(parse(args).is_none(), "{args:?}");
        }
    }

    #[test]
    fn state_is_single_line_json() {
        let mut state = quicklook_win::State {
            visible: false,
            owned: false,
            path: None,
        };
        assert_eq!(
            state.to_json(),
            r#"{"visible":false,"owned":false,"path":null}"#
        );
        state.path = Some(PathBuf::from(r"C:\中文 & test.txt"));
        state.visible = true;
        assert_eq!(
            state.to_json(),
            r#"{"visible":true,"owned":false,"path":"C:\\中文 & test.txt"}"#
        );
    }

    #[cfg(windows)]
    #[test]
    fn validate_paths_and_options() {
        let path = "C:/test/中文 & text.txt";
        assert_eq!(
            absolute(path).unwrap().as_os_str(),
            r"C:\test\中文 & text.txt"
        );
        assert!(parse(&["toggle", path, "--launch", "C:/Apps/QuickLook.exe"]).is_some());
        assert!(parse(&["toggle", path, "--launch", "C:/Apps/other.exe"]).is_none());
        assert!(parse(&["toggle", path, "--launch", "QuickLook.exe"]).is_none());
        assert!(parse(&["switch", path, "--from", r"\\server\share\file"]).is_some());
        assert!(parse(&["switch", path, "--from", "relative"]).is_none());
        assert!(parse(&["switch", path, "--launch"]).is_none());
    }
}
