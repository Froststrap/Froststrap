mod logging;

use tracing::info;

pub fn init() {
    logging::init();
    info!("Starting Froststrap");
}
