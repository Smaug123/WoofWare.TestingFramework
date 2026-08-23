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
      dotnet-sdk = pkgs.dotnetCorePackages.sdk_10_0;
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
          # nixpkgs' dotnetCheckHook still speaks VSTest: it names the test project
          # positionally and passes `--logger console;verbosity=normal`. The
          # Microsoft.Testing.Platform `dotnet test` that global.json selects rejects both,
          # so run it here instead.
          #
          # `--runtime` has to repeat what dotnetBuildHook built with: that hook passes the
          # RID for every non-solution project, so the test binary is under
          # bin/Release/net10.0/<rid>/, and a `--no-build` run without the RID looks in the
          # RID-less directory and finds nothing to test.
          checkPhase = ''
            runHook preCheck

            dotnet test \
              --project ./WoofWare.TestingFramework.Test/WoofWare.TestingFramework.Test.fsproj \
              --configuration "$dotnetBuildType" \
              --runtime ${pkgs.dotnetCorePackages.systemToDotnetRid system} \
              --no-build \
              --no-ansi \
              --no-progress

            runHook postCheck
          '';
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
