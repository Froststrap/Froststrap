use tracing::{info, Level};
use tracing_subscriber::FmtSubscriber;

pub fn init() {
    let subscriber = FmtSubscriber::builder()
        .with_max_level(Level::TRACE)
        .finish();

    _ = tracing::subscriber::set_global_default(subscriber);
    info!("Starting Froststrap");
}
