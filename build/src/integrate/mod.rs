// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

pub mod git;
// Velopack has no FreeBSD support (no update binary or locator), so FreeBSD builds are never packed.
#[cfg(not(target_os = "freebsd"))]
pub mod velopack;
