// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

use std::sync::OnceLock;

pub struct GitInfo {
    pub commit: Option<String>,
    pub branch: Option<String>,
    pub dir: Option<String>,
}

pub fn git(args: &[&str]) -> Option<String> {
    let output = std::process::Command::new("git").args(args).output().ok()?;

    if !output.status.success() {
        return None;
    }

    let out = String::from_utf8_lossy(&output.stdout);
    let out = out.trim();

    (!out.is_empty()).then(|| out.to_string())
}

pub fn info() -> &'static GitInfo {
    static INFO: OnceLock<GitInfo> = OnceLock::new();
    INFO.get_or_init(|| {
        let branch = git(&["rev-parse", "--abbrev-ref", "HEAD"])
            .filter(|b| b != "HEAD")
            .or_else(|| {
                std::env::var("GITHUB_HEAD_REF")
                    .ok()
                    .filter(|s| !s.is_empty())
            })
            .or_else(|| {
                (std::env::var("GITHUB_REF_TYPE").as_deref() == Ok("branch"))
                    .then(|| std::env::var("GITHUB_REF_NAME").ok())
                    .flatten()
            });

        GitInfo {
            commit: git(&["rev-parse", "HEAD"]),
            branch,
            dir: git(&["rev-parse", "--show-toplevel"]),
        }
    })
}
