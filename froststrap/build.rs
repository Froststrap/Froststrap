// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

use std::{
    env, fs, io,
    path::{Path, PathBuf},
    process::Command,
};

const REQUIRED_SUBMODULE_FILES: [&str; 4] = [
    "FluentAvalonia/FluentAvalonia.csproj",
    "backend/modgenerator/Cargo.toml",
    "backend/velopack/libs/csharp/Velopack.csproj",
    "backend/virtualdisplay/Cargo.toml",
];
const IGNORED_DIRS: [&str; 5] = [".git", ".vs", "bin", "obj", "target"];
const NATIVE_EXTENSIONS: [&str; 3] = ["so", "dylib", "dll"];
const CARGO_ENV: [&str; 13] = [
    "CARGO",
    "CARGO_BUILD_TARGET",
    "CARGO_ENCODED_RUSTFLAGS",
    "CARGO_MAKEFLAGS",
    "CARGO_TARGET_DIR",
    "DEBUG",
    "HOST",
    "NUM_JOBS",
    "OPT_LEVEL",
    "OUT_DIR",
    "PROFILE",
    "RUSTC",
    "TARGET",
];
const CARGO_ENV_PREFIXES: [&str; 5] = [
    "CARGO_CFG_",
    "CARGO_FEATURE_",
    "CARGO_MANIFEST_",
    "CARGO_PKG_",
    "DEP_",
];

fn var(name: &str) -> String {
    env::var(name).unwrap_or_else(|_| panic!("{name} is not set"))
}

fn dotnet_rid() -> String {
    let os = match var("CARGO_CFG_TARGET_OS").as_str() {
        "linux" => "linux",
        "macos" => "osx",
        "windows" => "win",
        other => panic!("The .NET library cannot be built for {other}"),
    };
    let arch = match var("CARGO_CFG_TARGET_ARCH").as_str() {
        "x86_64" => "x64",
        "aarch64" => "arm64",
        other => panic!("The .NET library cannot be built for {other}"),
    };
    format!("{os}-{arch}")
}

fn profile_dir(out_dir: &Path) -> PathBuf {
    out_dir
        .ancestors()
        .find(|dir| dir.file_name().is_some_and(|name| name == "build"))
        .and_then(Path::parent)
        .expect("OUT_DIR is not inside a cargo build directory")
        .to_path_buf()
}

fn publish(dotnet_dir: &Path, output: &Path) {
    let configuration = match var("PROFILE").as_str() {
        "release" => "Release",
        _ => "Debug",
    };

    let mut command = Command::new("dotnet");
    command
        .arg("publish")
        .arg(dotnet_dir.join("Froststrap/Froststrap.csproj"))
        .args(["-c", configuration, "-r", &dotnet_rid(), "-o"])
        .arg(output)
        .arg(format!("-p:RustTargetTriple={}", var("TARGET")))
        .args(["--disable-build-servers", "-nologo"])
        .current_dir(dotnet_dir);

    for (name, _) in env::vars_os() {
        let text = name.to_string_lossy();
        if CARGO_ENV.contains(&text.as_ref())
            || CARGO_ENV_PREFIXES.iter().any(|prefix| text.starts_with(prefix))
        {
            command.env_remove(&name);
        }
    }

    let status = command
        .status()
        .unwrap_or_else(|e| panic!("Could not run `dotnet`, is the .NET SDK installed? {e}"));
    assert!(status.success(), "`dotnet publish` failed: {status}");
}

fn copy_native_libraries(from: &Path, to: &Path) -> io::Result<()> {
    for entry in fs::read_dir(from)? {
        let source = entry?.path();
        let is_native = source
            .extension()
            .and_then(|extension| extension.to_str())
            .is_some_and(|extension| NATIVE_EXTENSIONS.contains(&extension));

        if !is_native || !source.is_file() {
            continue;
        }

        let destination = to.join(source.file_name().unwrap());
        if destination.exists() {
            fs::remove_file(&destination)?;
        }
        fs::copy(&source, &destination)?;
    }
    Ok(())
}

fn collect_watched(dir: &Path, watched: &mut Vec<PathBuf>) -> io::Result<bool> {
    let mut clean = true;
    let mut found = Vec::new();

    for entry in fs::read_dir(dir)? {
        let entry = entry?;
        let path = entry.path();

        if !entry.file_type()?.is_dir() {
            found.push(path);
        } else if IGNORED_DIRS.iter().any(|name| entry.file_name() == *name)
            || path.ends_with("velopack/build")
        {
            clean = false;
        } else {
            clean &= collect_watched(&path, &mut found)?;
        }
    }

    if clean {
        watched.push(dir.to_path_buf());
    } else {
        watched.append(&mut found);
    }
    Ok(clean)
}

fn main() {
    let dotnet_dir = Path::new(&var("CARGO_MANIFEST_DIR"))
        .parent()
        .unwrap()
        .join("dotnet");

    for file in REQUIRED_SUBMODULE_FILES {
        assert!(
            dotnet_dir.join(file).exists(),
            "dotnet/{file} is missing, run `git submodule sync && git submodule update --init`"
        );
    }

    let out_dir = PathBuf::from(var("OUT_DIR"));
    let output = out_dir.join("dotnet");
    if output.exists() {
        fs::remove_dir_all(&output).expect("Could not clear the previous publish output");
    }
    publish(&dotnet_dir, &output);

    let libs = profile_dir(&out_dir).join("libs");
    fs::create_dir_all(&libs).expect("Could not create the libs directory");

    let mut sources = vec![output.clone()];
    if output.join("libs").is_dir() {
        sources.push(output.join("libs"));
    }
    if var("CARGO_CFG_TARGET_OS") == "macos" {
        sources.push(dotnet_dir.join(format!("backend/target/{}/release", var("TARGET"))));
    }
    for source in sources {
        copy_native_libraries(&source, &libs)
            .unwrap_or_else(|e| panic!("Could not copy libraries from {}: {e}", source.display()));
    }

    println!("cargo::rerun-if-changed=build.rs");
    let mut watched = Vec::new();
    collect_watched(&dotnet_dir, &mut watched).expect("Could not scan the .NET sources");
    for path in watched {
        println!("cargo::rerun-if-changed={}", path.display());
    }
}
