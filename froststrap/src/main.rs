mod startup;
mod logging;

use std::ffi::CString;
use libloading::os::unix::{Library, Symbol, RTLD_NOW, RTLD_GLOBAL};
use std::sync::OnceLock;
use tracing::error;

static FRAMEWORKS_LOADED: OnceLock<()> = OnceLock::new();

fn load_runtime() {
    FRAMEWORKS_LOADED.get_or_init(|| unsafe {
        match Library::open(
            Some("/home/invra/proj/99-multi/froststrap/Froststrap/dotnet/Froststrap/bin/Release/net11.0/linux-x64/libfroststrap_overlay_layer.so"),
            RTLD_NOW | RTLD_GLOBAL,
        ) {
            Ok(l) => _ = l.into_raw(),
            Err(e) => error!("Could not load `UserNotifications.framework`: {e}"),
        }
        match Library::open(
            Some("/home/invra/proj/99-multi/froststrap/Froststrap/dotnet/Froststrap/bin/Release/net11.0/linux-x64/libnotify.so"),
            RTLD_NOW | RTLD_GLOBAL,
        ) {
            Ok(l) => _ = l.into_raw(),
            Err(e) => error!("Could not load `UserNotifications.framework`: {e}"),
        }
        match Library::open(
            Some("/home/invra/proj/99-multi/froststrap/Froststrap/dotnet/Froststrap/bin/Release/net11.0/linux-x64/libmodgenerator.so"),
            RTLD_NOW | RTLD_GLOBAL,
        ) {
            Ok(l) => _ = l.into_raw(),
            Err(e) => error!("Could not load `UserNotifications.framework`: {e}"),
        }
        match Library::open(
            Some("/home/invra/proj/99-multi/froststrap/Froststrap/dotnet/Froststrap/bin/Release/net11.0/linux-x64/publish/libs/libSkiaSharp.so"),
            RTLD_NOW | RTLD_GLOBAL,
        ) {
            Ok(l) => _ = l.into_raw(),
            Err(e) => error!("Could not load `UserNotifications.framework`: {e}"),
        }
        match Library::open(
            Some("/home/invra/proj/99-multi/froststrap/Froststrap/dotnet/Froststrap/bin/Release/net11.0/linux-x64/publish/libs/libHarfBuzzSharp.so"),
            RTLD_NOW | RTLD_GLOBAL,
        ) {
            Ok(l) => _ = l.into_raw(),
            Err(e) => error!("Could not load `UserNotifications.framework`: {e}"),
        }
    });
}

pub fn main() -> Result<(), Box<dyn std::error::Error>> {
    startup::init();
    println!("yooo w froststrap update");
    load_runtime();

    unsafe {
        let lib = Library::new(
            "/home/invra/proj/99-multi/froststrap/Froststrap/dotnet/Froststrap/bin/Release/net11.0/linux-x64/native/libfroststrap.so"
        )?;

        let func: Symbol<
            unsafe extern "C" fn(i32, *const *const u8) -> i32
        > = lib.get(b"cslfroststrap_main")?;

        let args: Vec<CString> = std::env::args()
            .map(|arg| CString::new(arg).expect("Argument contains null byte"))
            .collect();

        let argv: Vec<*const u8> = args
            .iter()
            .map(|arg| arg.as_ptr() as _)
            .collect();

        let result = func(args.len() as i32, argv.as_ptr());

        println!("Froststrap exited with code: {result}");
    }

    Ok(())
}
