// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

mod hyprland;

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct SoberRect {
    pub monitor: i64,
    pub x: i32,
    pub y: i32,
    pub width: i32,
    pub height: i32,
}

#[derive(Clone, Debug, Default, PartialEq, Eq)]
pub struct GameInfo {
    pub rect: Option<SoberRect>,
    pub output: Option<String>,
    pub present: bool,
    pub visible: bool,
    pub foreground: bool,
    pub fullscreen: bool,
}

pub trait WindowTracker: Send {
    fn game_info(&self) -> GameInfo;
    fn focus_game(&self) -> bool;
}

/// Compositor-specific trackers that can report the game window's exact position.
/// Everything else falls back to the foreign-toplevel protocol, which only knows
/// which output the game is on, so the overlay covers that whole output.
pub fn detect() -> Option<Box<dyn WindowTracker>> {
    if std::env::var_os("HYPRLAND_INSTANCE_SIGNATURE").is_some() {
        return Some(Box::new(hyprland::Hyprland));
    }
    None
}

pub fn is_game(app_id: &str, title: &str) -> bool {
    app_id.eq_ignore_ascii_case("org.vinegarhq.Sober")
        || app_id.eq_ignore_ascii_case("com.roblox.RobloxPlayer")
        || (app_id.is_empty() && title == "Roblox")
}
