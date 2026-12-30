// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

use std::collections::{HashMap, VecDeque};
use std::error::Error;
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::{Arc, Mutex, MutexGuard};
use std::thread::{self, JoinHandle};
use std::time::Duration;

use ashpd::desktop::global_shortcuts::{BindShortcutsOptions, GlobalShortcuts, NewShortcut};
use ashpd::desktop::{CreateSessionOptions, Session};
use futures::channel::mpsc::{UnboundedReceiver, UnboundedSender, unbounded};
use futures::future::FutureExt;
use futures::stream::StreamExt;

fn lock<T>(m: &Mutex<T>) -> MutexGuard<'_, T> {
    m.lock().unwrap_or_else(|poisoned| poisoned.into_inner())
}

enum Command {
    Register {
        id: i32,
        shortcut_id: String,
        description: String,
        trigger: String,
    },
    Unregister(i32),
    Shutdown,
}

pub struct Portal {
    sender: UnboundedSender<Command>,
    activations: Arc<Mutex<VecDeque<i32>>>,
    thread: Option<JoinHandle<()>>,
    stop: Arc<AtomicBool>,
}

impl Portal {
    pub fn start() -> Option<Portal> {
        let prepared = async_io::block_on(async {
            let connection = match zbus::Connection::session().await {
                Ok(connection) => connection,
                Err(err) => {
                    log::error!("portal session bus unavailable: {err}");
                    return None;
                }
            };

            // xdg-desktop-portal >= 1.20 requires unsandboxed apps to
            // register their app id on the same connection used for the session.
            let app_id = match ashpd::AppID::try_from("com.froststrap.Froststrap") {
                Ok(app_id) => app_id,
                Err(_) => {
                    log::error!("portal app id is invalid");
                    return None;
                }
            };
            if let Err(err) = ashpd::register_host_app_with_connection(connection.clone(), app_id).await {
                log::error!("portal Registry.Register failed: {err}");
                return None;
            }

            let proxy = match GlobalShortcuts::with_connection(connection).await {
                Ok(proxy) => proxy,
                Err(err) => {
                    log::error!("portal global shortcuts unavailable: {err}");
                    return None;
                }
            };
            let session = match proxy.create_session(CreateSessionOptions::default()).await {
                Ok(session) => session,
                Err(err) => {
                    log::error!("portal create_session failed: {err}");
                    return None;
                }
            };
            Some((proxy, session))
        })?;

        let (proxy, session) = prepared;
        let (sender, receiver) = unbounded();
        let activations = Arc::new(Mutex::new(VecDeque::new()));
        let stop = Arc::new(AtomicBool::new(false));

        let thread_activations = activations.clone();
        let thread_stop = stop.clone();

        let thread = thread::Builder::new()
            .name("froststrap-portal".into())
            .spawn(move || {
                if let Err(err) =
                    async_io::block_on(run(proxy, session, receiver, thread_activations, thread_stop))
                {
                    log::error!("portal stopped: {err}");
                }
            })
            .ok()?;

        Some(Portal {
            sender,
            activations,
            thread: Some(thread),
            stop,
        })
    }

    pub fn register(
        &self,
        id: i32,
        shortcut_id: String,
        description: String,
        trigger: String,
    ) -> bool {
        self.sender
            .unbounded_send(Command::Register {
                id,
                shortcut_id,
                description,
                trigger,
            })
            .is_ok()
    }

    pub fn unregister(&self, id: i32) -> bool {
        self.sender.unbounded_send(Command::Unregister(id)).is_ok()
    }

    pub fn poll(&self) -> i32 {
        lock(&self.activations).pop_front().unwrap_or(-1)
    }

    pub fn shutdown(mut self) {
        self.stop.store(true, Ordering::Relaxed);
        let _ = self.sender.unbounded_send(Command::Shutdown);
        if let Some(handle) = self.thread.take() {
            let _ = handle.join();
        }
    }
}

async fn bind_all(
    portal: &GlobalShortcuts,
    session: &mut Option<Session<GlobalShortcuts>>,
    desired: &HashMap<String, (i32, String, String)>,
) -> HashMap<String, i32> {
    if let Some(old) = session.take() {
        let _ = old.close().await;
    }

    if desired.is_empty() {
        return HashMap::new();
    }

    let created = match portal.create_session(CreateSessionOptions::default()).await {
        Ok(created) => created,
        Err(err) => {
            log::error!("portal create_session failed: {err}");
            return HashMap::new();
        }
    };

    let mut ids: Vec<&String> = desired.keys().collect();
    ids.sort();
    let shortcuts: Vec<NewShortcut> = ids
        .iter()
        .map(|shortcut_id| {
            let (_, description, trigger) = &desired[*shortcut_id];
            NewShortcut::new(shortcut_id.as_str(), description.as_str())
                .preferred_trigger(trigger.as_str())
        })
        .collect();

    let mut bound = HashMap::new();
    match portal
        .bind_shortcuts(&created, &shortcuts, None, BindShortcutsOptions::default())
        .await
    {
        Ok(request) => match request.response() {
            Ok(response) => {
                for shortcut in response.shortcuts() {
                    if let Some((id, _, trigger)) = desired.get(shortcut.id()) {
                        log::info!(
                            "portal shortcut bound: {} ({}), requested {}",
                            shortcut.id(),
                            shortcut.trigger_description(),
                            trigger
                        );
                        bound.insert(shortcut.id().to_owned(), *id);
                    }
                }
                if bound.len() < desired.len() {
                    log::warn!(
                        "portal bound {} of {} shortcuts",
                        bound.len(),
                        desired.len()
                    );
                }
            }
            Err(err) => log::error!("portal bind response failed: {err}"),
        },
        Err(err) => log::error!("portal bind failed: {err}"),
    }

    *session = Some(created);
    bound
}

async fn run(
    portal: GlobalShortcuts,
    session: Session<GlobalShortcuts>,
    mut receiver: UnboundedReceiver<Command>,
    activations: Arc<Mutex<VecDeque<i32>>>,
    stop: Arc<AtomicBool>,
) -> Result<(), Box<dyn Error + Send + Sync>> {
    let activation_stream = portal.receive_activated().await?;
    futures::pin_mut!(activation_stream);
    let mut activation_stream = activation_stream.fuse();

    let mut session = Some(session);
    let mut desired: HashMap<String, (i32, String, String)> = HashMap::new();
    let mut bound: HashMap<String, i32> = HashMap::new();
    let mut dirty = false;

    loop {
        if stop.load(Ordering::Relaxed) {
            break;
        }

        let waiting = dirty;
        let settle = async move {
            if waiting {
                async_io::Timer::after(Duration::from_millis(300)).await;
            } else {
                futures::future::pending::<()>().await;
            }
        }
        .fuse();
        futures::pin_mut!(settle);

        futures::select! {
            activation = activation_stream.next() => {
                match activation {
                    Some(activated) => {
                        log::info!("portal shortcut activated: {}", activated.shortcut_id());
                        if let Some(&id) = bound.get(activated.shortcut_id()) {
                            let mut queue = lock(&activations);
                            if queue.len() >= 256 {
                                queue.pop_front();
                            }
                            queue.push_back(id);
                        }
                    }
                    None => break,
                }
            }
            cmd = receiver.next() => {
                match cmd {
                    Some(Command::Register { id, shortcut_id, description, trigger }) => {
                        desired.retain(|_, (value, _, _)| *value != id);
                        desired.insert(shortcut_id, (id, description, trigger));
                        dirty = true;
                    }
                    Some(Command::Unregister(id)) => {
                        desired.retain(|_, (value, _, _)| *value != id);
                        bound.retain(|_, value| *value != id);
                    }
                    Some(Command::Shutdown) | None => break,
                }
            }
            () = settle => {
                dirty = false;
                bound = bind_all(&portal, &mut session, &desired).await;
            }
        }
    }

    if let Some(session) = session {
        let _ = session.close().await;
    }

    Ok(())
}
