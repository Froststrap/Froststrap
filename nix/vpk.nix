# SPDX-FileCopyrightText: 2026 Froststrap
#
# SPDX-License-Identifier: MPL-2.0
{
  lib,
  stdenv,
  fetchurl,
  unzip,
  makeWrapper,
}:
{
  dotnix,
  ...
}:
let
  version = "1.3.89";
  hash = null;

  dotnet = dotnix.packages.${stdenv.hostPlatform.system};
  dotnet-runtime = dotnet.combine [ dotnet."10-0".stable.runtime ];
in
if hash == null then
  null
else
  stdenv.mkDerivation {
    pname = "vpk";
    inherit version;

    src = fetchurl {
      url = "https://github.com/Froststrap/velopack/releases/download/v${version}/vpk.${version}.nupkg";
      inherit hash;
    };

    nativeBuildInputs = [
      unzip
      makeWrapper
    ];

    unpackPhase = ''
      runHook preUnpack
      mkdir -p pkg
      unzip -q $src -d pkg
      runHook postUnpack
    '';

    installPhase = ''
      runHook preInstall
      mkdir -p $out/lib/vpk $out/bin
      cp -r pkg/tools pkg/vendor $out/lib/vpk/
      chmod +x $out/lib/vpk/vendor/UpdateMac_* $out/lib/vpk/vendor/UpdateNix_* 2>/dev/null || true
      makeWrapper ${dotnet-runtime}/share/dotnet/dotnet $out/bin/vpk \
        --add-flags $out/lib/vpk/tools/net10.0/any/vpk.dll \
        --set DOTNET_ROOT "${dotnet-runtime}/share/dotnet" \
        --set DOTNET_MULTILEVEL_LOOKUP 0
      runHook postInstall
    '';

    meta = {
      description = "Velopack packaging CLI (Froststrap fork)";
      homepage = "https://github.com/Froststrap/velopack";
      license = lib.licenses.mit;
      mainProgram = "vpk";
    };
  }
