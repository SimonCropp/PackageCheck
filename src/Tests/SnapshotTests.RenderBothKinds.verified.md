# Package measures

What [PackageCheck](https://github.com/SimonCropp/PackageCheck) found for each NuGet and npm package in use.
Versions are left out, so this file changes only when the measure of a package does.

| Package | Release | Integrity | Stewardship | Exposure |
| --- | --- | --- | --- | --- |
| [jQuery](#jquery) | Pass | Source linked | Active | None |
| [npm: @acme/widget](#npm-acmewidget) | Pass | Source linked | Active | None |
| [npm: jQuery](#npm-jquery) | Pass | Source linked | Active | None |
| [npm: jquery](#npm-jquery-1) | Pass | Source linked | Active | None |

## jQuery

- Release: Pass
- Integrity: Source linked
- Stewardship: Active
- Exposure: None
- Owners: acme
- Author signature: none
- License: MIT
- Source: https://github.com/acme/jquery
- Build-time code: none
- Run-time code can: use the file system
- Depends on: Acme.Core
- Used by: Alpha

## npm: @acme/widget

- Release: Pass
- Integrity: Source linked
- Stewardship: Active
- Exposure: None
- Owners: acme
- Trusted publisher: GitHub Actions
- License: MIT
- Source: https://github.com/acme/@acme/widget
- Install-time code: postinstall script; install commands can run commands
- Run-time code can: load modules by names worked out at run time
- Install scripts can: use the network
- Depends on: react, from-git (from https://github.com/acme/from-git)

## npm: jQuery

- Release: Pass
- Integrity: Source linked
- Stewardship: Active
- Exposure: None
- Owners: acme
- Trusted publisher: none
- License: MIT
- Source: https://github.com/acme/jquery
- Install-time code: none
- Run-time code can: load modules by names worked out at run time
- Depends on: react
- Used by: Beta

## npm: jquery

- Release: Pass
- Integrity: Source linked
- Stewardship: Active
- Exposure: None
- Owners: acme
- Trusted publisher: none
- License: MIT
- Source: https://github.com/acme/jquery
- Install-time code: none
- Run-time code can: load modules by names worked out at run time
- Code that could not be read: yes
- Depends on: react
- Used by: Gamma

## Publishers trusted

Every nuget.org account that can publish a package listed above.

- acme

## npm publishers trusted

Every npm account that can publish a package listed above.

- acme
