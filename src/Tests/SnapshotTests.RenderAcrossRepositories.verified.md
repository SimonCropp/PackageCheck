# Package measures

What [PackageCheck](https://github.com/SimonCropp/PackageCheck) found for each NuGet package in use.
Versions are left out, so this file changes only when the measure of a package does.

| Package | Release | Integrity | Stewardship | Exposure |
| --- | --- | --- | --- | --- |
| [Acme.Gadget](#acmegadget) | Hold | Source linked | Active | High |
| [Acme.Private](#acmeprivate) | Unknown | Unknown | Unknown | Unknown |
| [Acme.Widget](#acmewidget) | Pass | Source linked | Active | None |

## Acme.Gadget

- Release: Hold
  - PC101: owner added since 3.0.0: newcomer
- Integrity: Source linked
- Stewardship: Active
- Exposure: High
  - PC401: High: https://github.com/advisories/GHSA-aaaa-bbbb-cccc
  - PC402: first later version without known advisories: 3.0.2
- Owners: acme
- Author signature: none
- License: MIT
- Source: https://github.com/acme/acme.gadget
- Build-time code: none
- Run-time code can: use the file system
- Depends on: Acme.Core
- Used by: 6 repositories

## Acme.Private

- Release: Unknown
  - PC001: the package is not on nuget.org
- Integrity: Unknown
  - PC200: the package could not be read
- Stewardship: Unknown
  - PC001: the package is not on nuget.org
- Exposure: Unknown
  - PC001: the package is not on nuget.org

## Acme.Widget

- Release: Pass
- Integrity: Source linked
- Stewardship: Active
- Exposure: None
- Owners: acme
- Author signature: none
- License: MIT
- Source: https://github.com/acme/acme.widget
- Build-time code: none
- Run-time code can: use the file system
- Depends on: Acme.Core
- Used by: Alpha, Beta

## Publishers trusted

Every nuget.org account that can publish a package listed above.

- acme
