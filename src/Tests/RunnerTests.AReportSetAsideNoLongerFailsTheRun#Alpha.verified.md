# Package measures

What [PackageCheck](https://github.com/SimonCropp/PackageCheck) found for each NuGet package in use.
Versions are left out, so this file changes only when the measure of a package does.

| Package | Release | Integrity | Stewardship | Exposure |
| --- | --- | --- | --- | --- |
| [Acme.Gadget](#acmegadget) | Hold | Declared | Active | None |
| [Acme.Widget](#acmewidget) | Pass | Declared | Active | None |

## Acme.Gadget

- Release: Hold
  - PC115: this version is named in a malware report that has been set aside (MAL-2026-10)
  - PC121: can now use the network, new in a minor or patch release (since 3.0.0)
- Integrity: Declared
  - PC203: no symbols are published
- Stewardship: Active
- Exposure: None
- Owners: not recorded in the package
- Author signature: none
- License: MIT
- Source: https://github.com/acme/widget
- Build-time code: none
- Run-time code can: use the network
- Depends on: nothing

## Acme.Widget

- Release: Pass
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
