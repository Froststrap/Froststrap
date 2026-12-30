//! Logging to the console and to a file

use std::{
    env, fmt,
    fs::{self, File, OpenOptions},
    io::{self, IsTerminal, Write, stdout},
    path::{Path, PathBuf},
    sync::{Arc, LazyLock},
    time::SystemTime,
};

use froststrap_core::paths;
use time::{OffsetDateTime, macros::format_description};
use tracing::level_filters::LevelFilter;
use tracing_subscriber::{
    field::RecordFields,
    fmt::{
        FormatFields,
        format::{DefaultFields, Writer},
        layer,
    },
    layer::SubscriberExt,
    util::SubscriberInitExt,
};

const MAX_LOG_FILES: usize = 30;
const LATEST_LOG: &str = "latest.log";

struct FileFields(DefaultFields);

impl<'writer> FormatFields<'writer> for FileFields {
    fn format_fields<R: RecordFields>(&self, writer: Writer<'writer>, fields: R) -> fmt::Result {
        self.0.format_fields(writer, fields)
    }
}

static HOME_VARIANTS: LazyLock<Vec<String>> = LazyLock::new(|| {
    let home = paths::user_profile();
    if home.parent().is_none() {
        return Vec::new();
    }

    let home = home.to_string_lossy();
    let home = home.trim_end_matches(['/', '\\']);
    let mut variants = vec![home.to_string()];
    if cfg!(target_os = "windows") {
        variants.push(home.replace('\\', "/"));
        variants.push(home.replace('\\', "\\\\"));
    }
    variants
});

fn hide_home(text: &str, homes: &[String]) -> String {
    let mut text = text.to_string();
    for home in homes {
        let mut result = String::with_capacity(text.len());
        let mut rest = text.as_str();
        while let Some(index) = rest.find(home.as_str()) {
            let (before, after) = (&rest[..index], &rest[index + home.len()..]);
            let is_whole = !after.starts_with(|c: char| c.is_alphanumeric() || "_-.".contains(c));
            result.push_str(before);
            result.push_str(if is_whole { "~" } else { home });
            rest = after;
        }
        result.push_str(rest);
        text = result;
    }
    text
}

struct HideHome<W>(W);

impl<W: Write> Write for HideHome<W> {
    fn write(&mut self, buf: &[u8]) -> io::Result<usize> {
        let text = hide_home(&String::from_utf8_lossy(buf), &HOME_VARIANTS);
        self.0.write_all(text.as_bytes())?;
        Ok(buf.len())
    }

    fn flush(&mut self) -> io::Result<()> {
        self.0.flush()
    }
}

fn use_ansi() -> bool {
    if !stdout().is_terminal() || env::var_os("NO_COLOR").is_some_and(|value| !value.is_empty()) {
        return false;
    }

    #[cfg(windows)]
    return nu_ansi_term::enable_ansi_support().is_ok();
    #[cfg(not(windows))]
    true
}

fn create_log_file(directory: &Path) -> io::Result<(File, PathBuf)> {
    fs::create_dir_all(directory)?;

    let format = format_description!("[year]-[month]-[day]_[hour]-[minute]-[second]");
    let name = OffsetDateTime::now_utc()
        .format(format)
        .map_err(io::Error::other)?;

    for index in 0.. {
        let path = match index {
            0 => directory.join(format!("{name}.log")),
            _ => directory.join(format!("{name}_{index}.log")),
        };
        match OpenOptions::new().append(true).create_new(true).open(&path) {
            Ok(file) => return Ok((file, path)),
            Err(e) if e.kind() == io::ErrorKind::AlreadyExists => {}
            Err(e) => return Err(e),
        }
    }
    unreachable!()
}

fn link_latest(path: &Path) -> io::Result<()> {
    let latest = path.with_file_name(LATEST_LOG);
    match fs::remove_file(&latest) {
        Err(e) if e.kind() != io::ErrorKind::NotFound => return Err(e),
        _ => {}
    }
    fs::hard_link(path, latest)
}

fn delete_old_logs(directory: &Path) -> io::Result<()> {
    let mut logs: Vec<(SystemTime, PathBuf)> = fs::read_dir(directory)?
        .flatten()
        .filter(|entry| {
            let name = entry.file_name();
            let name = name.to_string_lossy();
            name.starts_with(|c: char| c.is_ascii_digit()) && name.ends_with(".log")
        })
        .filter_map(|entry| Some((entry.metadata().ok()?.modified().ok()?, entry.path())))
        .collect();

    logs.sort_unstable_by(|a, b| b.cmp(a));
    for (_, path) in logs.into_iter().skip(MAX_LOG_FILES) {
        fs::remove_file(path)?;
    }
    Ok(())
}

pub fn init() -> Option<PathBuf> {
    let directory = paths::logs();
    let (log, error) = match create_log_file(&directory) {
        Ok(log) => (Some(log), None),
        Err(e) => (None, Some(e)),
    };
    let (file, path) = log.unzip();

    let file = file.map(|file| {
        let file = Arc::new(file);
        layer()
            .fmt_fields(FileFields(DefaultFields::new()))
            .with_ansi(false)
            .with_writer(move || HideHome(file.clone()))
    });

    let result = tracing_subscriber::registry()
        .with(LevelFilter::DEBUG)
        .with(
            layer()
                .with_ansi(use_ansi())
                .with_writer(|| HideHome(stdout())),
        )
        .with(file)
        .try_init();

    if let Err(e) = result {
        eprintln!("Could not start logging: {e}");
    }
    if let Some(e) = error {
        tracing::warn!("Could not log to {}: {e}", directory.display());
    }
    if let Some(path) = &path {
        if let Err(e) = link_latest(path) {
            tracing::warn!("Could not update {LATEST_LOG}: {e}");
        }
        if let Err(e) = delete_old_logs(&directory) {
            tracing::warn!("Could not delete old logs: {e}");
        }
    }

    path
}

#[cfg(test)]
mod tests {
    use super::hide_home;

    #[test]
    fn hides_only_the_whole_home_directory() {
        let homes = ["/home/me".to_string()];
        assert_eq!(hide_home("open /home/me/a, /home/me", &homes), "open ~/a, ~");
        assert_eq!(hide_home("/home/me2 /home/me-x", &homes), "/home/me2 /home/me-x");
        assert_eq!(hide_home("nothing", &homes), "nothing");
    }
}
