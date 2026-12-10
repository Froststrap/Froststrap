# SPDX-FileCopyrightText: 2026 Froststrap
#
# SPDX-License-Identifier: MPL-2.0
{
  lib,
  nfpm,
  zstd,
  stdenv,
  squashfsTools,
  callPackage,
}:
{
  ...
}@inputs:
let
  inherit (callPackage ./devshell-tools.nix { }) mkFragment;
  vpk = (callPackage ./vpk.nix { }) inputs;
in
mkFragment {
  name = "extra";
  buildInputs = [
    zstd
  ]
  ++ lib.optional (vpk != null) vpk
  ++ lib.optionals stdenv.hostPlatform.isLinux [
    nfpm
    squashfsTools
  ];
}
