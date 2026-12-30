// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

use crate::{
    arch, path,
    utils::{log, process},
};
use std::{
    env::{self, consts},
    fmt::Display,
    fs, io,
    path::{Path, PathBuf},
};

const VPK_EXE: &str = if cfg!(windows) { "vpk.exe" } else { "vpk" };

/// Packs `pack_dir` into a Velopack release for the current target.
pub fn pack(version: String, pack_dir: &Path, entitlements: Option<&Path>) {
    let output_dir = path::velopack();
    let channel = arch::velopack_channel();
    let legacy_channel = arch::legacy_velopack_channel();
    let main_exe = if consts::OS == "windows" {
        "froststrap.exe"
    } else {
        "froststrap"
    };

    fs::create_dir_all(&output_dir)
        .unwrap_or_else(|e| fatal(format!("failed to create {}: {e}", output_dir.display())));

    #[rustfmt::skip]
    let mut args: Vec<String> = [
        "pack",
        "--packId", "Froststrap",
        "--packTitle", "Froststrap",
        "--outputName", "froststrap",
        "--packAuthors", "Froststrap",
        "--packVersion", &version,
        "--packDir", &pack_dir.display().to_string(),
        "--outputDir", &output_dir.display().to_string(),
        "--mainExe", main_exe,
        "--channel", &channel,
        "--channelAlias", &legacy_channel,
    ]
    .map(String::from)
    .into();
    args.extend(platform_args(pack_dir, entitlements));

    log::info!("Packing with vpk on channel {channel} (also feeding {legacy_channel})");
    let (program, mut vpk_args) = vpk();
    vpk_args.extend(args);
    process(&program, vpk_args).exec_checked("vpk pack");
}

/// Windows: app icon, VC++ runtime prerequisite, and an MSI that installs per-user
/// (machine-wide MSI installs fail with error 2503).
#[cfg(target_os = "windows")]
fn platform_args(pack_dir: &Path, _entitlements: Option<&Path>) -> Vec<String> {
    let root = path::proj_root();
    let icon = root.join("build/win.ico");
    let install_icon = pack_dir.join("AppIcon.ico");

    fs::copy(&icon, &install_icon).unwrap_or_else(|e| {
        fatal(format!(
            "failed to copy {} to {}: {e}",
            icon.display(),
            install_icon.display()
        ))
    });

    vec![
        "--icon".into(),
        icon.display().to_string(),
        "--framework".into(),
        format!("vcredist143-{}", arch::target_arch()),
        "--msi".into(),
        "--msiTopBanner".into(),
        root.join("build/resource/msi-banner.bmp")
            .display()
            .to_string(),
        "--msiDialogBackground".into(),
        root.join("build/resource/msi-dialogbg.bmp")
            .display()
            .to_string(),
        "--instLocation".into(),
        "PerUser".into(),
    ]
}

/// macOS: bundle id, the target arch (selects the single-arch `UpdateMac_<arch>`), and
/// signing + notarization when `SIGN=true`.
#[cfg(target_os = "macos")]
fn platform_args(_pack_dir: &Path, entitlements: Option<&Path>) -> Vec<String> {
    let mut args = vec![
        "--bundleId".into(),
        "xyz.froststrap.desktop".into(),
        "--runtime".into(),
        format!("osx-{}", arch::target_arch()),
    ];

    if env::var("SIGN").is_ok_and(|v| v.eq_ignore_ascii_case("true")) {
        let entitlements =
            entitlements.unwrap_or_else(|| fatal("no entitlements provided for signing"));
        args.extend([
            "--signAppIdentity".into(),
            required_env("DEVELOPER_ID_APP"),
            "--signInstallIdentity".into(),
            required_env("DEVELOPER_ID_INSTALLER"),
            "--signEntitlements".into(),
            entitlements.display().to_string(),
            "--notaryProfile".into(),
            "froststrap-notary".into(),
        ]);
    }

    args
}

/// Linux: the AppImage icon.
#[cfg(target_os = "linux")]
fn platform_args(_pack_dir: &Path, _entitlements: Option<&Path>) -> Vec<String> {
    vec![
        "--icon".into(),
        path::xtask_root().join("icon512.png").display().to_string(),
    ]
}

#[cfg(target_os = "macos")]
fn required_env(key: &str) -> String {
    env::var(key).unwrap_or_else(|_| fatal(format!("missing required environment variable {key}")))
}

/// The vpk to run, as a program plus leading arguments: an installed vpk (nix shell, CI tool path
/// or `~/.dotnet/tools`), or else one built from the Velopack submodule and run through `dotnet`.
fn vpk() -> (String, Vec<String>) {
    if let Some(installed) = installed_vpk() {
        return (installed.display().to_string(), Vec::new());
    }

    log::warn!("vpk is not installed, building it from the Velopack submodule");
    ("dotnet".into(), vec![build_vpk().display().to_string()])
}

/// Builds vpk from the submodule and writes `vpk` launchers into `<output>/vpk/bin`, so it can be
/// put on `PATH` (e.g. in CI, for `vpk download`/`vpk upload`). Returns that directory.
pub fn install_vpk() -> PathBuf {
    let dll = build_vpk();
    let bin = path::output_root().join("vpk/bin");
    fs::create_dir_all(&bin)
        .unwrap_or_else(|e| fatal(format!("failed to create {}: {e}", bin.display())));

    let launcher = bin.join("vpk");
    fs::write(
        &launcher,
        format!("#!/bin/sh\nexec dotnet \"{}\" \"$@\"\n", dll.display()),
    )
    .unwrap_or_else(|e| fatal(format!("failed to write {}: {e}", launcher.display())));
    #[cfg(unix)]
    {
        use std::os::unix::fs::PermissionsExt;
        fs::set_permissions(&launcher, fs::Permissions::from_mode(0o755)).unwrap_or_else(|e| {
            fatal(format!(
                "failed to make {} executable: {e}",
                launcher.display()
            ))
        });
    }
    #[cfg(windows)]
    {
        let cmd = bin.join("vpk.cmd");
        fs::write(&cmd, format!("@dotnet \"{}\" %*\r\n", dll.display()))
            .unwrap_or_else(|e| fatal(format!("failed to write {}: {e}", cmd.display())));
    }

    log::info!("vpk is ready in {}", bin.display());
    bin
}

fn installed_vpk() -> Option<PathBuf> {
    let dotnet_tool = env::home_dir().map(|home| home.join(".dotnet/tools").join(VPK_EXE));
    let on_path = env::var_os("PATH")
        .map(|paths| {
            env::split_paths(&paths)
                .map(|dir| dir.join(VPK_EXE))
                .collect::<Vec<_>>()
        })
        .unwrap_or_default();

    dotnet_tool.into_iter().chain(on_path).find(|p| p.is_file())
}

/// Builds vpk from `backend/velopack` into `<output>/vpk`, laid out like the vpk nupkg
/// (`tools/net11.0/any/vpk.dll` next to `vendor/`) so it finds its helper files.
/// Returns the path to `vpk.dll`.
fn build_vpk() -> PathBuf {
    let src = path::proj_root().join("backend/velopack");
    if !src
        .join("src/vpk/Velopack.Vpk/Velopack.Vpk.csproj")
        .is_file()
    {
        fatal("Velopack submodule is missing");
    }

    let stage = path::output_root().join("vpk");
    let vendor = stage.join("vendor");
    let _ = fs::remove_dir_all(&vendor);
    fs::create_dir_all(&vendor)
        .unwrap_or_else(|e| fatal(format!("failed to create {}: {e}", vendor.display())));

    build_update_binaries(&src, &vendor);
    stage_vendor_files(&src, &vendor);
    publish_vpk(&stage)
}

/// Builds the update binaries for the target arch and stages them under the names vpk expects.
/// On Windows they're staged both unsuffixed (vpk's default when `--runtime` has no arch) and
/// with the arch suffix.
///
/// On macOS and Linux std is rebuilt with the release profile (`-Z build-std`, needs nightly +
/// `rust-src`) and its `optimize_for_size` feature, which takes UpdateMac from ~1.22 MB to
/// ~0.96 MB. Windows keeps the prebuilt std: with build-std + LTO, recent nightlies fail to link
/// `core::os::windows::__fastfail` (referenced by `compiler_builtins` and `std::process::abort`),
/// and the prebuilt std is also what the Windows 7 shims are verified against.
///
/// On Windows the CRT is linked statically. `velopack_wix.dll` runs as an MSI custom action
/// before the VC++ runtime prerequisite is installed, so it can't depend on `VCRUNTIME140.dll`.
fn build_update_binaries(src: &Path, vendor: &Path) {
    let triple = arch::rust_triple();
    let mut args = vec![
        "build",
        "--release",
        "--target",
        triple,
        "-p",
        "velopack_bins",
    ];
    if consts::OS == "windows" {
        args.extend(["-p", "velopack_wix", "--features", "velopack_bins/windows"]);
    } else {
        args.extend([
            "--bin",
            "update",
            "-Z",
            "build-std=std,panic_abort",
            "-Z",
            "build-std-features=optimize_for_size",
        ]);
    }
    let mut cargo = process("cargo", &args).current_dir(src);
    if consts::OS == "windows" {
        cargo = cargo.env("RUSTFLAGS", "-C target-feature=+crt-static");
    }
    cargo
        .stream()
        .exec_checked("cargo build (velopack update binaries)");

    let out = src.join("target").join(triple).join("release");
    let arch = arch::target_arch();
    let stage = |from: &str, to: String| {
        fs::copy(out.join(from), vendor.join(&to))
            .unwrap_or_else(|e| fatal(format!("failed to stage {from} as {to}: {e}")));
    };

    match consts::OS {
        "macos" => stage("update", format!("UpdateMac_{arch}")),
        "linux" => stage("update", format!("UpdateNix_{arch}")),
        _ => {
            for suffix in [String::new(), format!("_{arch}")] {
                for bin in ["update", "setup", "stub"] {
                    stage(&format!("{bin}.exe"), format!("{bin}{suffix}.exe"));
                }
            }
            stage("velopack_wix.dll", "velopack_wix_x86.dll".into());
            stage("velopack_wix.dll", format!("velopack_wix_{arch}.dll"));
        }
    }
}

/// Links (copies on Windows) the rest of the submodule's `vendor/` plus the default app icons.
fn stage_vendor_files(src: &Path, vendor: &Path) {
    let entries = fs::read_dir(src.join("vendor"))
        .unwrap_or_else(|e| {
            fatal(format!(
                "failed to read {}: {e}",
                src.join("vendor").display()
            ))
        })
        .map(|entry| entry.map(|e| e.path()))
        .collect::<io::Result<Vec<_>>>()
        .unwrap_or_else(|e| fatal(format!("failed to read Velopack vendor dir: {e}")));
    let icons = ["DefaultApp.icns", "DefaultApp.png"].map(|name| src.join("artwork").join(name));

    for from in entries.iter().chain(&icons) {
        let to = vendor.join(from.file_name().unwrap());
        link_or_copy(from, &to)
            .unwrap_or_else(|e| fatal(format!("failed to stage {}: {e}", from.display())));
    }
}

/// Publishes vpk into `<stage>/tools/net11.0/any` and returns the path to `vpk.dll`.
///
/// Built with `VelopackEmbedded=false` because vpk's projects need every lib-csharp target
/// framework, and in its own `BaseOutputPath` so it doesn't share restore state with the app
/// build, which uses the embedded net11.0-only lib-csharp.
fn publish_vpk(stage: &Path) -> PathBuf {
    let tools = stage.join("tools/net11.0/any");
    let tools_dir = tools.display().to_string();
    let output_path = format!("-p:BaseOutputPath={}/", stage.join("msbuild").display());

    process(
        "dotnet",
        [
            "publish",
            "backend/velopack/src/vpk/Velopack.Vpk/Velopack.Vpk.csproj",
            "-c",
            "Release",
            "-f",
            "net11.0",
            "-o",
            &tools_dir,
            "-p:VelopackEmbedded=false",
            "-p:NBGV_GitEngine=Disabled",
            "-p:GeneratePackageOnBuild=false",
            &output_path,
        ],
    )
    .stream()
    .exec_checked("dotnet publish (vpk)");

    tools.join("vpk.dll")
}

#[cfg(unix)]
fn link_or_copy(from: &Path, to: &Path) -> io::Result<()> {
    std::os::unix::fs::symlink(from, to)
}

#[cfg(windows)]
fn link_or_copy(from: &Path, to: &Path) -> io::Result<()> {
    if from.is_dir() {
        fs::create_dir_all(to)?;
        for entry in fs::read_dir(from)? {
            let entry = entry?;
            link_or_copy(&entry.path(), &to.join(entry.file_name()))?;
        }
        Ok(())
    } else {
        fs::copy(from, to).map(|_| ())
    }
}

fn fatal(message: impl Display) -> ! {
    log::error!("{message}");
    std::process::exit(1)
}
