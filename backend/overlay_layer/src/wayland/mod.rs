// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

mod handlers;
mod toplevels;
mod tracker;
mod workspaces;

use std::collections::{HashMap, VecDeque};
use std::error::Error;
use std::sync::atomic::{AtomicBool, AtomicI32, Ordering};
use std::sync::{Arc, Mutex, MutexGuard, mpsc};
use std::thread::{self, JoinHandle};
use std::time::{Duration, Instant};

use smithay_client_toolkit::{
    compositor::{CompositorState, Region},
    output::OutputState,
    reexports::{
        calloop::{self, EventLoop, LoopSignal, channel},
        calloop_wayland_source::WaylandSource,
        client::{
            Connection, Proxy, QueueHandle,
            backend::ObjectId,
            globals::registry_queue_init,
            protocol::{wl_keyboard, wl_output::WlOutput, wl_shm, wl_surface},
        },
    },
    registry::RegistryState,
    seat::{SeatState, pointer::{CursorIcon, ThemedPointer}},
    shell::{
        WaylandSurface,
        wlr_layer::{Anchor, KeyboardInteractivity, Layer, LayerShell, LayerSurface},
    },
    shm::{Shm, slot::SlotPool},
};
use wayland_protocols::ext::workspace::v1::client::ext_workspace_manager_v1::ExtWorkspaceManagerV1;
use wayland_protocols_wlr::foreign_toplevel::v1::client::zwlr_foreign_toplevel_manager_v1::ZwlrForeignToplevelManagerV1;

fn lock<T>(mutex: &Mutex<T>) -> MutexGuard<'_, T> {
    mutex
        .lock()
        .unwrap_or_else(|poisoned| poisoned.into_inner())
}

struct Frame {
    width: i32,
    height: i32,
    pixels: Vec<u8>,
}

#[repr(C)]
#[derive(Clone, Copy)]
pub struct InputEvent {
    pub surface: i32,
    pub kind: i32,
    pub code: u32,
    pub modifiers: u32,
    pub x: f32,
    pub y: f32,
    pub dx: f32,
    pub dy: f32,
    pub text: [u8; 32],
}

impl Default for InputEvent {
    fn default() -> Self {
        InputEvent {
            surface: -1,
            kind: 0,
            code: 0,
            modifiers: 0,
            x: 0.0,
            y: 0.0,
            dx: 0.0,
            dy: 0.0,
            text: [0; 32],
        }
    }
}

#[repr(C)]
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct GameState {
    pub x: i32,
    pub y: i32,
    pub width: i32,
    pub height: i32,
    pub flags: u32,
}

pub const GAME_PRESENT: u32 = 1;
pub const GAME_VISIBLE: u32 = 2;
pub const GAME_FOREGROUND: u32 = 4;
pub const GAME_MINIMISED: u32 = 8;
pub const GAME_MAXIMISED: u32 = 16;

impl GameState {
    fn from_info(info: &tracker::GameInfo) -> GameState {
        let mut flags = 0;

        if info.present {
            flags |= GAME_PRESENT;
        }

        if info.visible {
            flags |= GAME_VISIBLE;
        }

        if info.foreground {
            flags |= GAME_FOREGROUND;
        }

        if info.present && !info.visible {
            flags |= GAME_MINIMISED;
        }

        if info.fullscreen {
            flags |= GAME_MAXIMISED;
        }

        match info.rect {
            Some(rect) => GameState {
                x: rect.x,
                y: rect.y,
                width: rect.width,
                height: rect.height,
                flags,
            },
            None => GameState {
                x: 0,
                y: 0,
                width: 0,
                height: 0,
                flags,
            },
        }
    }
}

struct Shared {
    frames: Mutex<HashMap<i32, Frame>>,
    input: Mutex<VecDeque<InputEvent>>,
    game: Mutex<GameState>,
    game_output_name: Mutex<Option<String>>,
    ipc_tracking: AtomicBool,
    display: std::sync::atomic::AtomicUsize,
    surface_info: Mutex<HashMap<i32, SurfaceInfo>>,
}

#[repr(C)]
#[derive(Clone, Copy, Default)]
pub struct SurfaceInfo {
    pub surface: u64,
    pub generation: u32,
    pub configured: i32,
    pub width: i32,
    pub height: i32,
}

enum Command {
    Create { id: i32, tracked: bool },
    Destroy(i32),
    SetVisible { id: i32, visible: bool },
    SetRect { id: i32, x: i32, y: i32, width: i32, height: i32 },
    SetKeyboard { id: i32, mode: i32 },
    SetRegions { id: i32, rects: Vec<[i32; 4]> },
    Present(i32),
    Sync,
    Focus(mpsc::Sender<bool>),
    SetCursor(i32),
    SetExternal { id: i32, external: bool },
    Shutdown,
}

pub struct Overlay {
    shared: Arc<Shared>,
    sender: channel::Sender<Command>,
    thread: Option<JoinHandle<()>>,
    poll_thread: Option<JoinHandle<()>>,
    stop: Arc<AtomicBool>,
    next_id: AtomicI32,
}

impl Overlay {
    pub fn start() -> Overlay {
        let shared = Arc::new(Shared {
            frames: Mutex::new(HashMap::new()),
            input: Mutex::new(VecDeque::new()),
            game: Mutex::new(GameState::default()),
            game_output_name: Mutex::new(None),
            ipc_tracking: AtomicBool::new(false),
            display: std::sync::atomic::AtomicUsize::new(0),
            surface_info: Mutex::new(HashMap::new()),
        });
        let (sender, receiver) = channel::channel::<Command>();
        let stop = Arc::new(AtomicBool::new(false));

        let run_shared = shared.clone();
        let thread = thread::spawn(move || {
            if let Err(err) = run(run_shared, receiver) {
                log::error!("overlay stopped: {err}");
            }
        });

        let poll_shared = shared.clone();
        let poll_sender = sender.clone();
        let poll_stop = stop.clone();
        let poll_thread = thread::Builder::new()
            .name("froststrap-overlay-track".into())
            .spawn(move || poll_game(poll_shared, poll_sender, poll_stop))
            .ok();

        Overlay {
            shared,
            sender,
            thread: Some(thread),
            poll_thread,
            stop,
            next_id: AtomicI32::new(0),
        }
    }

    pub fn create_surface(&self, tracked: bool) -> i32 {
        let id = self.next_id.fetch_add(1, Ordering::Relaxed);
        let _ = self.sender.send(Command::Create { id, tracked });
        id
    }

    pub fn destroy_surface(&self, id: i32) {
        let _ = self.sender.send(Command::Destroy(id));
    }

    pub fn set_visible(&self, id: i32, visible: bool) {
        let _ = self.sender.send(Command::SetVisible { id, visible });
    }

    pub fn set_rect(&self, id: i32, x: i32, y: i32, width: i32, height: i32) {
        let _ = self.sender.send(Command::SetRect {
            id,
            x,
            y,
            width,
            height,
        });
    }

    pub fn display_ptr(&self) -> usize {
        self.shared.display.load(Ordering::Acquire)
    }

    pub fn surface_info(&self, id: i32) -> Option<SurfaceInfo> {
        lock(&self.shared.surface_info).get(&id).copied()
    }

    pub fn set_external(&self, id: i32, external: bool) {
        let _ = self.sender.send(Command::SetExternal { id, external });
    }

    pub fn set_cursor(&self, shape: i32) {
        let _ = self.sender.send(Command::SetCursor(shape));
    }

    pub fn set_keyboard(&self, id: i32, mode: i32) {
        let _ = self.sender.send(Command::SetKeyboard { id, mode });
    }

    pub fn set_regions(&self, id: i32, rects: Vec<[i32; 4]>) {
        let _ = self.sender.send(Command::SetRegions { id, rects });
    }

    pub fn submit(&self, id: i32, pixels: &[u8], width: i32, height: i32, stride: i32) {
        if width <= 0 || height <= 0 || stride < width.saturating_mul(4) {
            return;
        }

        let row_bytes = width as usize * 4;
        let needed = stride as usize * (height as usize - 1) + row_bytes;
        if pixels.len() < needed {
            return;
        }

        {
            let mut frames = lock(&self.shared.frames);
            let frame = frames.entry(id).or_insert_with(|| Frame {
                width: 0,
                height: 0,
                pixels: Vec::new(),
            });
            frame.width = width;
            frame.height = height;
            frame.pixels.resize(row_bytes * height as usize, 0);

            if stride as usize == row_bytes {
                frame
                    .pixels
                    .copy_from_slice(&pixels[..row_bytes * height as usize]);
            } else {
                for row in 0..height as usize {
                    let src = row * stride as usize;
                    let dst = row * row_bytes;
                    frame.pixels[dst..dst + row_bytes].copy_from_slice(&pixels[src..src + row_bytes]);
                }
            }
        }

        let _ = self.sender.send(Command::Present(id));
    }

    pub fn poke(&self, id: i32) {
        let _ = self.sender.send(Command::Present(id));
    }

    pub fn game_state(&self) -> GameState {
        *lock(&self.shared.game)
    }

    pub fn focus_game(&self) -> bool {
        if self.shared.ipc_tracking.load(Ordering::Relaxed) {
            return tracker::detect()
                .map(|tracker| tracker.focus_game())
                .unwrap_or(false);
        }

        let (reply, result) = mpsc::channel();
        if self.sender.send(Command::Focus(reply)).is_err() {
            return false;
        }

        result.recv_timeout(Duration::from_millis(500)).unwrap_or(false)
    }

    pub fn poll_input(&self, out: &mut [InputEvent]) -> usize {
        let mut queue = lock(&self.shared.input);
        let mut count = 0;
        while count < out.len() {
            match queue.pop_front() {
                Some(event) => {
                    out[count] = event;
                    count += 1;
                }
                None => break,
            }
        }
        count
    }

    pub fn shutdown(mut self) {
        self.stop.store(true, Ordering::Relaxed);
        let _ = self.sender.send(Command::Shutdown);

        if let Some(thread) = self.thread.take() {
            let _ = thread.join();
        }

        if let Some(thread) = self.poll_thread.take() {
            let _ = thread.join();
        }
    }
}

fn poll_game(shared: Arc<Shared>, sender: channel::Sender<Command>, stop: Arc<AtomicBool>) {
    let Some(tracker) = tracker::detect() else {
        log::info!("wayland: no compositor-specific tracker, using foreign-toplevel tracking");
        return;
    };

    log::info!("wayland: using compositor IPC for game tracking");
    shared.ipc_tracking.store(true, Ordering::Relaxed);

    while !stop.load(Ordering::Relaxed) {
        let info = tracker.game_info();
        let state = GameState::from_info(&info);

        let changed = {
            let mut game = lock(&shared.game);
            let mut output = lock(&shared.game_output_name);
            let changed = *game != state || *output != info.output;
            *game = state;
            *output = info.output;
            changed
        };

        if changed && sender.send(Command::Sync).is_err() {
            return;
        }

        thread::sleep(Duration::from_millis(33));
    }
}

const CONFIGURE_TIMEOUT: Duration = Duration::from_millis(750);
const RETIRED_LIFETIME: Duration = Duration::from_secs(2);

struct Surface {
    layer: LayerSurface,
    output: Option<WlOutput>,
    keyboard_mode: i32,
    regions: Vec<[i32; 4]>,
    tracked: bool,
    visible: bool,
    configured: bool,
    mapped: bool,
    unconfigured_since: Option<Instant>,
    external: bool,
    generation: u32,
    x: i32,
    y: i32,
    width: i32,
    height: i32,
}

impl Surface {
    fn apply_game(&mut self, game: GameState) {
        if game.flags & GAME_PRESENT != 0 {
            self.set_geometry(game.x, game.y, game.width, game.height);
        } else {
            self.set_geometry(0, 0, 1, 1);
        }
    }

    fn set_geometry(&mut self, x: i32, y: i32, width: i32, height: i32) {
        let width = width.max(1);
        let height = height.max(1);

        if self.x == x && self.y == y && self.width == width && self.height == height {
            return;
        }

        self.x = x;
        self.y = y;
        self.width = width;
        self.height = height;

        self.layer.set_size(width as u32, height as u32);
        self.layer.set_margin(y, 0, 0, x);
        self.layer.commit();
    }
}

struct App {
    registry_state: RegistryState,
    output_state: OutputState,
    compositor: CompositorState,
    seat_state: SeatState,
    layer_shell: LayerShell,
    shm: Shm,
    pool: SlotPool,
    shared: Arc<Shared>,
    signal: LoopSignal,
    loop_handle: calloop::LoopHandle<'static, App>,
    qh: QueueHandle<App>,
    surfaces: HashMap<i32, Surface>,
    pointer: Option<ThemedPointer>,
    cursor: CursorIcon,
    conn: Connection,
    keyboard: Option<wl_keyboard::WlKeyboard>,
    keyboard_surface: Option<i32>,
    modifiers: u32,
    toplevel_manager: Option<ZwlrForeignToplevelManagerV1>,
    retired: Vec<(Instant, LayerSurface)>,
    toplevels: HashMap<ObjectId, toplevels::Toplevel>,
    game_output: Option<WlOutput>,
    workspaces: workspaces::Workspaces,
    game_workspace: Option<ObjectId>,
    unfocused_since: Option<Instant>,
}

fn cursor_icon(shape: i32) -> CursorIcon {
    match shape {
        1 => CursorIcon::Pointer,
        2 => CursorIcon::Text,
        3 => CursorIcon::Move,
        4 => CursorIcon::EwResize,
        5 => CursorIcon::NsResize,
        6 => CursorIcon::NwseResize,
        7 => CursorIcon::NeswResize,
        8 => CursorIcon::NotAllowed,
        9 => CursorIcon::Wait,
        10 => CursorIcon::Grab,
        11 => CursorIcon::Grabbing,
        _ => CursorIcon::Default,
    }
}

fn keyboard_interactivity(mode: i32) -> KeyboardInteractivity {
    match mode {
        1 => KeyboardInteractivity::Exclusive,
        2 => KeyboardInteractivity::OnDemand,
        _ => KeyboardInteractivity::None,
    }
}

impl App {
    fn ipc_tracking(&self) -> bool {
        self.shared.ipc_tracking.load(Ordering::Relaxed)
    }

    fn desired_output(&self) -> Option<WlOutput> {
        if !self.ipc_tracking() {
            return self.game_output.clone();
        }

        let name = lock(&self.shared.game_output_name).clone()?;
        self.output_state.outputs().find(|output| {
            self.output_state
                .info(output)
                .and_then(|info| info.name)
                .is_some_and(|known| known == name)
        })
    }

    fn new_layer(&self, output: Option<&WlOutput>, keyboard_mode: i32, regions: &[[i32; 4]]) -> LayerSurface {
        let surface = self.compositor.create_surface(&self.qh);

        let layer = self.layer_shell.create_layer_surface(
            &self.qh,
            surface,
            Layer::Overlay,
            Some("froststrap-overlay"),
            output,
        );

        layer.set_anchor(Anchor::TOP | Anchor::LEFT);
        layer.set_exclusive_zone(-1);
        layer.set_keyboard_interactivity(keyboard_interactivity(keyboard_mode));
        layer.set_size(1, 1);

        if let Ok(region) = Region::new(&self.compositor) {
            for [x, y, w, h] in regions {
                if *w > 0 && *h > 0 {
                    region.add(*x, *y, *w, *h);
                }
            }
            layer.wl_surface().set_input_region(Some(region.wl_region()));
        }

        layer.commit();
        layer
    }

    /// Layer surfaces cannot change output after creation, so moving the overlay to
    /// the game's output means replacing the surface while keeping its settings.
    fn move_surfaces_to(&mut self, output: Option<WlOutput>) {
        let ids: Vec<i32> = self
            .surfaces
            .iter()
            .filter(|(_, surface)| surface.output != output)
            .map(|(id, _)| *id)
            .collect();

        for id in ids {
            let Some(old) = self.surfaces.remove(&id) else {
                continue;
            };

            log::info!("wayland: moving surface id={id} to the game's output");
            self.recreate(id, old, output.clone());
        }
    }

    fn recreate(&mut self, id: i32, old: Surface, output: Option<WlOutput>) {
        let (keyboard_mode, regions): (i32, &[[i32; 4]]) =
            if old.visible { (old.keyboard_mode, &old.regions) } else { (0, &[]) };
        let layer = self.new_layer(output.as_ref(), keyboard_mode, regions);

        let mut surface = Surface {
            layer,
            output: output.clone(),
            keyboard_mode: old.keyboard_mode,
            regions: old.regions.clone(),
            tracked: old.tracked,
            visible: old.visible,
            configured: false,
            mapped: false,
            unconfigured_since: old.visible.then(Instant::now),
            external: old.external,
            generation: old.generation.wrapping_add(1),
            x: 0,
            y: 0,
            width: 1,
            height: 1,
        };
        surface.set_geometry(old.x, old.y, old.width, old.height);

        if old.external {
            old.layer.wl_surface().attach(None, 0, 0);
            old.layer.commit();
            self.retired.push((Instant::now(), old.layer));
        } else {
            drop(old);
        }

        self.surfaces.insert(id, surface);
    }

    fn publish(&self) {
        let mut info = lock(&self.shared.surface_info);
        info.clear();
        for (id, surface) in &self.surfaces {
            info.insert(
                *id,
                SurfaceInfo {
                    surface: surface.layer.wl_surface().id().as_ptr() as u64,
                    generation: surface.generation,
                    configured: surface.configured as i32,
                    width: surface.width,
                    height: surface.height,
                },
            );
        }
    }

    fn surface_id(&self, surface: &wl_surface::WlSurface) -> Option<i32> {
        self.surfaces
            .iter()
            .find(|(_, value)| value.layer.wl_surface() == surface)
            .map(|(id, _)| *id)
    }

    fn push_input(&self, event: InputEvent) {
        let mut queue = lock(&self.shared.input);
        if queue.len() >= 4096 {
            queue.pop_front();
        }
        queue.push_back(event);
    }

    fn draw(&mut self, id: i32) {
        {
            let Some(surface) = self.surfaces.get(&id) else {
                log::warn!("wayland: draw id={id} skipped — surface missing");
                return;
            };

            if !surface.visible {
                log::trace!("wayland: draw id={id} skipped — not visible");
                return;
            }

            if !surface.configured {
                let stalled = surface
                    .unconfigured_since
                    .is_some_and(|since| since.elapsed() >= CONFIGURE_TIMEOUT);

                if stalled {
                    log::warn!("wayland: surface id={id} was never configured, recreating it");
                    if let Some(old) = self.surfaces.remove(&id) {
                        let output = old.output.clone();
                        self.recreate(id, old, output);
                    }
                } else {
                    log::trace!("wayland: draw id={id} skipped — not configured yet");
                }
                return;
            }

            if surface.external {
                return;
            }
        }

        self.present(id, false);
    }

    fn present(&mut self, id: i32, blank: bool) {

        let (width, height) = {
            let surface = &self.surfaces[&id];
            (surface.width.max(1), surface.height.max(1))
        };

        let Ok((buffer, canvas)) =
            self.pool
                .create_buffer(width, height, width * 4, wl_shm::Format::Argb8888)
        else {
            return;
        };

        canvas.fill(0);

        {
            let frames = lock(&self.shared.frames);

            match frames.get(&id).filter(|_| !blank) {
                Some(frame) => {
                    let copy_width = frame.width.min(width).max(0) as usize;
                    let copy_height = frame.height.min(height).max(0) as usize;
                    let src_stride = frame.width as usize * 4;
                    let dst_stride = width as usize * 4;

                    if src_stride > 0 && copy_height > 0 && frame.pixels.len() >= copy_height * src_stride {
                        for row in 0..copy_height {
                            let src = row * src_stride;
                            let dst = row * dst_stride;
                            canvas[dst..dst + copy_width * 4]
                                .copy_from_slice(&frame.pixels[src..src + copy_width * 4]);
                        }
                    }
                }
                None if blank => {}
                None => log::warn!("wayland: draw id={id} NO FRAME — rendering transparent pixels"),
            }
        }

        let layer = &self.surfaces[&id].layer;
        layer.wl_surface().damage_buffer(0, 0, width, height);

        if buffer.attach_to(layer.wl_surface()).is_ok() {
            layer.commit();
            log::trace!("wayland: draw id={id} committed {width}x{height}");
            if let Some(surface) = self.surfaces.get_mut(&id) {
                surface.mapped = true;
            }
        } else {
            log::error!("wayland: draw id={id} buffer attach failed");
        }
    }

    fn hide(&mut self, id: i32) {
        let Some(surface) = self.surfaces.get_mut(&id) else {
            return;
        };

        surface.unconfigured_since = None;
        surface.layer.set_keyboard_interactivity(KeyboardInteractivity::None);
        if let Ok(region) = Region::new(&self.compositor) {
            surface.layer.wl_surface().set_input_region(Some(region.wl_region()));
        }

        if surface.mapped && surface.configured && !surface.external {
            self.present(id, true);
        } else {
            surface.layer.commit();
        }
    }

    fn show(&mut self, id: i32) {
        let Some(surface) = self.surfaces.get_mut(&id) else {
            return;
        };

        surface
            .layer
            .set_keyboard_interactivity(keyboard_interactivity(surface.keyboard_mode));
        if let Ok(region) = Region::new(&self.compositor) {
            for [x, y, w, h] in &surface.regions {
                if *w > 0 && *h > 0 {
                    region.add(*x, *y, *w, *h);
                }
            }
            surface.layer.wl_surface().set_input_region(Some(region.wl_region()));
        }
        surface.layer.commit();

        if !surface.configured && surface.unconfigured_since.is_none() {
            surface.unconfigured_since = Some(Instant::now());
        }

        self.sync();
    }

    fn sync(&mut self) {
        let game = {
            let game = lock(&self.shared.game);
            *game
        };

        let output = self.desired_output();
        if output.is_some() {
            self.move_surfaces_to(output);
        }

        let tracked: Vec<i32> = self
            .surfaces
            .iter()
            .filter(|(_, surface)| surface.tracked)
            .map(|(id, _)| *id)
            .collect();

        for id in tracked {
            if let Some(surface) = self.surfaces.get_mut(&id) {
                surface.apply_game(game);
            }
        }

        let visible: Vec<i32> = self
            .surfaces
            .iter()
            .filter(|(_, surface)| surface.visible)
            .map(|(id, _)| *id)
            .collect();

        for id in visible {
            self.draw(id);
        }
    }

    fn set_regions(&mut self, id: i32, rects: Vec<[i32; 4]>) {
        let Some(surface) = self.surfaces.get_mut(&id) else {
            return;
        };

        surface.regions = rects.clone();
        if !surface.visible {
            return;
        }

        let Ok(region) = Region::new(&self.compositor) else {
            return;
        };

        for [x, y, w, h] in rects {
            if w > 0 && h > 0 {
                region.add(x, y, w, h);
            }
        }

        surface
            .layer
            .wl_surface()
            .set_input_region(Some(region.wl_region()));
        surface.layer.commit();
    }

    fn set_keyboard(&mut self, id: i32, mode: i32) {
        let Some(surface) = self.surfaces.get_mut(&id) else {
            return;
        };

        surface.keyboard_mode = mode;
        if !surface.visible {
            return;
        }
        surface.layer.set_keyboard_interactivity(keyboard_interactivity(mode));
        surface.layer.commit();
    }

    fn handle(&mut self, command: Command) {
        match command {
            Command::Create { id, tracked } => {
                log::info!("wayland: create layer surface id={id} tracked={tracked}");
                let output = self.desired_output();
                let layer = self.new_layer(output.as_ref(), 0, &[]);

                self.surfaces.insert(
                    id,
                    Surface {
                        layer,
                        output,
                        keyboard_mode: 0,
                        regions: Vec::new(),
                        tracked,
                        visible: true,
                        configured: false,
                        mapped: false,
                        unconfigured_since: Some(Instant::now()),
                        external: false,
                        generation: 0,
                        x: 0,
                        y: 0,
                        width: 1,
                        height: 1,
                    },
                );

                self.sync();
            }
            Command::Destroy(id) => {
                log::info!("wayland: destroy layer surface id={id}");
                if let Some(old) = self.surfaces.remove(&id)
                    && old.external
                {
                    old.layer.wl_surface().attach(None, 0, 0);
                    old.layer.commit();
                    self.retired.push((Instant::now(), old.layer));
                }
                lock(&self.shared.frames).remove(&id);
            }
            Command::SetVisible { id, visible } => {
                log::info!("wayland: set_visible id={id} visible={visible}");
                if let Some(surface) = self.surfaces.get_mut(&id) {
                    surface.visible = visible;
                }

                if visible {
                    self.show(id);
                } else {
                    self.hide(id);
                }
            }
            Command::SetRect {
                id,
                x,
                y,
                width,
                height,
            } => {
                let tracked = self
                    .surfaces
                    .get(&id)
                    .map(|surface| surface.tracked)
                    .unwrap_or(true);

                if !tracked {
                    if let Some(surface) = self.surfaces.get_mut(&id) {
                        surface.set_geometry(x, y, width, height);
                    }
                }

                if self.surfaces.get(&id).map(|s| s.visible).unwrap_or(false) {
                    self.draw(id);
                }
            }
            Command::SetKeyboard { id, mode } => self.set_keyboard(id, mode),
            Command::SetRegions { id, rects } => self.set_regions(id, rects),
            Command::Present(id) => self.draw(id),
            Command::Sync => self.sync(),
            Command::Focus(reply) => {
                let _ = reply.send(self.activate_game());
            }
            Command::SetCursor(shape) => {
                let icon = cursor_icon(shape);
                if icon != self.cursor {
                    self.cursor = icon;
                    if let Some(themed) = self.pointer.as_ref() {
                        let _ = themed.set_cursor(&self.conn, icon);
                    }
                }
            }
            Command::SetExternal { id, external } => {
                if let Some(surface) = self.surfaces.get_mut(&id) {
                    surface.external = external;
                }
                self.sync();
            }
            Command::Shutdown => self.signal.stop(),
        }

        self.retired
            .retain(|(since, _)| since.elapsed() < RETIRED_LIFETIME);
        self.publish();
    }
}

fn run(shared: Arc<Shared>, receiver: channel::Channel<Command>) -> Result<(), Box<dyn Error>> {
    let conn = Connection::connect_to_env()?;
    let (globals, event_queue) = registry_queue_init(&conn)?;
    let qh = event_queue.handle();

    shared
        .display
        .store(conn.backend().display_ptr() as usize, Ordering::Release);

    let compositor = CompositorState::bind(&globals, &qh)?;
    let layer_shell = LayerShell::bind(&globals, &qh).map_err(|_| {
        "the compositor does not support wlr-layer-shell (GNOME, for example), so the overlay cannot be shown"
    })?;
    let shm = Shm::bind(&globals, &qh)?;
    let pool = SlotPool::new(4096, &shm)?;

    let mut event_loop: EventLoop<App> = EventLoop::try_new()?;
    let handle = event_loop.handle();

    WaylandSource::new(conn.clone(), event_queue)
        .insert(handle.clone())
        .map_err(|_| "failed to register the wayland source")?;

    handle
        .insert_source(receiver, |event, _, app| match event {
            channel::Event::Msg(command) => app.handle(command),
            channel::Event::Closed => app.signal.stop(),
        })
        .map_err(|_| "failed to register the command channel")?;

    let toplevel_manager = globals
        .bind::<ZwlrForeignToplevelManagerV1, _, _>(&qh, 1..=3, ())
        .map_err(|err| log::warn!("wayland: foreign toplevel tracking unavailable: {err}"))
        .ok();

    if let Err(err) = globals.bind::<ExtWorkspaceManagerV1, _, _>(&qh, 1..=1, ()) {
        log::info!("wayland: workspace tracking unavailable: {err}");
    }

    let mut app = App {
        registry_state: RegistryState::new(&globals),
        output_state: OutputState::new(&globals, &qh),
        compositor,
        seat_state: SeatState::new(&globals, &qh),
        layer_shell,
        shm,
        pool,
        shared,
        signal: event_loop.get_signal(),
        loop_handle: handle.clone(),
        qh,
        surfaces: HashMap::new(),
        pointer: None,
        cursor: CursorIcon::Default,
        conn: conn.clone(),
        keyboard: None,
        keyboard_surface: None,
        modifiers: 0,
        toplevel_manager,
        retired: Vec::new(),
        toplevels: HashMap::new(),
        game_output: None,
        workspaces: workspaces::Workspaces::default(),
        game_workspace: None,
        unfocused_since: None,
    };

    event_loop.run(None, &mut app, |_| {})?;
    Ok(())
}
