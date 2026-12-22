//! Logger using `tracing` to basically let the C# library callback to
//! then be able to use this logger and log stuff out in the lifetime.

pub trait LogSink: Send + Sync {
    fn log(&self, level: LogLevel, message: &str);
}

pub enum LogLevel {
    Trace,
    Debug,
    Info,
    Warn,
    Error,
    Fatal,
}
