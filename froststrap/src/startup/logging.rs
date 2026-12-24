//! Logging sinks to create files and
//! other cool stuff I guess

use tracing::Level;
use tracing_subscriber::FmtSubscriber;

#[derive(Default)]
struct FieldVisitor {
    message: Option<String>,
    title: Option<String>,
    description: Option<String>,
    fields: Vec<(String, String)>,
}

struct LogWriter;

impl std::io::Write for LogWriter {
    fn write(&mut self, buf: &[u8]) -> std::io::Result<usize> {
        let buf_len = buf.len();

        println!("{:?}", buf);
        Ok(buf_len)
    }

    fn flush(&mut self) -> std::io::Result<()> {
        Ok(())
    }
}

// public static string Logs
// {
//     get
//     {
//         if (OperatingSystem.IsMacOS())
//         {
//             return Path.Combine(
//                 Paths.UserProfile,
//                 "Library", "Logs", ProjectInfo.Name
//             );
//         }
//         if (UsesXdgDirectories)
//         {
//             var xdgState = Environment.GetEnvironmentVariable("XDG_STATE_HOME");
//             var baseDir = string.IsNullOrEmpty(xdgState)
//             ? Path.Combine(Paths.UserProfile, ".local", "state")
//             : xdgState;
//             return Path.Combine(baseDir, ProjectInfo.Name);
//         }
//         return Path.Combine(WindowsDataRoot, "Logs");
//     }
// }

pub fn init() {
    let file_appender = tracing_appender::rolling::hourly("/home/invra/log", "prefix.log");
    let (non_blocking, _guard) = tracing_appender::non_blocking(file_appender);

    let subscriber = FmtSubscriber::builder()
        .with_max_level(Level::TRACE)
        .with_writer(non_blocking)
        .finish();

    _ = tracing::subscriber::set_global_default(subscriber);
    tracing::info!("Logger initialized");
}
