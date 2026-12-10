// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

//! Build system for Froststrap

#[cfg(target_os = "macos")]
pub mod bundle;

pub mod action;
pub mod arch;
pub mod args;
pub mod integrate;
pub mod path;
pub mod utils;

use integrate::git;
use utils::log;

pub fn main() {
    args::init();

    log::info!("Running xtask {}", env!("CARGO_PKG_VERSION"));

    println!(); // separator

    let git = git::info();
    if let Some(c) = &git.commit {
        log::info!("Git commit: {}", c);
    }
    if let Some(b) = &git.branch {
        log::info!("Git branch: {}", b);
    }
    if let Some(d) = &git.dir {
        log::info!("Project directory: {}", d);
    }

    println!(); // separator

    let args = args::get();
    log::info!("No Installers: {}", args.no_installers);
    log::info!("Configuration: {}", args.configuration);

    println!(); // separator

    log::info!("Target Arch: {}", arch::target_arch());
    log::info!("Rust Target: {}", arch::rust_triple());
    log::info!("Dotnet RID: {}", arch::dotnet_rid());

    match utils::process("cargo", ["-V"]).exec() {
        Ok(v) if v.success() => log::info!("Cargo version: {}", v.stdout().trim()),
        Ok(v) => log::warn!("cargo -V failed ({:?})", v.exit_code()),
        Err(e) => log::warn!("cargo not available: {e}"),
    }

    args.action.exec();
}
