# Package measures

What [PackageCheck](https://github.com/SimonCropp/PackageCheck) found for each NuGet package in use.
Versions are left out, so this file changes only when the measure of a package does.

| Package | Release | Integrity | Stewardship | Exposure |
| --- | --- | --- | --- | --- |
| [Acme.Gadget](#acmegadget) | Block | Unknown | Active | Critical |
| [Acme.Widget](#acmewidget) | Hold | Declared | Active | None |

## Acme.Gadget

- Release: Block
  - PC108: this version is listed as malicious (MAL-2025-6)
- Integrity: Unknown
  - PC209: the package was not read, because it is listed as malicious
- Stewardship: Active
- Exposure: Critical
  - PC404: malicious code: https://osv.dev/vulnerability/MAL-2025-6

## Acme.Widget

- Release: Hold
  - PC115: this version is named in a malware report that has been set aside (MAL-2024-11505)
- Integrity: Declared
  - PC203: no symbols are published
- Stewardship: Active
- Exposure: None
- Owners: not recorded in the package
- Author signature: none
- License: MIT
- Source: https://github.com/acme/widget
- Build-time code: none
- Run-time code can: nothing notable
- Depends on: nothing
