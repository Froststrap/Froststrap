// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

//! Draws a translucent box over the tracked game window and prints the game state.
//! Run inside a Wayland session with a window whose app id is `org.vinegarhq.Sober`.

use froststrap_overlay_layer::wayland::{GAME_PRESENT, Overlay};
use std::{thread, time::Duration};

fn main() {
    let overlay = Overlay::start();
    let surface = overlay.create_surface(true);
    if std::env::var_os("RECT_KEYBOARD").is_some() {
        overlay.set_keyboard(surface, 1);
    }
    let mut last = None;
    let toggle = std::env::var_os("RECT_TOGGLE").is_some();

    for step in 0..200 {
        if toggle && (step == 5 || step == 15) {
            overlay.set_visible(surface, false);
        }
        if toggle && (step == 10 || step == 20) {
            overlay.set_visible(surface, true);
        }

        let game = overlay.game_state();

        if last != Some(game) {
            println!(
                "game x={} y={} {}x{} flags={:#x}",
                game.x, game.y, game.width, game.height, game.flags
            );
            last = Some(game);
        }

        if game.flags & GAME_PRESENT != 0 && game.width > 0 && game.height > 0 {
            let (width, height) = (game.width, game.height);
            let mut pixels = vec![0u8; (width * height * 4) as usize];

            for (index, px) in pixels.chunks_exact_mut(4).enumerate() {
                let (x, y) = (index as i32 % width, index as i32 / width);
                let inside = x > 40 && x < 360 && y > 40 && y < 200;
                let colour: u32 = if inside { 0xC0_20_60_C0 } else { 0 };
                px.copy_from_slice(&colour.to_le_bytes());
            }

            overlay.submit(surface, &pixels, width, height, width * 4);
        }

        thread::sleep(Duration::from_millis(50));
    }

    overlay.shutdown();
}
