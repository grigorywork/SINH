# The test tools do not enter the application closure.
{ folder }:
let
  flake = builtins.getFlake ("path:" + folder);
  pkgs = flake.inputs.nixpkgs.legacyPackages.x86_64-linux;
  package = flake.packages.x86_64-linux.default;
  inherit (pkgs) lib;
in
pkgs.writeShellScriptBin "test-shell" ''
  set -eu
  export PATH="${lib.makeBinPath [ package pkgs.xvfb-run pkgs.xdotool pkgs.dbus pkgs.glib pkgs.patchelf pkgs.which pkgs.coreutils pkgs.gnugrep ]}:$PATH"
  export FONTCONFIG_FILE="${pkgs.makeFontsConf { fontDirectories = [ pkgs.dejavu_fonts ]; }}"
  export CHECK_LIBS="${lib.makeLibraryPath package.runtimeLibs}"
  export DBUS_CONFIG="${pkgs.dbus}/share/dbus-1/session.conf"
  export CHECK_LOADER="${pkgs.stdenv.cc.bintools.dynamicLinker}"
  exec "$@"
''
