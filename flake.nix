{
  description = "A testing framework for .NET.";

  inputs = {
    flake-utils.url = "github:numtide/flake-utils";
    nixpkgs.url = "github:NixOS/nixpkgs/nixpkgs-unstable";
  };

  outputs = {
    nixpkgs,
    flake-utils,
    ...
  }:
    flake-utils.lib.eachDefaultSystem (system: let
      pkgs = import nixpkgs {inherit system;};
      pname = "WoofWare.TestingFramework";
      dotnet-sdk = pkgs.dotnetCorePackages.combinePackages [
        pkgs.dotnetCorePackages.sdk_11_0
        pkgs.dotnetCorePackages.sdk_10_0
      ];
      dotnet-runtime = pkgs.dotnetCorePackages.runtime_10_0;
      version = "0.1";
      dotnetTool = dllOverride: toolName: toolVersion: hash:
        pkgs.stdenvNoCC.mkDerivation rec {
          name = toolName;
          version = toolVersion;
          nativeBuildInputs = [pkgs.makeWrapper];
          src = pkgs.fetchNuGet {
            pname = name;
            version = version;
            hash = hash;
            installPhase = ''mkdir -p $out/bin && cp -r tools/net*/any/* $out/bin'';
          };
          installPhase = let
            dll =
              if isNull dllOverride
              then name
              else dllOverride;
          in ''
            runHook preInstall
            mkdir -p "$out/lib"
            cp -r ./bin/* "$out/lib"
            makeWrapper "${dotnet-sdk}/bin/dotnet" "$out/bin/${name}" --set DOTNET_HOST_PATH "${dotnet-sdk}/bin/dotnet" --add-flags "$out/lib/${dll}.dll"
            runHook postInstall
          '';
        };
    in {
      packages = let
        deps = builtins.fromJSON (builtins.readFile ./nix/deps.json);
        tools = (builtins.fromJSON (builtins.readFile ./.config/dotnet-tools.json)).tools;
        depHash = name: (builtins.head (builtins.filter (elem: elem.pname == name) deps)).hash;
      in {
        fantomas = dotnetTool null "fantomas" tools.fantomas.version (depHash "fantomas");
        default = pkgs.buildDotnetModule {
          inherit pname version dotnet-sdk dotnet-runtime;
          name = pname;
          src = ./.;
          projectFile = "./WoofWare.TestingFramework/WoofWare.TestingFramework.fsproj";
          testProjectFile = "./WoofWare.TestingFramework.Test/WoofWare.TestingFramework.Test.fsproj";
          nugetDeps = ./nix/deps.json; # `nix build .#default.fetch-deps && ./result nix/deps.json`
          doCheck = true;
        };
      };
      devShell = pkgs.mkShell {
        buildInputs = [dotnet-sdk];
        DOTNET_CLI_TELEMETRY_OPTOUT = "1";
        packages = [
          pkgs.alejandra
          pkgs.xmlstarlet
        ];
      };
    });
}
