// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

//! Module holding all "actions" available
//!
//! Export the module with a main function.

pub mod clean;
pub mod restore;
pub mod publish;
pub mod vpk;

use std::str::FromStr;

#[derive(Debug, Copy, Clone)]
pub enum Action {
    Clean,
    Restore,
    Publish,
    Vpk,
}

impl FromStr for Action {
    type Err = String;

    fn from_str(s: &str) -> Result<Self, Self::Err> {
        match s {
            "clean" => Ok(Self::Clean),
            "restore" => Ok(Self::Restore),
            "publish" => Ok(Self::Publish),
            "vpk" => Ok(Self::Vpk),
            _ => Err(format!("unknown command `{s}`")),
        }
    }
}

impl Action {
    pub fn exec(self) {
        match self {
            Action::Restore => restore::main(),
            Action::Clean => clean::main(),
            Action::Publish => publish::main(),
            Action::Vpk => vpk::main(),
        }
    }
}
