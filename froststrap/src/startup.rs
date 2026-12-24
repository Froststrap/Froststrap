mod logging;

use tracing::{info, Level};
use tracing_subscriber::FmtSubscriber;

pub fn init() {
    logging::init();
    info!("Starting Froststrap");
}
