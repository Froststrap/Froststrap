//! Functions and data the host provides to the .NET library

use std::{
    ffi::{CStr, CString, c_char, c_int},
    path::Path,
    ptr,
};

use log::{Level, Record};

use crate::console;

type LogFn = unsafe extern "C" fn(level: c_int, target: *const c_char, message: *const c_char);

/// Mirrors `HostApi` in `dotnet/backend/Logging.cs`.
#[repr(C)]
pub struct Host {
    log: LogFn,
    log_file: *const c_char,
    attach_console: extern "C" fn(),
}

impl Host {
    pub fn new(log_file: Option<&Path>) -> Self {
        let log_file = log_file
            .and_then(|path| CString::new(path.to_string_lossy().as_bytes()).ok())
            .map_or(ptr::null(), |path| path.into_raw().cast_const());

        Self {
            log: host_log,
            log_file,
            attach_console: console::attach_to_parent,
        }
    }
}

unsafe extern "C" fn host_log(level: c_int, target: *const c_char, message: *const c_char) {
    let level = match level {
        1 => Level::Error,
        2 => Level::Warn,
        3 => Level::Info,
        4 => Level::Debug,
        _ => Level::Trace,
    };

    if level > log::max_level() || target.is_null() || message.is_null() {
        return;
    }

    let (target, message) = unsafe { (CStr::from_ptr(target), CStr::from_ptr(message)) };

    log::logger().log(
        &Record::builder()
            .level(level)
            .target(&target.to_string_lossy())
            .args(format_args!("{}", message.to_string_lossy()))
            .build(),
    );
}
