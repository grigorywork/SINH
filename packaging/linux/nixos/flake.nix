{
  description = "SITHI desktop for NixOS x86_64";
  inputs.nixpkgs.url = "tarball+https://releases.nixos.org/nixos/26.11/nixos-26.11.3765.6aa7b2cef3e5/nixexprs.tar.xz";
  outputs = { self, nixpkgs }:
    let
      system = "x86_64-linux";
      pkgs = nixpkgs.legacyPackages.${system};
    in {
      packages.${system}.default = import ./default.nix { inherit pkgs; };
    };
}
