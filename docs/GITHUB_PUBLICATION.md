# Upload Veltrix to GitHub

Repository destination [ankitjetxyz-ux/Veltrix](https://github.com/ankitjetxyz-ux/Veltrix).

## Repository source

Extract the prepared source ZIP locally and upload **its contents** to the repository root. Keep the directory structure and include the hidden `.github` directory and `.gitignore`.

| Put in the repository | Contents |
|---|---|
| `src/`, `Veltrix.sln`, `Directory.Build.props`, `global.json` | All five source and test projects |
| `scripts/`, `installer/`, `.github/` | Build tools, Inno Setup source, CI and release workflows |
| `docs/` | Actual screenshots, architecture, guides, and release notes |
| Root Markdown files and `LICENSE` | README, setup for contributors, security policy, and changelog |

Keep generated builds, personal settings and database files, local logs, signing material, and installer binaries out of the source repository.

## GitHub Release

Once the source is on the default branch, use **Releases → Draft a new release**. Create tag `v1.2.0` at the validated source commit and title the release **Veltrix 1.2.0**. Paste [the release notes](release/veltrix-1.2.0.md) into the release description and attach these files:

- `Veltrix-1.2.0-x64-Setup.exe`
- `Veltrix-1.2.0-Windows-x64.zip`
- `SHA256SUMS.txt`

The tag-triggered workflow can also build and create the draft from the tagged source. If you are uploading the locally validated files, use one release draft for the tag. Verify the assets and checksums before publishing.