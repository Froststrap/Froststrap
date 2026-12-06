// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

//! vpk module

use crate::{integrate::velopack, utils::log};

pub fn main() {
    log::info!("Executing Vpk");
    velopack::install_vpk();
}
