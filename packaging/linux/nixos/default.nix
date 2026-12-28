{ pkgs ? import <nixpkgs> { }
, archive ? ./SITHI-linux-x64.tar.gz
, desktop ? ./sithi.desktop
}:

let
  inherit (pkgs) lib;
  # Avalonia and .NET load these at runtime. ELF dependency scanning alone misses them.
  libs = with pkgs; [
    stdenv.cc.cc.lib zlib icu openssl fontconfig freetype libglvnd
    libx11 libxext libxrender libxrandr libxi libxcursor libxfixes
    libxinerama libice libsm libxkbcommon systemdLibs
  ];
in
pkgs.stdenvNoCC.mkDerivation {
  pname = "sithi";
  version = "0.7.0-preview.5";
  src = archive;
  sourceRoot = "SITHI";
  nativeBuildInputs = [ pkgs.patchelf pkgs.makeWrapper pkgs.desktop-file-utils ];
  dontConfigure = true;
  dontBuild = true;
  dontStrip = true;
  dontPatchELF = true;
  installPhase = ''
    runHook preInstall
    mkdir -p "$out/lib/sithi" "$out/bin"
    cp -a ./. "$out/lib/sithi/"
    app="$out/lib/sithi/SITHI"
    chmod +x "$app"
    patchelf --set-interpreter "${pkgs.stdenv.cc.bintools.dynamicLinker}" "$app"
    makeWrapper "$app" "$out/bin/sithi" \
      --prefix LD_LIBRARY_PATH : "${lib.makeLibraryPath libs}" \
      --prefix PATH : "${lib.makeBinPath [ pkgs.dbus pkgs.glib ]}" \
      --set SITHI_NIX_LAUNCHER "$out/bin/sithi"
    install -Dm644 ${desktop} "$out/share/applications/sithi.desktop"
    desktop-file-validate "$out/share/applications/sithi.desktop"
    install -Dm644 sithi.png "$out/share/icons/hicolor/256x256/apps/sithi.png"
    runHook postInstall
  '';
  passthru.runtimeLibs = libs;
  meta = {
    description = "SITHI folder synchronization";
    homepage = "https://github.com/grigorywork/SINH";
    mainProgram = "sithi";
    platforms = [ "x86_64-linux" ];
    sourceProvenance = [ lib.sourceTypes.binaryNativeCode ];
  };
}
