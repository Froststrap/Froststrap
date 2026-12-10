// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

//! vpk module

use crate::utils::log;

#[cfg(not(target_os = "freebsd"))]
pub fn main() {
    log::info!("Executing Vpk");
    crate::integrate::velopack::install_vpk();
}

#[cfg(target_os = "freebsd")]
pub fn main() {
    log::error!("Velopack is not supported on FreeBSD");
    std::process::exit(1);
}
