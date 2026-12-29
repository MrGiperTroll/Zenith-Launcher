@./AGENTS.md

## Windows release signing

Use [Code signing policy](docs/CODE_SIGNING.md). Version 1.8.0 may ship before enrollment with an explicit unsigned warning and SHA256SUMS.txt. Once signing is enabled, build public Windows releases only through .github/workflows/signed-windows.yml from reviewed main. Require green Release tests, signed launcher before packaging, signed installer after Inno Setup, trusted publisher and timestamp validation, then final SHA256SUMS.txt. Publish only verified-windows-release with explicit authorization. Never distribute local builds, unsigned intermediates or self-signed substitutes. If signing is unavailable, stop the release and report the missing credential or approval. Never put signing secrets in chat or Git.
