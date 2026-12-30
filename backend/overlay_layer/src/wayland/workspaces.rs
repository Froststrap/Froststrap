// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

//! Active workspace tracking through `ext_workspace_manager_v1`.
//!
//! The protocol does not say which workspace a window is on, so the game's workspace is
//! taken to be the active one on its output whenever the game has focus.

use smithay_client_toolkit::reexports::client::{
    Connection, Dispatch, Proxy, QueueHandle, WEnum, backend::ObjectId, event_created_child,
    protocol::wl_output::WlOutput,
};
use wayland_protocols::ext::workspace::v1::client::{
    ext_workspace_group_handle_v1::{self, ExtWorkspaceGroupHandleV1},
    ext_workspace_handle_v1::{self, ExtWorkspaceHandleV1, State},
    ext_workspace_manager_v1::{
        self, EVT_WORKSPACE_GROUP_OPCODE, EVT_WORKSPACE_OPCODE, ExtWorkspaceManagerV1,
    },
};

use super::App;

#[derive(Default)]
pub struct Workspaces {
    active: std::collections::HashMap<ObjectId, bool>,
    groups: std::collections::HashMap<ObjectId, Group>,
}

#[derive(Default)]
struct Group {
    outputs: Vec<WlOutput>,
    workspaces: Vec<ObjectId>,
}

impl Workspaces {
    pub fn active_on(&self, output: &WlOutput) -> Option<ObjectId> {
        self.groups
            .values()
            .filter(|group| group.outputs.contains(output))
            .flat_map(|group| &group.workspaces)
            .find(|id| self.active.get(id) == Some(&true))
            .cloned()
    }

    /// Unknown workspaces count as active, so a missing protocol never hides the overlay.
    pub fn is_active(&self, workspace: Option<&ObjectId>) -> bool {
        workspace
            .and_then(|id| self.active.get(id))
            .copied()
            .unwrap_or(true)
    }
}

impl Dispatch<ExtWorkspaceManagerV1, ()> for App {
    fn event(
        app: &mut Self,
        _manager: &ExtWorkspaceManagerV1,
        event: ext_workspace_manager_v1::Event,
        _data: &(),
        _conn: &Connection,
        _qh: &QueueHandle<Self>,
    ) {
        match event {
            ext_workspace_manager_v1::Event::WorkspaceGroup { workspace_group } => {
                app.workspaces
                    .groups
                    .insert(workspace_group.id(), Group::default());
            }
            ext_workspace_manager_v1::Event::Workspace { workspace } => {
                app.workspaces.active.insert(workspace.id(), false);
            }
            ext_workspace_manager_v1::Event::Done => app.update_toplevel_game(),
            ext_workspace_manager_v1::Event::Finished => {
                app.workspaces = Workspaces::default();
                app.update_toplevel_game();
            }
            _ => {}
        }
    }

    event_created_child!(App, ExtWorkspaceManagerV1, [
        EVT_WORKSPACE_GROUP_OPCODE => (ExtWorkspaceGroupHandleV1, ()),
        EVT_WORKSPACE_OPCODE => (ExtWorkspaceHandleV1, ()),
    ]);
}

impl Dispatch<ExtWorkspaceGroupHandleV1, ()> for App {
    fn event(
        app: &mut Self,
        handle: &ExtWorkspaceGroupHandleV1,
        event: ext_workspace_group_handle_v1::Event,
        _data: &(),
        _conn: &Connection,
        _qh: &QueueHandle<Self>,
    ) {
        if let ext_workspace_group_handle_v1::Event::Removed = event {
            app.workspaces.groups.remove(&handle.id());
            handle.destroy();
            return;
        }

        let Some(group) = app.workspaces.groups.get_mut(&handle.id()) else {
            return;
        };

        match event {
            ext_workspace_group_handle_v1::Event::OutputEnter { output } => {
                group.outputs.push(output);
            }
            ext_workspace_group_handle_v1::Event::OutputLeave { output } => {
                group.outputs.retain(|known| known != &output);
            }
            ext_workspace_group_handle_v1::Event::WorkspaceEnter { workspace } => {
                group.workspaces.push(workspace.id());
            }
            ext_workspace_group_handle_v1::Event::WorkspaceLeave { workspace } => {
                group.workspaces.retain(|known| known != &workspace.id());
            }
            _ => {}
        }
    }
}

impl Dispatch<ExtWorkspaceHandleV1, ()> for App {
    fn event(
        app: &mut Self,
        handle: &ExtWorkspaceHandleV1,
        event: ext_workspace_handle_v1::Event,
        _data: &(),
        _conn: &Connection,
        _qh: &QueueHandle<Self>,
    ) {
        match event {
            ext_workspace_handle_v1::Event::State {
                state: WEnum::Value(state),
            } => {
                app.workspaces
                    .active
                    .insert(handle.id(), state.contains(State::Active));
            }
            ext_workspace_handle_v1::Event::Removed => {
                app.workspaces.active.remove(&handle.id());
                handle.destroy();
            }
            _ => {}
        }
    }
}
