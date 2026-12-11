// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

//! Helpers for path finding

use crate::args;
use crate::git;
use std::path::{Path, PathBuf};
use std::sync::OnceLock;

const XTASK_DIR: &str = env!("CARGO_MANIFEST_DIR");

pub fn proj_root() -> PathBuf {
    static ROOT: OnceLock<PathBuf> = OnceLock::new();

    ROOT.get_or_init(|| {
        git::info()
            .dir
            .as_deref()
            .filter(|d| !d.is_empty())
            .map(PathBuf::from)
            .unwrap_or_else(|| std::env::current_dir().unwrap_or_else(|_| PathBuf::from(".")))
    })
    .clone()
}

pub fn xtask_root() -> &'static Path {
    static ROOT: OnceLock<PathBuf> = OnceLock::new();
    ROOT.get_or_init(|| {
        let checkout = proj_root().join("build");
        if checkout.join("Cargo.toml").exists() {
            checkout
        } else {
            PathBuf::from(XTASK_DIR)
        }
    })
}

pub fn output_root() -> PathBuf {
    let args = args::get();
    if let Some(p) = args.output.clone() {
        p
    } else {
        proj_root().join(".build")
    }
}

pub fn write_output_gitignore() {
    std::fs::write(output_root().join(".gitignore"), "*").unwrap();
}

pub fn dotnet_publish_artifacts() -> PathBuf {
    output_root().join("publish")
}
pub fn dotnet_build_artifacts() -> PathBuf {
    output_root().join("build")
}
pub fn bundling_artifacts() -> PathBuf {
    output_root().join("bundling")
}
pub fn dist() -> PathBuf {
    output_root().join("dist")
}
#[cfg(not(target_os = "freebsd"))]
pub fn velopack() -> PathBuf {
    output_root().join("velopack")
}
