{
  flake-utils,
  nixpkgs,
  nixpkgs-unstable, 
  ...
}@inputs:
flake-utils.lib.eachDefaultSystem (
  system:
  let
    pkgs = import nixpkgs {
      inherit system;
    };

    pkgs-unstable = import nixpkgs-unstable {
      inherit system;
    };
  in
  {
    devShells =
      let
        inherit (pkgs.callPackage ./devshell-tools.nix { })
          mkComposedShell
          ;

        dotnetFrag =
          (pkgs.callPackage ./dotnetDevShell.nix {
            fontconfig = pkgs-unstable.fontconfig;
          })
            inputs;
        extraFrag = (pkgs.callPackage ./extra.nix { }) inputs;
        lintFrag = pkgs.callPackage ./lint.nix { };
        lspFrag = (pkgs.callPackage ./lsp.nix { }) inputs;
        rustFrag = (pkgs.callPackage ./rustDevShell.nix { }) inputs;
      in
      mkComposedShell [ rustFrag ] { }
      // mkComposedShell [ dotnetFrag ] { }
      // mkComposedShell [ extraFrag ] { }
      // mkComposedShell [ lintFrag ] { }
      // mkComposedShell [ dotnetFrag rustFrag lspFrag ] { nameOverride = "lsp"; }
      // mkComposedShell [ dotnetFrag rustFrag ] { nameOverride = "minimal"; }
      // mkComposedShell [ dotnetFrag rustFrag lspFrag extraFrag lintFrag ] { nameOverride = "default"; };

    packages =
      let
        fontconfig = pkgs-unstable.fontconfig;
      in
      rec {
        froststrap =
          (pkgs.callPackage ./package.nix {
            inherit fontconfig;
          })
            inputs;
        froststrap-bin = pkgs.callPackage ./binary.nix {
          inherit fontconfig;
        };
        default = froststrap;
      };

    formatter = pkgs.nixfmt-tree;
  }
)
// {
  overlays.default = final: prev: {
    froststrap = (final.callPackage ./package.nix { }) inputs;
    mkFroststrap = args: final.callPackage ./binary.nix args;
  };
}
