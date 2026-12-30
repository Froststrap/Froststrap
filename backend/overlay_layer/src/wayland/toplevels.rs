// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

//! Generic game tracking through `zwlr_foreign_toplevel_manager_v1`.
//!
//! The protocol reports each window's app id, title, state and outputs, but not its
//! position, so the overlay covers the whole output the game is on.

use std::time::{Duration, Instant};

use smithay_client_toolkit::reexports::calloop::timer::{TimeoutAction, Timer};
use smithay_client_toolkit::reexports::client::{
    Connection, Dispatch, Proxy, QueueHandle, backend::ObjectId, event_created_child,
    protocol::wl_output::WlOutput,
};
use wayland_protocols_wlr::foreign_toplevel::v1::client::{
    zwlr_foreign_toplevel_handle_v1::{self, ZwlrForeignToplevelHandleV1},
    zwlr_foreign_toplevel_manager_v1::{self, EVT_TOPLEVEL_OPCODE, ZwlrForeignToplevelManagerV1},
};

use super::tracker::{GameInfo, SoberRect, is_game};
use super::{App, GameState, lock};

const STATE_MINIMIZED: u32 = 1;
const STATE_ACTIVATED: u32 = 2;
const STATE_FULLSCREEN: u32 = 3;

/// Focus briefly belongs to nobody while it moves between the game and the overlay.
const FOCUS_GRACE: Duration = Duration::from_millis(150);

pub struct Toplevel {
    handle: ZwlrForeignToplevelHandleV1,
    app_id: String,
    title: String,
    minimized: bool,
    activated: bool,
    fullscreen: bool,
    outputs: Vec<WlOutput>,
    logged: bool,
}

impl Toplevel {
    fn new(handle: ZwlrForeignToplevelHandleV1) -> Toplevel {
        Toplevel {
            handle,
            app_id: String::new(),
            title: String::new(),
            minimized: false,
            activated: false,
            fullscreen: false,
            outputs: Vec::new(),
            logged: false,
        }
    }

    fn is_game(&self) -> bool {
        is_game(&self.app_id, &self.title)
    }
}

impl App {
    fn game_toplevel(&self) -> Option<&Toplevel> {
        let mut games = self.toplevels.values().filter(|toplevel| toplevel.is_game());
        let first = games.next()?;

        if first.activated {
            return Some(first);
        }

        Some(games.find(|toplevel| toplevel.activated).unwrap_or(first))
    }

    fn in_front(&mut self, activated: bool, output: Option<&WlOutput>) -> bool {
        if activated {
            self.unfocused_since = None;
            self.game_workspace = output.and_then(|output| self.workspaces.active_on(output));
            return true;
        }

        if !self.workspaces.is_active(self.game_workspace.as_ref()) {
            return false;
        }

        if self.keyboard_surface.is_some() {
            self.unfocused_since = None;
            return true;
        }

        if lock(&self.shared.game).flags & super::GAME_VISIBLE == 0 {
            return false;
        }

        if let Some(since) = self.unfocused_since {
            return since.elapsed() < FOCUS_GRACE;
        }

        self.unfocused_since = Some(Instant::now());

        self.loop_handle
            .insert_source(Timer::from_duration(FOCUS_GRACE), |_, _, app: &mut App| {
                app.update_toplevel_game();
                TimeoutAction::Drop
            })
            .is_ok()
    }

    /// Recomputes the game state from the foreign-toplevel list. Does nothing when a
    /// compositor-specific tracker is providing exact window positions instead.
    pub(super) fn update_toplevel_game(&mut self) {
        if self.ipc_tracking() {
            return;
        }

        let game = if self.toplevel_manager.is_some() {
            self.game_toplevel().map(|game| {
                (game.outputs.first().cloned(), game.minimized, game.activated, game.fullscreen)
            })
        } else {
            // No way to see other windows: assume the game is on the first output and
            // keep the overlay there for as long as the session runs.
            Some((None, false, true, false))
        };

        let (info, output) = match game {
            Some((game_output, minimized, activated, fullscreen)) => {
                let output = game_output.or_else(|| self.output_state.outputs().next());

                let size = output
                    .as_ref()
                    .and_then(|output| self.output_state.info(output))
                    .and_then(|info| info.logical_size)
                    .filter(|(width, height)| *width > 0 && *height > 0);

                let in_front = self.in_front(activated, output.as_ref());

                let info = GameInfo {
                    rect: size.map(|(width, height)| SoberRect {
                        monitor: 0,
                        x: 0,
                        y: 0,
                        width,
                        height,
                    }),
                    output: None,
                    present: true,
                    visible: !minimized && size.is_some() && in_front,
                    foreground: activated && !minimized,
                    fullscreen,
                };

                (info, output)
            }
            None => (GameInfo::default(), None),
        };

        let state = GameState::from_info(&info);
        let changed = {
            let mut game = lock(&self.shared.game);
            let changed = *game != state || self.game_output != output;
            *game = state;
            changed
        };

        self.game_output = output;

        if changed {
            log::info!(
                "wayland: game {} {}x{} flags={:#x}",
                if state.flags & super::GAME_PRESENT != 0 { "found" } else { "gone" },
                state.width,
                state.height,
                state.flags
            );
            self.sync();
        }
    }

    pub(super) fn activate_game(&self) -> bool {
        let Some(seat) = self.seat_state.seats().next() else {
            return false;
        };

        match self.game_toplevel() {
            Some(game) => {
                game.handle.activate(&seat);
                true
            }
            None => false,
        }
    }
}

impl Dispatch<ZwlrForeignToplevelManagerV1, ()> for App {
    fn event(
        app: &mut Self,
        _manager: &ZwlrForeignToplevelManagerV1,
        event: zwlr_foreign_toplevel_manager_v1::Event,
        _data: &(),
        _conn: &Connection,
        _qh: &QueueHandle<Self>,
    ) {
        match event {
            zwlr_foreign_toplevel_manager_v1::Event::Toplevel { toplevel } => {
                app.toplevels.insert(toplevel.id(), Toplevel::new(toplevel));
            }
            zwlr_foreign_toplevel_manager_v1::Event::Finished => {
                log::warn!("wayland: foreign toplevel manager finished");
                app.toplevels.clear();
                app.update_toplevel_game();
            }
            _ => {}
        }
    }

    event_created_child!(App, ZwlrForeignToplevelManagerV1, [
        EVT_TOPLEVEL_OPCODE => (ZwlrForeignToplevelHandleV1, ()),
    ]);
}

impl Dispatch<ZwlrForeignToplevelHandleV1, ()> for App {
    fn event(
        app: &mut Self,
        handle: &ZwlrForeignToplevelHandleV1,
        event: zwlr_foreign_toplevel_handle_v1::Event,
        _data: &(),
        _conn: &Connection,
        _qh: &QueueHandle<Self>,
    ) {
        let id: ObjectId = handle.id();

        if let zwlr_foreign_toplevel_handle_v1::Event::Closed = event {
            if let Some(toplevel) = app.toplevels.remove(&id) {
                toplevel.handle.destroy();

                if toplevel.is_game() {
                    app.update_toplevel_game();
                }
            }
            return;
        }

        let Some(toplevel) = app.toplevels.get_mut(&id) else {
            return;
        };

        match event {
            zwlr_foreign_toplevel_handle_v1::Event::Title { title } => toplevel.title = title,
            zwlr_foreign_toplevel_handle_v1::Event::AppId { app_id } => toplevel.app_id = app_id,
            zwlr_foreign_toplevel_handle_v1::Event::OutputEnter { output } => {
                if !toplevel.outputs.contains(&output) {
                    toplevel.outputs.push(output);
                }
            }
            zwlr_foreign_toplevel_handle_v1::Event::OutputLeave { output } => {
                toplevel.outputs.retain(|known| known != &output);
            }
            zwlr_foreign_toplevel_handle_v1::Event::State { state } => {
                let states: Vec<u32> = state
                    .chunks_exact(4)
                    .map(|bytes| u32::from_ne_bytes([bytes[0], bytes[1], bytes[2], bytes[3]]))
                    .collect();

                toplevel.minimized = states.contains(&STATE_MINIMIZED);
                toplevel.activated = states.contains(&STATE_ACTIVATED);
                toplevel.fullscreen = states.contains(&STATE_FULLSCREEN);
            }
            zwlr_foreign_toplevel_handle_v1::Event::Done => {
                if !toplevel.logged && !toplevel.app_id.is_empty() {
                    toplevel.logged = true;
                    log::debug!(
                        "wayland: toplevel app_id={:?} title={:?} game={}",
                        toplevel.app_id,
                        toplevel.title,
                        toplevel.is_game()
                    );
                }

                if toplevel.is_game() {
                    app.update_toplevel_game();
                }
            }
            _ => {}
        }
    }
}
