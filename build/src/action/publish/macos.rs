// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

//! os specific stuff for publish

use crate::{
    arch,
    bundle::macos::AppBuilder,
    path,
    utils::{log, process},
};
use pissing::prelude::*;
use std::{fs, path::PathBuf};

fn find_dylib(file_name: &str) -> PathBuf {
    let profile = "release";
    let triple = arch::rust_triple();
    let p = path::proj_root()
        .join("backend/target")
        .join(triple)
        .join(profile)
        .join(file_name);

    if !p.is_file() {
        log::error!(
            "{} not found - did `cargo build` run for the {} profile on {}?",
            p.display(),
            profile,
            triple
        );
        std::process::exit(1);
    }
    p
}

fn cf_bundle_version(version: &str) -> String {
    version
        .split(|c: char| !c.is_ascii_digit())
        .filter(|part| !part.is_empty())
        .take(4)
        .collect::<Vec<_>>()
        .join(".")
}

fn info_plist(version: &str) -> PListFile {
    PListFile::new("1.0").content(dict![
        string("CFBundleDevelopmentRegion", "en"),
        string("CFBundleExecutable", "froststrap"),
        string("CFBundleIdentifier", "xyz.froststrap.desktop"),
        string("CFBundleName", "Froststrap"),
        string("CFBundleDisplayName", "Froststrap"),
        string("CFBundlePackageType", "APPL"),
        string("CFBundleInfoDictionaryVersion", "6.0"),
        string("CFBundleIconFile", "AppIcon"),
        string("CFBundleIconName", "AppIcon"),
        string("CFBundleShortVersionString", version),
        string("CFBundleVersion", cf_bundle_version(version)),
        string("LSMinimumSystemVersion", "12.0"),
        string("LSApplicationCategoryType", "public.app-category.utilities"),
        entry("CFBundleSupportedPlatforms", array!["MacOSX"]),
        array(
            "CFBundleURLTypes",
            [dict![
                string("CFBundleURLName", "xyz.froststrap.roblox"),
                string("CFBundleTypeRole", "Viewer"),
                entry(
                    "CFBundleURLSchemes",
                    array![
                        "roblox",
                        "roblox-player",
                        "roblox-studio",
                        "roblox-studio-auth",
                    ]
                ),
            ]]
        ),
        array(
            "UTExportedTypeDeclarations",
            [
                dict![
                    string("UTTypeIdentifier", "xyz.froststrap.roblox.place"),
                    string("UTTypeDescription", "Roblox Place"),
                    entry("UTTypeConformsTo", array!["public.data"]),
                    dict(
                        "UTTypeTagSpecification",
                        [entry("public.filename-extension", array!["rbxl", "rbxlx"]),]
                    ),
                ],
                dict![
                    string("UTTypeIdentifier", "xyz.froststrap.roblox.model"),
                    string("UTTypeDescription", "Roblox Model"),
                    entry("UTTypeConformsTo", array!["public.data"]),
                    dict(
                        "UTTypeTagSpecification",
                        [entry("public.filename-extension", array!["rbxm", "rbxmx"]),]
                    ),
                ],
            ]
        ),
        array(
            "CFBundleDocumentTypes",
            [
                dict![
                    string("CFBundleTypeName", "Roblox Place"),
                    string("CFBundleTypeRole", "Viewer"),
                    entry("LSItemContentTypes", array!["xyz.froststrap.roblox.place"]),
                ],
                dict![
                    string("CFBundleTypeName", "Roblox Model"),
                    string("CFBundleTypeRole", "Viewer"),
                    entry("LSItemContentTypes", array!["xyz.froststrap.roblox.model"]),
                ],
            ]
        ),
    ])
}

fn entitlements() -> PListFile {
    PListFile::new("1.0").content(dict![
        bool("com.apple.security.files.user-selected.read-write", true),
        bool("com.apple.security.files.downloads.read-write", false),
        bool("com.apple.security.network.client", true),
    ])
}

fn thin_bin(path: PathBuf) -> PathBuf {
    let arch = arch::apple_arch();
    let path = path.to_str().unwrap();

    log::info!("Thinning binary {} to only {} via lipo", path, arch);

    let args = ["-thin", arch, path, "-output", path];

    _ = process("lipo", args).exec();
    path.into()
}

fn strip_bin(path: PathBuf) -> PathBuf {
    let p = path.to_str().unwrap();

    log::info!("Stripping local symbols from {}", p);
    process("strip", ["-x", p]).exec_checked("strip");
    process("codesign", ["--force", "--sign", "-", p]).exec_checked("codesign");
    path
}

fn published_dylibs(publish_dir: &std::path::Path, exclude: &[&str]) -> Vec<PathBuf> {
    let Ok(entries) = fs::read_dir(publish_dir) else {
        return Vec::new();
    };

    let mut dylibs: Vec<PathBuf> = entries
        .filter_map(|entry| entry.ok().map(|entry| entry.path()))
        .filter(|path| path.is_file() && path.extension().is_some_and(|ext| ext == "dylib"))
        .filter(|path| {
            path.file_name()
                .and_then(|name| name.to_str())
                .is_none_or(|name| !exclude.contains(&name))
        })
        .collect();

    dylibs.sort();
    dylibs
}

pub fn main() -> (PathBuf, PathBuf) {
    let version = super::version();

    let publish_dir = path::dotnet_publish_artifacts();
    let dist = path::dist();
    fs::create_dir_all(&dist).unwrap();

    let main_executable = publish_dir.join("froststrap");
    let icon_path = path::xtask_root().join("macicon512.png");

    let entitlements_path = path::bundling_artifacts().join("Froststrap.entitlements");
    fs::create_dir_all(path::bundling_artifacts()).expect("Failed to create bundling directory");
    entitlements()
        .write(&entitlements_path)
        .expect("Failed to write Froststrap.entitlements");

    let mut builder = AppBuilder::new("Froststrap")
        .info_plist(info_plist(&version))
        .app_icon(icon_path)
        .binary(&main_executable);

    const BACKEND_DYLIBS: [&str; 4] = [
        "libvirtualdisplay.dylib",
        "libmobileappreg.dylib",
        "libnotify.dylib",
        "libmodgenerator.dylib",
    ];

    const REQUIRED_PUBLISHED_DYLIBS: [&str; 4] = [
        "libAvaloniaNative.dylib",
        "libSkiaSharp.dylib",
        "libHarfBuzzSharp.dylib",
        "libe_sqlite3.dylib",
    ];

    for lib in BACKEND_DYLIBS {
        let dylib = find_dylib(lib);
        builder = builder.framework(dylib);
    }

    let published = published_dylibs(&publish_dir, &BACKEND_DYLIBS);

    for required in REQUIRED_PUBLISHED_DYLIBS {
        if !published
            .iter()
            .any(|p| p.file_name().is_some_and(|n| n == required))
        {
            log::error!(
                "{} not found in {}",
                required,
                publish_dir.display()
            );
            std::process::exit(1);
        }
    }

    for lib in published {
        let dylib = strip_bin(thin_bin(lib));
        builder = builder.framework(dylib);
    }

    (builder.build(&dist), entitlements_path)
}
