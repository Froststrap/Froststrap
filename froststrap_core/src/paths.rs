//! Paths initialization and handling

use std::path::PathBuf;

pub fn user_profile() -> PathBuf {
    std::env::home_dir().unwrap_or_default()
}

pub fn logs() -> PathBuf {
    if cfg!(target_os = "macos") {
        user_profile()
            .join("Library")
            .join("Logs")
            .join("Froststrap")
    } else if cfg!(any(target_os = "freebsd", target_os = "linux")) {
        std::env::var("XDG_STATE_HOME")
            .unwrap_or(
                user_profile()
                    .join(".local/state/Froststrap")
                    .to_string_lossy()
                    .to_string(),
            )
            .into()
    } else {
        todo!()
    }
}
