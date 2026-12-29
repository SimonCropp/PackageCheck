# Package measures

What [PackageCheck](https://github.com/SimonCropp/PackageCheck) found for each NuGet and npm package in use.
Versions are left out, so this file changes only when the measure of a package does.

| Package | Release | Integrity | Stewardship | Exposure |
| --- | --- | --- | --- | --- |
| [Acme.Widget](#acmewidget) | Pass | Declared | Active | None |
| [npm: gadget](#npm-gadget) | Hold | Declared | Active | None |
| [npm: widget](#npm-widget) | Pass | Attested | Active | None |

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

## npm: gadget

- Release: Hold
  - PC116: owner mallory also owns a package listed as malicious: evil (MAL-2025-1)
- Integrity: Declared
  - PC210: published without provenance, so the commit is only what the publisher says
- Stewardship: Active
- Exposure: None
- Owners: mallory
- Trusted publisher: none
- License: MIT
- Source: https://github.com/acme/widget
- Install-time code: none
- Run-time code can: nothing notable
- Depends on: nothing

## npm: widget

- Release: Pass
- Integrity: Attested
- Stewardship: Active
- Exposure: None
- Owners: acme
- Trusted publisher: GitHub Actions
- License: MIT
- Source: https://github.com/acme/widget
- Install-time code: none
- Run-time code can: nothing notable
- Depends on: nothing

## npm publishers trusted

Every npm account that can publish a package listed above.

- acme
- mallory
