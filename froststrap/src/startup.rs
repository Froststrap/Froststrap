mod logging;

use std::path::PathBuf;

use tracing::info;

pub fn init() -> Option<PathBuf> {
    let log_file = logging::init();
    info!("Starting Froststrap");
    log_file
}
