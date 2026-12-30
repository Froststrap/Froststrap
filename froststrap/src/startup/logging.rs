//! Logging to the console and to a file

use std::{
    env, fmt, fs,
    io::{IsTerminal, stdout},
};

use froststrap_core::paths;
use tracing::level_filters::LevelFilter;
use tracing_appender::rolling::{RollingFileAppender, Rotation};
use tracing_subscriber::{
    field::RecordFields,
    fmt::{FormatFields, format::{DefaultFields, Writer}, layer},
    layer::SubscriberExt,
    util::SubscriberInitExt,
};

const MAX_LOG_FILES: usize = 7;

struct FileFields(DefaultFields);

impl<'writer> FormatFields<'writer> for FileFields {
    fn format_fields<R: RecordFields>(&self, writer: Writer<'writer>, fields: R) -> fmt::Result {
        self.0.format_fields(writer, fields)
    }
}

fn use_ansi() -> bool {
    stdout().is_terminal() && env::var_os("NO_COLOR").is_none_or(|value| value.is_empty())
}

pub fn init() {
    let directory = paths::logs().join("host");
    _ = fs::create_dir_all(&directory);
    let appender = RollingFileAppender::builder()
        .rotation(Rotation::DAILY)
        .filename_prefix("host")
        .filename_suffix("log")
        .max_log_files(MAX_LOG_FILES)
        .build(&directory);

    let (appender, error) = match appender {
        Ok(appender) => (Some(appender), None),
        Err(e) => (None, Some(e)),
    };

    let file = appender.map(|appender| {
        layer()
            .fmt_fields(FileFields(DefaultFields::new()))
            .with_ansi(false)
            .with_writer(appender)
    });

    let result = tracing_subscriber::registry()
        .with(LevelFilter::TRACE)
        .with(layer().with_ansi(use_ansi()))
        .with(file)
        .try_init();

    if let Err(e) = result {
        eprintln!("Could not start logging: {e}");
    }
    if let Some(e) = error {
        tracing::warn!("Could not log to {}: {e}", directory.display());
    }
}
