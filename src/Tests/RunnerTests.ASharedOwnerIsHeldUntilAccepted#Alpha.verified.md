# Package measures

What [PackageCheck](https://github.com/SimonCropp/PackageCheck) found for each NuGet package in use.
Versions are left out, so this file changes only when the measure of a package does.

| Package | Release | Integrity | Stewardship | Exposure |
| --- | --- | --- | --- | --- |
| [Acme.Widget](#acmewidget) | Hold | Declared | Active | None |

## Acme.Widget

- Release: Hold
  - PC116: owner mallory also owns a package listed as malicious: Acme.Trap (MAL-2026-20)
- Integrity: Declared
  - PC203: no symbols are published
- Stewardship: Active
- Exposure: None
- Owners: acme, mallory
- Author signature: none
- License: MIT
- Source: https://github.com/acme/widget
- Build-time code: none
- Run-time code can: nothing notable
- Depends on: nothing

## Publishers trusted

Every nuget.org account that can publish a package listed above.

- acme
- mallory
