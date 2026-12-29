[Documentation](https://github.com/SimonCropp/PackageCheck)

Measures the NuGet and npm packages a repository uses and snapshots the result, so a package whose measure changes shows up as a diff.

There is no score. Each package gets four separate answers, each with the findings that decided it:

 * **Release**: is this version an ordinary release of this package, compared with the version before it? (Pass, Hold, Block)
 * **Integrity**: how far can the published binaries be traced back to source? (None, Declared, Source linked, Attested)
 * **Stewardship**: is anything the package needs being left undone? (Active, Stable, At risk, Stalled, Ended)
 * **Exposure**: what is the worst known advisory that affects this version?

```
dotnet tool install --global PackageCheck.Tool
packagecheck
```

NuGet packages are found in project files, and npm packages in `package.json` and the lock file of npm, pnpm, yarn or bun.

The result is compared with `packagecheck.verified.md` in the repository. Version numbers are left out of that file, so a version bump that leaves the measure of a package alone passes untouched, and one that changes it fails the build with the difference. The one change that does not fail it is a finding that has gone away.
