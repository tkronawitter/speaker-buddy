Speaker Buddy @TAG@, built by the release workflow from this tag.

Speaker Buddy is a small timer for the lectern. It shows how long you have been talking and changes
colour as you reach the time marks in your PowerPoint speaker notes. See the
[README](https://github.com/tkronawitter/speaker-buddy#readme).

## What changes / Upgrade

_Summary to be written before this release is approved._

## Files

| File | What it is |
| --- | --- |
| `speaker-buddy-setup-@TAG@.exe` | Installer for the laptop program (Windows x64): installs for the current user only, needs no admin rights, adds Start menu shortcuts and an uninstaller |
| `speaker-buddy.exe` | The same laptop program as one self-contained file without installer, no .NET install needed; byte for byte the file the setup installs |
| `speaker_buddy-merged.bin` | Complete timer firmware, flashed at address 0x0 |
| `speaker_buddy.bin`, `bootloader.bin`, `partition-table.bin`, `flash_args` | The same firmware in parts, with the offsets `idf.py` uses |
| `SHA256SUMS` | SHA-256 of every file above |

Flash the merged image with esptool 5 or later:

```sh
esptool --chip esp32s3 write-flash 0x0 speaker_buddy-merged.bin
```

## Not signed

`speaker-buddy-setup-@TAG@.exe` and `speaker-buddy.exe` in this release are **not code-signed**:
the signing key never leaves the machine it was created on, so the release workflow cannot sign.
Windows SmartScreen warns when the files come from the internet ("More info", then "Run anyway"),
and Smart App Control, where it is switched on, blocks them. `tools/sign.ps1` signs local builds
only; it is not used for releases.

Signing is planned and not set up yet. Why these files are unsigned:
[Code signing policy](https://github.com/tkronawitter/speaker-buddy#code-signing-policy).

Check a download against `SHA256SUMS` before use:

```powershell
Get-FileHash speaker-buddy-setup-@TAG@.exe -Algorithm SHA256
Get-FileHash speaker-buddy.exe -Algorithm SHA256
```

Check that a file was built by this repository's release workflow from this tag, and that it is the
file this release holds (needs the GitHub CLI):

```sh
gh attestation verify speaker-buddy-setup-@TAG@.exe -R tkronawitter/speaker-buddy \
  --signer-workflow tkronawitter/speaker-buddy/.github/workflows/release.yml \
  --source-ref refs/tags/@TAG@
gh release verify-asset @TAG@ speaker-buddy-setup-@TAG@.exe -R tkronawitter/speaker-buddy
```

The same two commands work for `speaker-buddy.exe` and every other file of this release.
