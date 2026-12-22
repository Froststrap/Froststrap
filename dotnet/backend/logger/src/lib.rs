// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

#![no_std]

use core::{
    ffi::{c_char, c_int},
    fmt::{self, Write},
    ptr,
    sync::atomic::{AtomicPtr, Ordering},
};

/// Levels:
/// 1 = error, 2 = warn, 3 = info, 4 = debug, 5 = trace.
pub type LoggerCallback =
    extern "C" fn(level: c_int, target: *const c_char, message: *const c_char);

static CALLBACK: AtomicPtr<()> = AtomicPtr::new(ptr::null_mut());

struct NativeLogger;

struct Buffer<const N: usize> {
    bytes: [u8; N],
    len: usize,
}

impl<const N: usize> Buffer<N> {
    const fn new() -> Self {
        Self {
            bytes: [0; N],
            len: 0,
        }
    }

    fn as_ptr(&self) -> *const c_char {
        self.bytes.as_ptr().cast()
    }

    fn push(&mut self, byte: u8) {
        if self.len < N.saturating_sub(1) {
            self.bytes[self.len] = byte;
            self.len += 1;
        }
    }
}

impl<const N: usize> Write for Buffer<N> {
    fn write_str(&mut self, s: &str) -> fmt::Result {
        for byte in s.bytes() {
            if byte == 0 {
                self.push(b'\\');
                self.push(b'0');
            } else {
                self.push(byte);
            }
        }
        Ok(())
    }
}

impl log::Log for NativeLogger {
    fn enabled(&self, _metadata: &log::Metadata) -> bool {
        !CALLBACK.load(Ordering::Acquire).is_null()
    }

    fn log(&self, record: &log::Record) {
        let callback = CALLBACK.load(Ordering::Acquire);

        if callback.is_null() {
            return;
        }

        let level = match record.level() {
            log::Level::Error => 1,
            log::Level::Warn => 2,
            log::Level::Info => 3,
            log::Level::Debug => 4,
            log::Level::Trace => 5,
        };

        let mut target = Buffer::<256>::new();
        let mut message = Buffer::<1024>::new();

        _ = target.write_str(record.target());
        _ = write!(&mut message, "{}", record.args());

        let callback: LoggerCallback = unsafe { core::mem::transmute(callback) };

        callback(level, target.as_ptr(), message.as_ptr());
    }

    fn flush(&self) {}
}

static LOGGER: NativeLogger = NativeLogger;

/// Installs the host callback and enables logging.
pub fn set(callback: LoggerCallback) {
    let callback_ptr = callback as *const () as *mut ();

    _ = CALLBACK.compare_exchange(
        ptr::null_mut(),
        callback_ptr,
        Ordering::Release,
        Ordering::Relaxed,
    );

    _ = log::set_logger(&LOGGER);
    log::set_max_level(log::LevelFilter::Trace);
}

#[macro_export]
macro_rules! export_set_logger {
    () => {
        #[unsafe(no_mangle)]
        pub extern "C" fn set_logger(callback: $crate::LoggerCallback) {
            $crate::set(callback);
        }
    };
}
