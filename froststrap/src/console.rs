//! Console windows, which only need handling on Windows as the
//! executable is built without one

#[cfg(windows)]
mod windows {
    const ATTACH_PARENT_PROCESS: u32 = u32::MAX;

    #[link(name = "kernel32")]
    unsafe extern "system" {
        fn AllocConsole() -> i32;
        fn AttachConsole(process_id: u32) -> i32;
    }

    pub fn allocate() {
        _ = unsafe { AllocConsole() };
    }

    pub fn attach_to_parent() {
        _ = unsafe { AttachConsole(ATTACH_PARENT_PROCESS) };
    }
}

pub fn allocate_if_requested() {
    #[cfg(windows)]
    if std::env::args_os()
        .skip(1)
        .any(|arg| arg == "--console" || arg == "-c")
    {
        windows::allocate();
    }
}

pub extern "C" fn attach_to_parent() {
    #[cfg(windows)]
    windows::attach_to_parent();
}
