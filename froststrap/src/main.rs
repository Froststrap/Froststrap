#![windows_subsystem = "windows"]

mod console;
mod host;
mod startup;

use std::{
    env::consts::{DLL_PREFIX, DLL_SUFFIX},
    ffi::CString,
    io,
    path::{Path, PathBuf},
    process::ExitCode,
};

use host::Host;
use libloading::{Library, Symbol};

#[cfg(target_os = "linux")]
const PRELOADED_LIBRARIES: [&str; 5] = [
    "froststrap_overlay_layer",
    "notify",
    "modgenerator",
    "SkiaSharp",
    "HarfBuzzSharp",
];

fn library_dir() -> io::Result<PathBuf> {
    Ok(std::env::current_exe()?.with_file_name("libs"))
}

fn library_path(dir: &Path, name: &str) -> PathBuf {
    dir.join(format!("{DLL_PREFIX}{name}{DLL_SUFFIX}"))
}

#[cfg(target_os = "linux")]
fn preload_libraries(dir: &Path) {
    use libloading::os::unix::{Library, RTLD_GLOBAL, RTLD_NOW};

    for name in PRELOADED_LIBRARIES {
        let path = library_path(dir, name);
        match unsafe { Library::open(Some(&path), RTLD_NOW | RTLD_GLOBAL) } {
            Ok(library) => _ = library.into_raw(),
            Err(e) => tracing::error!("Could not load `{}`: {e}", path.display()),
        }
    }
}

fn run(host: &Host) -> Result<(), Box<dyn std::error::Error>> {
    let library_dir = library_dir()?;
    #[cfg(target_os = "linux")]
    preload_libraries(&library_dir);

    unsafe {
        let lib = Library::new(library_path(&library_dir, "froststrap"))?;

        let func: Symbol<
            unsafe extern "C" fn(i32, *const *const u8, *const Host) -> i32
        > = lib.get(b"cslfroststrap_main")?;

        let args: Vec<CString> = std::env::args()
            .map(|arg| CString::new(arg).expect("Argument contains null byte"))
            .collect();

        let argv: Vec<*const u8> = args
            .iter()
            .map(|arg| arg.as_ptr() as _)
            .collect();

        let result = func(args.len() as i32, argv.as_ptr(), host);

        println!("Froststrap exited with code: {result}");
    }

    Ok(())
}

pub fn main() -> ExitCode {
    console::allocate_if_requested();
    let host = Host::new(startup::init().as_deref());
    println!("yooo w froststrap update");

    match run(&host) {
        Ok(()) => ExitCode::SUCCESS,
        Err(e) => {
            tracing::error!("Could not start: {e}");
            ExitCode::FAILURE
        }
    }
}
