// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

#![no_std]

pub mod cs;
pub mod registration;

logger::export_set_logger!();

#[unsafe(no_mangle)]
pub extern "C" fn init() -> i32 {
    registration::register()
}
