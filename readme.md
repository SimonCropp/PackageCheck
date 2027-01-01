# PackageCheck

[![Build status](https://github.com/SimonCropp/PackageCheck/actions/workflows/build.yml/badge.svg)](https://github.com/SimonCropp/PackageCheck/actions/workflows/build.yml)
[![NuGet Status](https://img.shields.io/nuget/v/PackageCheck.svg)](https://www.nuget.org/packages/PackageCheck/)
[![NuGet Status](https://img.shields.io/nuget/v/PackageCheck.Tool.svg)](https://www.nuget.org/packages/PackageCheck.Tool/)

Measures the NuGet and npm packages a repository uses and snapshots the result, so a package whose measure changes shows up as a diff in a pull request or a failed scheduled run.

There is no score. A single number hides which of several unrelated things went wrong, and rewards whatever is cheap to count. PackageCheck gives four separate answers for each package, each with the findings that decided it:

| Answer | Values | Question |
| --- | --- | --- |
| Release | Pass, Hold, Block | Is this version an ordinary release of this package, compared with the version before it? |
| Integrity | None, Declared, Source linked, Attested | How far can the published binaries be traced back to source? |
| Stewardship | Active, Stable, At risk, Stalled, Ended | Is anything the package needs being left undone? |
| Exposure | None, Low, Moderate, High, Critical | What is the worst known advisory that affects this version? |

Any answer can also be `Unknown`, which is reported as such and never read as good.

Things that are a matter of policy and not of quality (who can publish the package, its license, what its code is able to do) are recorded as facts next to the answers and not judged.


## Running it

```
dotnet tool install --global PackageCheck.Tool
packagecheck
```

The tool needs .NET 11 or later, for npm packages as well. It runs neither npm nor any other package manager, and nothing out of a package.

With no arguments the current directory is measured. Given directories, each one that is a git repository is measured, and each one that is not is searched for repositories directly inside it:

```
packagecheck C:\Code\MyRepo
packagecheck C:\Code\VerifyTests
packagecheck C:\Code\VerifyTests C:\Code\Other\OneRepo
```

```
packagecheck [directories] [options]

--accept             Write the result as the verified snapshot.
                     Default: off. The verified snapshot is left as it is, and a result that
                     differs is written beside it.
--strict             Fail on every difference from the snapshot. Without it, a run whose
                     only difference is a finding that has gone away says so and passes.
                     Default: off.
--snapshot <file>    Keep one snapshot for all the repositories in <file>, and none
                     in the repositories themselves. The name must contain '.verified.'.
                     Default: a snapshot in each repository, packagecheck.verified.md.
--transitive         Include packages that came in as dependencies: of restored projects
                     (read from obj/project.assets.json), and in npm lock files.
                     Default: off. Only the packages a repository asks for by name are measured.
--cooldown <days>    Fail when a version in use was published fewer than <days> days ago.
                     Default: none. A version can be of any age.
--history <count>    Back-test: check the last <count> releases of each package, each against
                     the release before it, and report how often each release rule fires.
                     Reads and writes no snapshot. Packages over 25 MB are skipped.
                     Default: off. The versions in use are measured and compared with the snapshot.
--no-github          Do not ask GitHub about the source repositories packages name.
                     Default: off. GitHub is asked.
--no-malware-list    Do not look packages up in the OpenSSF lists of malicious packages.
                     A package on a list is then downloaded and read like any other.
                     Default: off. Every package is looked up.
--ignore-malware-report <id>
                     Set aside one report in those lists, such as MAL-2024-11505, for a package
                     that has been looked at and judged wrongly listed. The package is then
                     downloaded and read like any other, and the snapshot records that the
                     report was set aside. Can be given more than once.
                     Default: none. Every report counts.
--no-malware-owners  Do not ask nuget.org and npm who owns the packages on those lists. A package
                     that shares an owner with one of them is then not held for it.
                     Default: off. Both are asked.
--no-owner-search    Do not ask the searches of nuget.org and npm who owns what. A package is then
                     not held for an id that starts with someone else's package, and an added
                     owner is named without saying what else that account owns.
                     Default: off. Both are asked.
--no-cache           Read every package again, ignoring what was kept from earlier runs.
                     Default: off. What was kept in ~/.packagecheck is used, and added to.
--verbose            List every package, not only those that need attention.
                     Default: off. Only those that need attention are listed.
```

GitHub is asked whether the source a package names is really there. It is asked with the token in `GITHUB_TOKEN` or `GH_TOKEN`, or failing those the one the GitHub CLI is signed in with. The token needs no scopes and goes nowhere but `api.github.com`. Without one GitHub allows 60 requests an hour, which is enough for a small repository and not for many. What GitHub says about a repository is used for an hour, and a commit that was found is never asked about again, so a second run inside the hour asks only about what was missing the first time.

Every package, and every package it depends on, is looked up in the [OpenSSF malicious packages](https://github.com/ossf/malicious-packages) list. The list is downloaded whole from osv.dev (one file of about 3 MB, at one fixed address) and searched on the machine, so which packages are in use is not sent anywhere. It is kept between runs: each run asks whether it has changed, and fetches it again only when it has. A package on the list is reported without being downloaded, and fails every run for as long as it is in use.

The list for npm works the same way and is far longer: about 226,000 packages, in a file of 226 MB. That file is fetched once, and about 4 MB is kept of it. Each run after that asks for the index that says when each report last changed, and fetches the reports that are new or different, which is about 50 on an ordinary day. What is fetched depends on what changed on the list, and never on what is in use. A build that keeps nothing between runs fetches the whole file every time, so [keep `~/.packagecheck`](#getting-told-when-a-measure-changes), or pass `--no-malware-list`. A list is not fetched when nothing in use comes from its registry.

nuget.org is then asked who owns each listed package it still has, and a package in use that shares an owner with one of them is held (PC116). Only the listed packages are asked about, so this too says nothing of which packages are in use. Nothing of a listed package is downloaded for it: the list of its versions says whether it is still there, and its page on nuget.org says who owns it. With nothing kept from an earlier run that is one request for each listed package (786 of them at the time of writing) and a second for each of the 17 still there, which takes about 15 seconds. The answers are kept: a package that is still there is asked about again after an hour, and one that is gone after a week.

The npm list is too long for that, so npm is asked the other way round: npm's search is asked what each owner of an npm package in use owns, and the answer is looked up in the list. This does tell npm the names of those accounts, along with those of the packages, which come from npm anyway.

The searches are asked two more things. nuget.org's is asked both, and npm's only the second. For a NuGet id with dots in it: who owns each package the id starts with (`Acme.Widget`, for `Acme.Widget.Extras`), and whether nuget.org has reserved that name for them (PC117). For an owner added since the version before: what else that account owns (the note on PC101). Those ids and account names go to the registry the packages come from anyway. With nothing kept that was 112 requests to nuget.org for the packages the VerifyTests repositories use, and each answer is used for an hour.

Exit code 0 means every snapshot matches, or differs only by findings that have gone away. 1 means one differs in any other way (or a version is inside the cooldown, or a package on the malware list is in use), and 2 means the run could not be completed. When any package cannot be measured, no snapshot is written or compared: a snapshot made from part of the answer would show packages vanishing that have not. The same goes for a malware list that cannot be fetched, which would otherwise read as every package being clean, for owners of listed packages that cannot be read, and for a search that cannot be asked.

The console output is a tally of each answer and a list of the packages that need attention, most of which are left out here:

```
72 repositories, 244 package versions
Looked up in a list of 786 malicious packages: none in use
Owners of listed packages still on nuget.org: 9, none with a package in use

Release      Pass 234, Hold 10
Integrity    Source linked 143, Declared 66, None 35
Stewardship  Active 231, Stable 12, At risk 1
Exposure     None 244

Needs attention:
  ...
  Serilog.Sinks.File 8.0.0: Hold, Source linked, Active, None
    PC142: source repository changed since 7.0.0: was https://github.com/serilog/serilog-sinks-file, now https://github.com/serilog/serilog
  ...
```


## The snapshot

Each repository gets a `packagecheck.verified.md` at its root, which is committed. It works the way a [Verify](https://github.com/VerifyTests/Verify) snapshot does:

 * When the measures match the file, the run passes.
 * When they differ, the new text is written to `packagecheck.received.md` beside it, the differences are printed package by package, and the run fails.
 * When the only difference is findings that have gone away, the same is written and printed, and the run passes.
 * `packagecheck --accept` writes the new text as the verified file.

`*.received.*` belongs in `.gitignore`.

One thing accepting does not settle. A package on the malware list is written into the snapshot like anything else, and the run goes on failing until the package is no longer in use:

```
Alpha: matches the snapshot

Listed as malicious:
  Acme.Gadget 3.0.1: this version is listed as malicious (MAL-2026-10)
The run fails for as long as these are in use, whatever the snapshot says.
```

The list has had wrong entries. The way past one is to set that one report aside, by its id:

```
packagecheck --ignore-malware-report MAL-2026-10
```

The package is then downloaded, read and measured like any other, and its section in the snapshot says so:

```md
- Release: Hold
  - PC115: this version is named in a malware report that has been set aside (MAL-2026-10)
```

It is the report that is set aside and not the package, so a second report against the same package is still heard. The option belongs in the workflow file, where it is reviewed like any other change. Each run names the reports set aside, and says when one of them names nothing in use any more and can be dropped:

```
Looked up in a list of 786 malicious packages: none in use
Malware reports set aside: MAL-2026-10
Set aside, and naming nothing in use: MAL-2024-11505
```

**Version numbers are left out of the snapshot.** A version bump that leaves the measure of a package alone does not touch the file, so routine Dependabot pull requests pass without anyone accepting anything. Only a changed measure fails the build:

```
Alpha: differs from the snapshot. Run again with --accept to keep C:\Code\Alpha\packagecheck.received.md
    Acme.Gadget:
      - Release: Pass
      - Run-time code can: nothing notable
      + Release: Hold
      +   PC121: can now use the network, new in a minor or patch release (since 3.0.0)
      + Run-time code can: use the network
```

**A finding that has gone away does not fail the run.** A held release is followed, sooner or later, by a release that changes nothing, and that one has nothing in it for anyone to look at:

```
Alpha: nothing new, and the snapshot has findings that have gone away. Run again with --accept to keep C:\Code\Alpha\packagecheck.received.md
    Acme.Gadget:
      - Release: Hold
      -   PC121: can now use the network, new in a minor or patch release (since 3.0.0)
      + Release: Pass
```

It counts as that only when nothing is new but an answer that is better for it. A finding that is new or reworded, a changed fact such as the owners or the dependencies, and a package that has come or gone all fail the run as before.

The verified file is left as it was, so it goes on naming the finding until the next `--accept`. Until then the same finding can come back without failing the run: it was accepted once, and the snapshot still has it. Switching a check off (`--no-github`, `--no-malware-owners` and the like) makes its findings go away in the same way, and passes in the same way. `--strict` fails the run on every difference, for a snapshot that has to say what is so and no more.

A section of the snapshot looks like this:

```md
## Serilog.Sinks.File

- Release: Hold
  - PC142: source repository changed since 7.0.0: was https://github.com/serilog/serilog-sinks-file, now https://github.com/serilog/serilog
- Integrity: Source linked
- Stewardship: Active
- Exposure: None
- Owners: serilog
- Author signature: none
- License: Apache-2.0
- Source: https://github.com/serilog/serilog
- Build-time code: none
- Run-time code can: use the file system
- Depends on: Serilog
```

An npm package is headed `npm: vite`, since NuGet can have a package of the same name. It has an `Install-time code` in place of the build-time code, and the build service npm was told to expect in place of the author signature:

```md
## npm: vite

- Release: Pass
- Integrity: Attested
- Stewardship: Active
- Exposure: None
- Owners: sapphi-red, vitebot, yyx990803
- Trusted publisher: GitHub Actions
- License: MIT
- Source: https://github.com/vitejs/vite
- Install-time code: none
- Run-time code can: use the network, start processes, load modules by names worked out at run time, run code it makes out of text, use the file system, read environment variables
- Depends on: fsevents, lightningcss, napi-windows-process-start-time, picomatch, postcss, rolldown, tinyglobby
```

The file ends with every nuget.org account, and every npm account, that can publish one of the packages listed: the full set of publishers the repository trusts.

To keep one snapshot for many repositories, pass `--snapshot`. Each package then also lists the repositories that use it, and nothing is written into the repositories themselves:

```
packagecheck C:\Code\VerifyTests --snapshot C:\Code\Measures\verifytests.verified.md
```


## Getting told when a measure changes

A measure changes for two reasons, and each needs its own trigger.

**A version was bumped.** Run PackageCheck in the pull request build. A bump that brings a new finding, or changes a fact about a package, then fails the build, which also stops any workflow that merges Dependabot pull requests once the build is green. A bump that only makes a finding go away passes.

```yaml
      - name: Check packages
        env:
          GITHUB_TOKEN: ${{ github.token }}
        run: |
          dotnet tool install --global PackageCheck.Tool
          packagecheck

      - name: Upload received on failure
        if: failure()
        uses: actions/upload-artifact@v7
        with:
          name: received
          path: '**/*.received.*'
```

**Nothing in the repository changed.** An advisory is published against a version already in use, a package is reported as malicious, a package is deprecated, a version is unlisted. Only a scheduled run sees those:

```yaml
name: PackageCheck

on:
  schedule:
    - cron: '0 5 * * *'
  workflow_dispatch:

permissions:
  contents: read

jobs:
  check:
    runs-on: ubuntu-latest
    timeout-minutes: 15
    steps:
      - uses: actions/checkout@v7

      - uses: actions/setup-dotnet@v6
        with:
          dotnet-version: 11.0.x

      # Facts about a package version never change, so they are kept between runs.
      # The malware lists are kept there too, along with who owns the packages on them.
      # The one for npm is 226 MB to fetch, and only what changed is fetched once it is kept.
      # No package file is kept, there or anywhere else.
      - uses: actions/cache@v6
        with:
          path: ~/.packagecheck
          key: packagecheck-${{ github.run_id }}
          restore-keys: packagecheck-

      - run: dotnet tool install --global PackageCheck.Tool

      - run: packagecheck
        env:
          GITHUB_TOKEN: ${{ github.token }}
```

GitHub sends the failure of a scheduled workflow to whoever last changed its schedule.

To watch every repository of an organization from one place, check them out side by side and keep one snapshot in the repository that holds the workflow:

```yaml
      - uses: actions/checkout@v7

      - name: Clone every repository
        env:
          GH_TOKEN: ${{ github.token }}
        run: |
          mkdir repositories
          gh repo list VerifyTests --no-archived --source --limit 200 --json nameWithOwner --jq '.[].nameWithOwner' |
            while read -r name; do gh repo clone "$name" "repositories/${name#*/}" -- --depth 1; done

      - uses: actions/setup-dotnet@v6
        with:
          dotnet-version: 11.0.x

      - run: dotnet tool install --global PackageCheck.Tool

      - run: packagecheck repositories --snapshot measures.verified.md
        env:
          GITHUB_TOKEN: ${{ github.token }}
```

For a set of repositories that share most of their packages, prefer this to a snapshot in each. One event (an owner added to a test framework, say) changes the measure of one package, and with a snapshot per repository that is a failed build and an accepted snapshot in every repository that uses it.


## Which packages are measured

The packages a repository asks for by name, read from its files without a build, a restore or an install. A package used at several versions gets one section when the versions measure the same. When they differ, each gets its own section headed with its version, and that is the one case where a version number is in the snapshot.


### NuGet

 * `PackageVersion`, `PackageReference`, `GlobalPackageReference`, `PackageDownload` and `DotNetCliToolReference` items, and `VersionOverride`, in `Directory.Packages.props`, project files, `.props` and `.targets`
 * MSBuild SDKs named by `Sdk="Name/Version"`, `<Sdk>` elements and `msbuild-sdks` in `global.json`
 * tools in `dotnet-tools.json`

A version given as a property (`Version="$(VerifyVersion)"`) is resolved when the property is set in one of those files. A version range is measured at its lower bound. A package whose version cannot be worked out is reported and not measured.

`--transitive` adds every package in `obj/project.assets.json` for projects that have been restored.


### npm

`dependencies`, `devDependencies`, `optionalDependencies` and `peerDependencies` in every `package.json`, including those of workspaces. A `package.json` asks for a range, and the lock file says which version that came to. These are read:

| Lock file | |
| --- | --- |
| `package-lock.json`, `npm-shrinkwrap.json` | npm, every version of the format |
| `pnpm-lock.yaml` | pnpm, versions 5 to 9 of the format |
| `yarn.lock` | yarn, both the first version and the later ones |
| `bun.lock` | bun. The binary `bun.lockb` from before bun 1.2 is not read, which is printed with the command that converts it |

 * **Without a lock file** only a dependency on one exact version is measured. What a range comes to depends on the day it is asked, so ranges are listed on the console as not measured, and nothing is made up for them. The same goes for a package that `package.json` asks for and the lock file does not have.
 * **`devDependencies` count.** They are installed on the machines of everyone who works on the repository and on its build server, and their install scripts run there.
 * **An alias** (`npm:other@1.0.0`) is measured as the package it stands for.
 * **A package from somewhere else**, such as a git repository or an address, is reported as `Unknown` (PC002). So is one from another registry, unless the hash in the lock file is that of the file npm has: a registry that only passes on what npm has gives the same file. The lock files of pnpm and of later versions of yarn, and bun's for its default registry, do not say which registry a package came from. Those packages are taken to be npm's.
 * `node_modules`, `bower_components` and `wwwroot/lib` are not looked into: what is in them was written by others.

`--transitive` adds everything else in the lock files. For npm that is usually hundreds of packages, and needs no install.


## The answers


### Release

Each version is compared with the version of the same package that came before it: the highest listed version below it that was already out when it was published. A package is judged against its own history, not against other packages, so a build-time code generator is not held for containing build-time code, only for gaining it.

`Hold` means a person should look before the version is adopted. `Block` means two findings arrived together that have no ordinary explanation. Notes are shown with `--verbose` and are not part of the snapshot.

| Rule | Finding | |
| --- | --- | --- |
| PC101 | An owner was added. The finding says whether that account already owns other packages with an existing owner | Hold |
| PC102 | Every owner was replaced | Hold |
| PC103 | NuGet: the author signature was dropped | Hold |
| PC104 | NuGet: the author signing certificate changed | Hold |
| PC105 | An owner was removed | Note |
| PC106 | NuGet: the id starts with `Microsoft.` but the package is neither owned nor signed by Microsoft | Hold |
| PC117 | NuGet: the id starts with the id of another package, whose name nuget.org has reserved for its owners, and none of those owners owns this package | Hold |
| PC107 | The id mixes Latin letters with Cyrillic, Greek or Armenian ones, which lets it pass for another package's id | Block |
| PC108 | The version is on the malware list, or the package is on it and gone from its registry. The package is not downloaded or read | Block |
| PC109 | Other versions of the package are on the malware list, and this one is not | Hold |
| PC110 | The package depends on one that is on the malware list, and no version of that dependency is left that is not listed. For npm, no version that the package accepts | Block |
| PC114 | The package depends on one that has some versions on the malware list. For npm, only when one of them is still there and is a version the package accepts | Hold |
| PC115 | The package, or one it depends on, is named in a malware report that has been set aside with `--ignore-malware-report` | Hold |
| PC116 | One of the package's owners also owns another package that is on the malware list and still on the registry. For npm, only a package that is listed in every version | Hold |
| PC111 | Build-time code was added (MSBuild files, tasks, analyzers, install scripts). MSBuild files that can only write a warning, error or message to the build log do not count. For npm: a `preinstall`, `install` or `postinstall` script, or native code that is built on installing | Hold |
| PC112 | Build files or install commands can now run commands, download files or compile inline code | Hold |
| PC113 | Tools, build code and install scripts can now use the network, start processes, load assemblies or call native code | Hold |
| PC120 | Run-time code gained a capability | Note |
| PC121 | Run-time code can now use the network, start processes, load assemblies or call native code, in a minor or patch release | Hold |
| PC122 | Native binaries were added in a minor or patch release | Hold |
| PC123 | The code is obfuscated and was not before | Hold |
| PC124 | Native binaries were added | Note |
| PC130 | A dependency was added | Note |
| PC131 | A dependency was added that first appeared less than 30 days before the release | Hold |
| PC132 | A dependency was added that is not on the registry, or for npm one that is fetched from somewhere else | Hold |
| PC133 | A dependency was added that runs code when the package is installed or a project that uses it is built (what counts is what counts for PC111), and that the version before did not bring along some other way | Hold |
| PC141 | The version is less traceable to source than the one before | Hold |
| PC142 | The source repository changed | Hold |
| PC143 | npm: the version was not published by the build service npm was told to expect, as the one before it was | Hold |
| PC151 | NuGet: the version has been unlisted | Hold |
| PC152 | The version is no longer on the registry, though the package is | Block |
| PC153 | The version is deprecated | Hold |
| PC161 | First release in more than two years | Note |
| PC190 | Who publishes the package (owners, signer, trusted publisher or source repository) and what its code can do both changed in one release | Block |
| PC100 | There is no earlier version to compare with | Note |
| PC001 | The package is not on the registry | Unknown |
| PC002 | npm: the package comes from somewhere else, and is not the file npm has | Unknown |
| PC003 | The package could not be read | Unknown |

Owners are read from the nuget.org repository signature inside each package, which records who owned the package when that version was published. npm keeps the same with each version. That is what makes "an owner was added" answerable for a past release.

PC101 says of each added owner whether that account already owns other packages together with someone who owned this one before: `owner added since 2.5.2: dotnetframework (also owns other packages with an existing owner)`, or `(owns no other package with an existing owner)`. An account that already publishes with the others is how a project most often takes on a maintainer, or moves under an organization account. The note describes the change and clears nothing: the release is held either way. It is what the registry's search says today, and the search does not say when two accounts came to own a package together, so an account that took a publisher over and added itself to everything that publisher owns reads the same as a colleague of ten years. Nothing is added to the finding when the account has more packages than the search lists (4,000) and none of those listed is shared, or with `--no-owner-search`.

PC106 and PC117 are about the name, and not about what a release changed. `Selenium.WebDriver.ChromeDriver` says by its id that it belongs with `Selenium.WebDriver`. nuget.org has reserved that name for the owners of `Selenium.WebDriver`, and none of them owns `Selenium.WebDriver.ChromeDriver`. That is PC117: a reason to find out who does publish it, and not a verdict on them. Whose name it is comes from nuget.org and is not guessed from ids that look alike: the package compared with is the nearest one the id starts with whose name nuget.org has reserved for its owners. Nothing is said when the two packages share an owner, either in the version in use as it was published or today, when nuget.org has reserved this package's own id for its owners, or when the search does not list the package. PC117 is accepted like any other Hold, and goes when the owners or the reservation change.

What .NET code can do is found by following calls from the public surface of each assembly, so code that is compiled in but never reached (an embedded polyfill, for example) does not count. Calls made only through reflection are not seen.

What JavaScript can do is found by parsing it, with [Acornima](https://github.com/adams85/acornima). Reading starts at the files `package.json` names (`main`, `module`, `browser`, `exports`, `bin`) and follows each `require` and `import` from there, so a test or an example that was published along with the package does not count. Install scripts are read the same way, and apart from the rest. What counts is a module that is part of Node (`child_process`, `https`, `fs`), something a host offers everywhere (`fetch`, `WebSocket`, `process.env`), and a `require` or `import` of a name that is not written out. A name the file declares for itself is not taken for the host's, and reading `process.env.NODE_ENV` does not count. The code of dependencies does not either: each is a package of its own.

PC133 is PC111 for a dependency. Whoever installs the package installs its dependencies with it, and what those run on installing or building runs as the package's own would. PC131 goes by how new the dependency is, and says nothing of one that was published and left to age. PC133 goes by what is in it:

 * The dependency is read at the version a build would have been given on the day of the release. For NuGet that is the lowest version that will do, and for npm the highest that was out.
 * A release that starts to name what the version before already brought along, through something else it depends on, gets no more than the note: nothing new runs for anyone.
 * Not everything in a NuGet dependency gets as far as the project at the end. MSBuild files under `build` do not when the package was packed in the usual way, and those under `buildTransitive` do. Analyzers always do, even where the package says to leave them out.

PC143 is what a stolen token looks like. A project that publishes from its build service has npm record that service with each version, and a version published by hand with somebody's token does not have it. That is how [axios 1.14.1](https://www.stepsecurity.io/blog/axios-compromised-on-npm-malicious-versions-drop-remote-access-trojan) was published in March 2026, along with a new dependency that was less than a day old (PC131). The two together are a `Block`. A project that publishes by hand once for reasons of its own gets a `Hold`, and one that starts to use trusted publishing gets nothing.

PC190 leaves one case out. When an owner was added and nothing else changed about who publishes, a new npm dependency that is less than 30 days old (PC131) does not count towards the `Block` if an account that owned the package at the version before published it. The added owner had no part in it, and the other account could have put the same code in the package itself. A package that splits off a part for each platform looks like this. The release is still held for both. What counts is who published the dependency, and not who owns it: a list of owners says nothing of who put the code there. A dependency published by a trusted publisher still counts, since no account is named for it, and so does one of a NuGet package, since nuget.org does not say who published a version.

PC108, PC109, PC110, PC114, PC115 and PC116 are not about what a release changed. They hold for as long as the list says so, and PC109 turns up on the day a report is filed against any version of a package in use. On npm that is mostly a well known package that was taken over for some hours, such as chalk, debug or axios. The versions made then have been deleted, and the report stands. Accepting the finding once is enough, unless another report is filed. A report that has been withdrawn is ignored. A listed version is never read, so the release after it is compared with the last release that is not listed.

PC108 and PC110 mean that using the package is using malware, and they are the one thing a snapshot does not make acceptable: the run fails every time, accepted or not. PC109 and PC114 say only that malware is near, and are looked at once and accepted like any other Hold. PC115 is the record of a report someone chose to set aside. It stays in the snapshot for as long as the report stands, so the snapshot changes on the day the report is withdrawn.

PC116 says that an account able to publish the package has also published something reported as malicious. That is a reason to look, and not a verdict: the account may belong to whoever wrote the malware, or to an ordinary developer who had one package taken over, or the report may be wrong. The finding names each listed package as nuget.org spells it, with the ids of its reports, which is where to start reading. It is accepted like any other Hold, and goes when the listed package is deleted or its report is withdrawn or set aside. The owners compared are the ones the registry recorded in the version in use when it was published, and the ones the listed package has now.

For npm it counts only a package that is listed in every version. A package listed by some of its versions was nearly always taken over, and whoever owns it was wronged by that: otherwise everything the owners of chalk ever published would be held.


### Integrity

A ladder, from a claim about the source to evidence for it.

| Level | Meaning |
| --- | --- |
| None | The package does not name both a source repository and a commit |
| Declared | It names a repository and a commit, and that is all there is to go on |
| Source linked | NuGet: symbols exist for every assembly and carry Source Link, the build is deterministic, and where the package names a commit, Source Link names the same one |
| Attested | npm: a build service signed which repository and commit it built this very file from, and that is the repository the package names |

| Rule | Finding |
| --- | --- |
| PC201 | The package does not name a repository, or a commit |
| PC202 | NuGet: the package has no assemblies to trace |
| PC203 | NuGet: symbols are missing |
| PC204 | NuGet: Source Link is missing |
| PC205 | NuGet: Source Link points at a different commit from the one the package names |
| PC206 | NuGet: the build is not deterministic |
| PC207 | The repository the package names is not public or no longer exists. The level is Declared at most |
| PC208 | The commit the package names is not in the repository it names. The level is None: a claim that is contradicted is worth less than no claim |
| PC209 | The package is on the malware list, so it was not read. The level is Unknown |
| PC210 | npm: the version was published without provenance, so the commit is only what the publisher says. The level is Declared |
| PC211 | npm: the provenance is about another file, or for a build of another repository. The level is None |
| PC212 | npm: npm lists provenance for the version and does not have it, or it names no repository and commit. The level is Declared |

PC207 and PC208 come from asking GitHub, and are asked only of packages that name a repository there. GitHub serves a commit that exists only in a fork through the repository it was forked from, so "the commit is there" does not prove it was ever on a branch of that repository.

nuget.org does not publish build provenance attestations, so no NuGet package gets to Attested yet. Trusted Publishing proves who pushed a package, not what it was built from.

npm does publish them, and JavaScript has no counterpart to symbols and Source Link, so an npm package goes from Declared straight to Attested. The commit of a Declared one (`gitHead`) is what was checked out on the machine it was published from, which says nothing about whether the files were changed first. For an Attested one PackageCheck compares the hash in the statement with that of the file it read, and the repository with the one `package.json` names. It does not check the signature itself again: [npm does that](https://github.com/npm/rfcs/blob/main/accepted/0049-link-packages-to-source-and-build.md) before it accepts the version.


### Stewardship

Not a measure of how often a package is released. A finished library that needs nothing is `Stable`, and that is a good answer.

| State | Meaning |
| --- | --- |
| Active | A listed version was published in the last two years, and nothing is outstanding |
| Stable | No recent release, and nothing is outstanding |
| At risk | PC303: the latest version has a known advisory, and no fixed release yet. PC306: the repository the latest version names is not public or no longer exists |
| Stalled | PC304: the latest version has a known advisory and is more than six months old |
| Ended | PC301: every version is unlisted (NuGet). PC302: the latest version is deprecated. PC305: the repository the latest version names has been archived |

The repository asked about is the one the latest version names, not the one named by an older version still in use: a package that moved out of a repository since archived has not ended.

The latest version of an npm package is the one its publisher tagged `latest`, which need not be the highest.


### Exposure

The advisories the registry lists against the version in use (PC401), and the first later version without any (PC402), or that there is none (PC403).

A version on the malware list is `Critical` whatever the registry says of it, with a link to each report (PC404).


## Why downloads are not used

nuget.org and npm show how many times a package has been downloaded. PackageCheck neither judges that number nor records it.

 * It can be faked. nuget.org's number is [worked out from request logs](https://devblogs.microsoft.com/dotnet/revised-download-counts-and-package-statistics/), and anyone can request a package file, as often as they like and without an account. ReversingLabs found [a script written to do that](https://www.reversinglabs.com/blog/inside-the-nuget-hackers-toolset), which changes its user agent and IP address as it goes. Of the 14 million downloads shown for [a package imitating Braintree](https://socket.dev/blog/braintree-nuget-typosquat-skims-credit-cards), about 11 million were of 120 empty versions published on one day, and about 334 were of the malicious ones.
 * npm's can be faked in the same way. It is [a count of the package files served](https://blog.npmjs.org/post/92574016600/numeric-precision-matters-how-npm-download-counts-work.html), with robots left in. In 2021 one developer gave [a package with no users](https://dev.to/andyrichardsonn/how-i-exploited-npm-downloads-and-why-you-shouldn-t-trust-them-4bme) close to a million downloads a week. In 2026 [Tenable](https://tenable.com/blog/how-cyberattackers-inflate-malicious-package-npm-download-counts) found that it still works, and got 17,000 in about an hour with one laptop. Nobody even has to ask for the files: by its count robots fetch each new version 100 to 150 times, and a malicious package that published over 700 versions had more than 50,000 downloads in three days.
 * An honest number says little. It counts requests, not people or projects: a build server that keeps no package cache adds to it on every run.
 * A high number clears nothing. Moq had hundreds of millions of downloads when it shipped [the incident below](#the-one-incident-that-can-still-be-downloaded). The 18 npm packages taken over on one day in September 2025, chalk and debug among them, had [more than two billion a week](https://www.aikido.dev/blog/npm-debug-and-chalk-packages-compromised).
 * A low number condemns nothing. Every package starts at zero, and plenty of good ones have few users. A package new to a repository is already a new section in the snapshot, which fails the build until someone accepts it.
 * It changes every day. In the snapshot it would be a difference on every run, and none of those would mean that the package had changed.


## How the rules were tested

Numbers from December 2026. `packagecheck --history` repeats the first of these on any set of repositories. All but [the last part](#npm-packages) are about NuGet packages.


### Ordinary releases

The last six releases of each of the 227 packages the [VerifyTests](https://github.com/VerifyTests) repositories use (those under 25 MB), each compared with the release before it: 1,337 releases. None is known to be malicious, so every one that was held is a false alarm.

| | Releases | |
| --- | --- | --- |
| Held or blocked | 56 | 4.2% |
| Blocked | 3 | 0.22% |

45 of the 227 packages had at least one.

| Rule | Releases | What they were |
| --- | --- | --- |
| PC111 | 16 | Packages starting to ship MSBuild files, analyzers or build tasks |
| PC101 | 15 | Mostly an organization account added beside a person's, or one account added across a family of packages |
| PC141 | 11 | Releases that stopped publishing symbols, lost Source Link or determinism, or named a commit that is not in the repository |
| PC142 | 7 | Repositories split, merged, or transferred to another owner |
| PC121 | 5 | |
| PC113 | 4 | |
| PC102, PC104 | 2 each | An account renamed, a certificate reissued under a new name |
| PC133 | 3 | Dependencies that came with an analyzer or MSBuild files |
| PC131 | 2 | A dependency that was less than 30 days old when the release took it on |
| PC112 | 1 | |

Two of the blocks (PC190) were a package handed to a new maintainer who added build tasks in the same release. The third was an organization account added in the same release as two dependencies with MSBuild files (PC133).

PC133 would have come up in 10 more releases if it did not leave out what the version before already brought along through something else, and 9 more releases would have been held.

Of the 15 owners added, 12 already owned other packages with an existing owner and 3 did not. The 3 were two new maintainers of one project and another project's own organization account. The 12 include two of the three blocks, and the release of Moq that followed the incident below. The note on PC101 tells ordinary changes apart from each other, and does not tell an ordinary change from an incident.

PC117 holds one of the packages in use, `Selenium.WebDriver.ChromeDriver`, which one person owns and nobody who owns `Selenium.WebDriver` does. Going by ids alone would hold nine more for nothing: `Spectre`, `Roslynator` and `FSharp` are packages as well, each owned by an account that owns none of the `Spectre.Console` packages, `Roslynator.Analyzers` or `FSharp.Core`, and nuget.org has reserved none of those three names for them.

How often that comes up depends on how often the packages release: at six releases a year each, 240 packages give about one held release a week. Each fails one run when it arrives. The release after it, which passes again, does not: a finding that has gone away is printed and the run passes.


### The one incident that can still be downloaded

Moq 4.20.0 (August 2023), which added SponsorLink, a closed-source analyzer that ran in every consumer's build. Judged only on what was in the package on the day: an owner added, the source repository changed, analyzers added. `Block`. The owner added already owned other packages with the existing one, and PC101 says so. That is why the note clears nothing.


### Known malware

The [OpenSSF malicious packages](https://github.com/ossf/malicious-packages) list names 786 NuGet packages.

 * 769 no longer exist on nuget.org at all.
 * Of the 17 that do, 16 are flagged in every version.
 * One is a single flagged version of an established package, and that version has been deleted.

Almost all known NuGet malware, then, is a package that was new, not a bad release of a package people already used. Comparing a release with the one before it has nothing to work with there. What does apply:

 * A package new to a repository is a new section in the snapshot, which fails the build until someone accepts it.
 * 513 of the 786 ids mix Latin letters with Cyrillic or Armenian ones (PC107).
 * A version deleted from under a repository that uses it is PC152.
 * Every package is looked up in the list itself (PC108, PC109, PC110, PC114).
 * The 17 listed packages still on nuget.org are owned by nine accounts, and a package in use that one of those accounts owns is held (PC116).

Run over a repository that names three of the listed packages (one deleted from nuget.org, two still there with every version unlisted), all three come back `Block` and `Critical`, nothing of them is downloaded, and the run fails whether or not the snapshot has been accepted. None of the 244 package versions the VerifyTests repositories use, nor anything those depend on, is on the list.

Run over one package that is not on the list, and whose owner also owns a package with one listed version, the package comes back `Hold` for PC116 and for nothing else. No copy of it is kept.


### npm packages

**Ordinary releases.** The last six releases of each of 65 widely used packages (react, express, typescript, webpack and the like), and the last three of each of those and of everything they depend on, each compared with the release before it. None is known to be malicious, so again every one that was held is a false alarm.

| | 65 packages | With all they depend on |
| --- | --- | --- |
| Packages | 65 | 1,247 |
| Releases | 390 | 3,656 |
| Held or blocked | 20 (5.1%) | 278 (7.6%) |
| Blocked | 0 | 0 |
| Packages with at least one | 17 | 224 |

| Rule | Releases, of 3,656 | What they were |
| --- | --- | --- |
| PC101 | 201 | An owner added. 48 of them added an account that shares no other package with an existing owner |
| PC141 | 42 | 33 published without the commit when the release before had it, 5 with a commit that is not in the repository, 4 without provenance or with provenance that npm does not have |
| PC142 | 34 | Repositories that moved to an organization, or into a repository with others |
| PC131 | 13 | Mostly part of the package split off into one of its own |
| PC121 | 6 | |
| PC102 | 3 | |
| PC122, PC133, PC143 | 1 each | The one PC133 was a dependency that sets up native code as it is installed, and the one PC143 a version of fastq published by hand |

**Held for as long as they are in use.** Of the 1,367 package versions that those 65 packages bring along, 155 are held today. That is what the first run with `--transitive` over a large project looks like, and each is accepted once.

 * 31 are PC109: mostly chalk, debug, axios and others that were taken over at some time, at a version that is not one of the bad ones.
 * 8 are PC116, and look wrong. react and others are owned by accounts that also own three `flipper` packages of Facebook's, which the list has named in every version since 2022. `--ignore-malware-report` is for reports like these.

**Two real repositories.** Of the 7 npm packages one of them asks for, 2 are held: a source repository that changed, and a typescript release that began to load modules by names worked out at run time. The other uses typescript and vite at two versions each. One release of each was an ordinary one that added an account that already published with the others, and took on dependencies that were new: 20 packages with native code for typescript, and one for vite. Those of typescript were published by an account that owned typescript already, so that release is held. The one of vite belongs to the account that was added, which is what PC190 is there to stop, and that release comes back `Block`. PC208 on that release of typescript is right, though. It names the `microsoft/TypeScript` repository, and its commit is in `microsoft/typescript-go`.

**Known malware.** The list names about 226,000 npm packages, all but some 15,000 of the reports being about every version. The takeovers are among the rest, and npm deletes the bad versions, so `--history` has none to go over. A test has a release put together like the one of axios in March 2026: published around the trusted publisher, with a dependency a day old. It comes back `Block`. So does one whose dependency was published months ahead, for PC133.

**Lock files.** Those of nine public repositories, between them in every format but bun's, were read and compared with an independent count: all of the 11,371 entries matched. bun's was read for two repositories.


## Limits

 * nuget.org and npm only. A package from another feed or registry is reported as `Unknown`.
 * npm packages without a lock file are measured only where one exact version is asked for. The binary `bun.lockb` is not read.
 * The lock files of pnpm and of later versions of yarn, and bun's for its default registry, do not name the registry. A private package whose name is also on npm would be measured as the one on npm.
 * The release check compares a version with the one before it, so it has nothing to say about a package that is new. See the back-test above for why that matters.
 * The malware list holds what has been reported, which trails what has been published. Most of what it names was deleted from nuget.org around the time it was listed, and a restore of those fails anyway. What the lookup adds is the listed package that can still be restored, and the report filed against a package already in use.
 * Setting a malware report aside, or turning the list off, has the package it names downloaded and read on the machine that runs PackageCheck. Reading a package runs nothing in it and keeps no copy of it: the download goes to a temporary file that is deleted once it has been read, and not into NuGet's own cache.
 * A shared owner is found only while the listed package is still on its registry. Most listed packages are deleted, and the registry then no longer says who owned them, so an account whose malware has all been deleted looks like any other. What PackageCheck saw before the deletion is not used: the answer has to be the same on a machine that never saw it.
 * nuget.org has no API that says who owns a package now, so the owners of a listed package are read from its page there. If that page changes so that the owners are no longer found, the run stops and says so, and does not pass every package as sharing none. `--no-malware-owners` gets past it.
 * Who owns what today (PC117, and the note on PC101) comes from nuget.org's search. It leaves out a package whose versions are all unlisted, so PC117 says nothing of one, and it lists at most 4,000 of an account's packages. If the search cannot be asked, the run stops and says so. `--no-owner-search` gets past it.
 * The note on PC101 is about today, and not about the day the owner was added: nuget.org does not say when an account came to own a package.
 * PC117 needs a package to carry the name. An id that starts with a name nuget.org has reserved, where no package has exactly that name, is not compared with anything.
 * npm's search lists at most 5,000 of an account's packages, and for PC116 the 1,000 best known are looked at. If it cannot be asked, the run stops and says so. `--no-owner-search` and `--no-malware-owners` get past it.
 * Dependencies are looked up in the malware list by id, one level down. With `--transitive` every package a restored project pulled in, or an npm lock file names, is looked up at the version it resolved to.
 * PC133 reads the dependency that was added, and not what that one depends on. Nor does it look at a dependency that was there already and runs code from some later version on. `--transitive` measures all of those as packages of their own.
 * No check that the files in the package come from the commit it names. Source linked means the package is consistent with its own claims, and that GitHub has the commit. Attested means a build service says so.
 * Source repositories are asked about on GitHub only. A repository on another host is taken at its word.
 * Obfuscation is detected by a heuristic that misses most commercial obfuscators.
 * Capabilities reached only through reflection, or only by friend assemblies, are not seen.
 * JavaScript hides things more easily than .NET does. A module or function that is passed around under another name, or asked for by a name put together at run time, is not followed to what it is. The second is recorded as `load modules by names worked out at run time`. Files that nothing in `package.json` leads to are not looked at. Code that cannot be parsed is recorded in the snapshot as such, and says nothing about what it can do.
 * What a program that an install script starts goes on to do is not known. A script run with `node` is read, `node-gyp` is recorded as a native build, and anything else is recorded as running commands.


## Other tools

Most tools in this area ask whether a package is malicious, or known to be vulnerable. PackageCheck asks whether it is still the package that was accepted. The two go together, and neither replaces the other.

| Tool | NuGet | npm | In common with PackageCheck | Where it differs |
| --- | --- | --- | --- | --- |
| [Socket](https://docs.socket.dev/docs/issues-list) | Yes | Yes | What the code can do, install scripts, known malware, changes of owner | A hosted service, with a GitHub app and a command line tool. Also looks for malware nobody has reported yet. Its alerts for a new author and for unstable ownership cover npm and not NuGet |
| [GuardDog](https://github.com/DataDog/guarddog) | No | Yes | What the code can do. For npm, also an install script, a dependency or a loss of provenance that earlier versions did not have | Looks for signs of malice, and gives a score from 0 to 10. Also reads PyPI, Go, Rust and RubyGems packages |
| [nuget-audit](https://jzuras.github.io/nuget-audit/) | Yes | No | Verified owners, build-time code, versions published recently, a list of accepted packages kept in a file | Compares with the owners and versions on that list, and not with the release before. Does not look at what the code can do |
| [lockvet](https://github.com/matteo-sung/lockvet) | Yes | Yes | Compares the old version with the new one: advisories, versions published recently, and for npm added install scripts and lost provenance | Explains the change to a lock file from what registries say, and never downloads a package |
| [bomdrift](https://github.com/Metbcy/bomdrift) | In part | Yes | Compares before and after: advisories, names that imitate another package, and for npm a change of maintainers | Compares two SBOMs. Leaves reading the code to other tools. Its checks of registry data do not cover NuGet |
| [dependency-review-action](https://github.com/actions/dependency-review-action) | Yes | Yes | The advisories a pull request brings in | Also applies rules about licenses and shows OpenSSF Scorecard results. Does not look inside a package |
| [Capslock](https://github.com/google/capslock) | No | No | What the code can do, compared with an earlier result kept in a file | Go packages only |

This was taken from the pages and source of each project in December 2026. None of the tools was run, and one may do more than its pages say. nuget-audit, lockvet and bomdrift were all started in 2026.

**For known advisories** there is probably something in place already: [NuGetAudit](https://learn.microsoft.com/en-us/nuget/concepts/auditing-packages) runs as part of a restore, and [`npm audit`](https://docs.npmjs.com/cli/v11/commands/npm-audit) and [OSV-Scanner](https://github.com/google/osv-scanner) do the same job. [Exposure](#exposure) answers that question too, so it can be read next to the other three answers, and is no reason on its own to use PackageCheck.

**For a package that is new**, and that nobody has reported, use one of the tools that look for malice. [Most known NuGet malware](#known-malware) was that, and there is no release before it to compare with. PackageCheck shows such a package as a new section in the snapshot, with who owns it and what its code can do, and leaves the judgment to whoever accepts it.

**For a package already in use**, PackageCheck compares each release with the one before it: who owns and signs it, where its source is, what runs in a build or an install, and what its code can do. It does this for NuGet and npm alike, on the machine it is run on and without an account. What was accepted is a file in the repository, so a change to it is reviewed like any other.


## The library

The tool is a thin layer over the `PackageCheck` package.

<!-- snippet: CheckAPackage -->
<a id='snippet-CheckAPackage'></a>
```cs
var directory = FactsCache.DefaultDirectory;
using var feed = new NuGetFeed(cacheDirectory: directory);
var token = Environment.GetEnvironmentVariable("GITHUB_TOKEN");
using var gitHub = new GitHubSourceHost(token, directory);
using var malware = new OpenSsfMalwareList(directory);
var owners = new MalwareOwners(malware, feed, directory);
var checker = new PackageChecker(
    feed,
    FactsCache.Default,
    host: gitHub,
    malware: malware,
    malwareOwners: owners,
    ownerSearch: feed);

var measure = await checker.Check("Serilog.Sinks.File", "8.0.0");

Console.WriteLine(measure.Release.Verdict);
foreach (var finding in measure.Release.Findings)
{
    Console.WriteLine($"{finding.Rule}: {finding.Message}");
}
```
<sup><a href='/src/Tests/Snippets.cs#L12-L36' title='Snippet source file'>snippet source</a> | <a href='#snippet-CheckAPackage' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

For an npm package the parts are `NpmFeed`, `NpmMalwareList` and `NpmMalwareOwners`, and the rest is the same:

<!-- snippet: CheckAnNpmPackage -->
<a id='snippet-CheckAnNpmPackage'></a>
```cs
var directory = FactsCache.DefaultDirectory;
using var feed = new NpmFeed(directory);
using var malware = new NpmMalwareList(directory);
var owners = new NpmMalwareOwners(malware, feed);
var checker = new PackageChecker(
    feed,
    FactsCache.Default,
    malware: malware,
    malwareOwners: owners,
    ownerSearch: feed);

var measure = await checker.Check("vite", "8.4.6");
```
<sup><a href='/src/Tests/Snippets.cs#L44-L59' title='Snippet source file'>snippet source</a> | <a href='#snippet-CheckAnNpmPackage' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

`SnapshotRenderer.Render` turns measures into the snapshot text, and `SnapshotStore.Compare` does the verified and received file handling, telling a difference that is only findings gone away (`Eased`) from any other (`Differs`). `MalwareExemptions` wraps a malware list to set named reports aside, and `measure.MalwareFindings()` gives the findings that no snapshot makes acceptable. With `feed` and `malware` as above, and `repository` the directory the snapshot is kept in:

<!-- snippet: KeepASnapshot -->
<a id='snippet-KeepASnapshot'></a>
```cs
// One report is set aside, for a package judged wrongly listed
var exemptions = new MalwareExemptions(malware, ["MAL-2024-11505"]);
var checker = new PackageChecker(feed, malware: exemptions);
PackageMeasure[] measures =
[
    await checker.Check("Acme.Widget", "1.0.1"),
    await checker.Check("Acme.Gadget", "2.0.0")
];

// Compared with the verified file, and kept beside it when it differs
var path = Path.Combine(repository, SnapshotStore.DefaultFileName);
var text = SnapshotRenderer.Render(measures);
var result = await SnapshotStore.Compare(path, text, accept: false);
foreach (var change in result.Changes)
{
    Console.WriteLine(change);
}

// What no snapshot makes acceptable: a package on the malware list
foreach (var measure in measures)
{
    foreach (var finding in measure.MalwareFindings())
    {
        Console.WriteLine($"{measure.Id}: {finding.Message}");
    }
}
```
<sup><a href='/src/Tests/Snippets.cs#L90-L119' title='Snippet source file'>snippet source</a> | <a href='#snippet-KeepASnapshot' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Facts read from a package version never change, so they are kept in `.packagecheck` in the user profile. Answers that drift (stewardship, exposure, whether a version is still listed or has been reported as malicious) are worked out on every run.

Six kinds of download are kept there as well, by [Replicant](https://github.com/SimonCropp/Replicant), each in a folder of its own under `http-1`:

| Kept | Asked for again |
| --- | --- |
| The malware list of NuGet | Every run asks whether it has changed. The 3 MB is fetched again only when it has |
| What npm says about a package and its versions | Every run asks whether it has changed |
| What GitHub says about a repository | Used for an hour, after which GitHub is asked whether it still holds |
| The nuspec of a version not restored on the machine | Used for 30 days: a published version does not change |
| What nuget.org's search says about who owns what | Used for an hour |
| What npm's search says about who owns what | Used for an hour |

GitHub's answer depends on the token it was asked with, so an answer is kept for each token, told apart by a hash and never by the token. A CI job gets a new token every run, so there the kept GitHub answers save nothing.

The npm malware list is kept beside those, in `malware-npm-1.json.gz`: the id, date, packages and versions of each report, about 4 MB in all.

Who owns the packages on the NuGet malware list is kept there too, in `malware-owners-2.json`: for each listed package, when nuget.org was asked, how it spelled the id and who owned it then, or that it was gone.

Package files are not kept at all. An npm package, and a NuGet version that is not already in the global packages folder is downloaded to a temporary file, read, and deleted, and no copy goes into NuGet's own cache. What NuGet's client does keep there, as it does for a restore, is the list of each package's versions. `--no-cache` uses nothing in `.packagecheck` and puts nothing there.
