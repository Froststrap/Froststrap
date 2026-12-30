//! Paths initialization and handling

use std::{env, path::PathBuf};

const NAME: &str = "Froststrap";

pub fn user_profile() -> PathBuf {
    env::home_dir().unwrap_or_default()
}

fn env_dir(name: &str) -> Option<PathBuf> {
    env::var_os(name)
        .filter(|value| !value.is_empty())
        .map(PathBuf::from)
}

pub fn logs() -> PathBuf {
    if cfg!(target_os = "windows") {
        env_dir("APPDATA")
            .unwrap_or_else(|| user_profile().join("AppData").join("Roaming"))
            .join(NAME)
            .join("Logs")
    } else if cfg!(target_os = "macos") {
        user_profile().join("Library").join("Logs").join(NAME)
    } else {
        env_dir("XDG_STATE_HOME")
            .unwrap_or_else(|| user_profile().join(".local").join("state"))
            .join(NAME)
    }
}
