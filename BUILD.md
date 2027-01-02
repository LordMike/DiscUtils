# Building and testing DiscUtils

## Prerequisites

Use Git (including Git LFS when applicable), the .NET 10 and 11 SDKs, and PowerShell 7 for the package README check. CI uses Windows 2025 x64, Ubuntu 24.04 x64 and macOS 15 ARM64. See the [Windows/Linux workflow](.github/workflows/build-test.yml) and [macOS workflow](.github/workflows/build-test-macos.yml). The shared [library properties](Library/Directory.Build.props) target .NET Framework 4.6/4.8, .NET Standard 2.0/2.1 and .NET 8–11; individual projects may override these. Legacy runtime tests require an appropriate host/runtime. Native codec dependencies and optional mount integrations have additional platform requirements.

From the repository root:

```sh
git fetch --tags
dotnet restore DiscUtils.slnx
dotnet build DiscUtils.slnx -c Release --no-restore
pwsh -File tools/Verify-PackageReadmes.ps1
```

## Tests

After the solution build and package check, CI runs each project against its own assembly in `Tests/Release/<framework>/`. The two registration plugin projects supply test dependencies. `NativeAotSmoke` and `ExFat.Generator` are executables built by the solution.

| Project | Windows | Linux and macOS |
| --- | --- | --- |
| LibraryTests, RegistrationTests | net46, net48, net10.0, net11.0 | net10.0, net11.0 |
| CorpusTests (its self-tests) | net10.0, net11.0 | net10.0, net11.0 |
| SourceGeneratorTests | net11.0 | net11.0 |

To reproduce a CI framework group after the Release build, use a fresh results directory, for example `pwsh -File tools/Invoke-CiTests.ps1 -Framework net10.0 -ResultsDirectory ./TestResults/local-run`. To verify its summary after running **all** frameworks for the host, pass `-Summary` with the same directory. For portable targeted verification:

```sh
dotnet test Tests/LibraryTests/LibraryTests.csproj -c Release -f net10.0
dotnet test Tests/RegistrationTests/RegistrationTests.csproj -c Release -f net10.0
dotnet test DiscUtils.slnx -c Release -f net11.0
```

Use a test filter for focused regression work and then run affected broader suites. Exercise equivalent sync/async and other affected implementation paths, including relevant boundary and repeated-state cases; record the actual cases executed and any negative-control results. See [test design](IMPLEMENTATION_GUIDELINES.md#82-test-dimensions-and-state-transitions) and [protocol test guidelines](docs/protocol-implementation-guidelines.md#5-deterministic-protocol-tests). See the workflow for hang diagnostics. Source generator, registration and native AOT behavior require separate attention when changing discovery; see [native AOT format registration](docs/native-aot-format-registration.md). For storage changes, use disposable images and independent fixtures; see [implementation guidelines](IMPLEMENTATION_GUIDELINES.md) and format-specific notes in [docs](docs/).

### GitHub Actions

Both workflows validate PR updates and pushes to `LTRData.DiscUtils-initial`. Use a draft PR for automatic development-branch CI. Validate iteratively on your machine, then push related commits together. A newer revision cancels unfinished validation for the same PR or default branch. Each manual run has its own concurrency group. The tag-triggered package workflow has separate triggers.

Framework steps run sequentially on each runner. Expand the project groups in the failed step or open the job summary for counts and durations. After a successful build, remaining groups and artifact uploads run even when an earlier project fails. Cancellation stops further work. Restore, build and each framework group have 15, 20 and 15 minutes respectively. VSTest allows 300 seconds for testhost connection and requests a mini dump after a five-minute hang. Dump availability depends on the collector, host and remaining job time. Modern runtimes support managed hang collection. On Windows the VSTest collector has a native minidump path for desktop testhosts. [VSTest options](https://learn.microsoft.com/en-us/dotnet/core/tools/dotnet-test-vstest) · [Collector implementation](https://github.com/microsoft/vstest/blob/main/src/Microsoft.TestPlatform.Extensions.BlameDataCollector/HangDumperFactory.cs)

Download `test-results-<OS>-<arch>-<run>-<attempt>` for per-project TRX files (seven days). The diagnostic upload selects VSTest’s collector output and omits the TRX logger’s duplicate `In/` attachment copies. Available sequences, dumps and diagnostic logs are in `test-diagnostics-…` (two days). Manual dispatch can enable detailed VSTest logs. Use public test data only. Logs and memory dumps can contain paths, arguments and test data and are available to repository readers.

Check runner assignment and step timestamps before retrying. A macOS job with no runner and no executed steps provides no test result. Retry only the affected job, at most twice more on the same revision for a confirmed provisioning failure, then report the run URL and remaining gap. Investigate test assertions and testhost failures using the TRX, step log and available diagnostics before retrying.

In **Actions → CI macOS → Run workflow**, select a standard ARM64 (`macos-15`, `macos-26`) or Intel (`macos-15-intel`, `macos-26-intel`) image. Automatic jobs use `macos-15`. Treat each architecture as separate evidence. Manual dispatch becomes available once the workflow definition exists on the default branch.

### Whole-library NativeAOT and ILVerify validation

The independent [NativeAOT workflow](.github/workflows/native-aot-validation.yml)
roots all library projects and publishes a minimal application on net10.0 and
net11.0. It runs on PRs, default-branch pushes, weekly and on demand. The
[ILVerify workflow](.github/workflows/il-validation.yml) separately verifies
untrimmed implementation assemblies weekly, on demand and for changes to the
harness. Both preserve diagnostic logs and fail on findings or tool errors;
neither is a required merge check initially. The known iSCSI trimming
warnings are tracked in #121 and ILVerify classification in #123. Do not
suppress diagnostics merely to obtain a green check. A historical compiler
probe is isolated from ordinary publication. See the [validation harness
README](Tests/NativeAotValidation/README.md) for local commands, scope and
compiler-version considerations.

### External reference fixtures

Large independently generated storage fixtures are maintained separately in [LTRData/Test-Fixtures](https://github.com/LTRData/Test-Fixtures). For the existing NTFS fixture tests, point `DISCUTILS_DATASET` at the directory containing the provider folders (for example `/path/to/Test-Fixtures/dataset`). Check the current test resolver for additional supported forms and provider-specific options. Do not assume CI has this dataset.

The optional LVM2 image-pair tests use the separate `LVM-fixtures.md` fixture set. Set `DISCUTILS_LVM_FIXTURES` to the directory containing both `lvm-<layout>-1.raw` and `lvm-<layout>-2.raw` for each of `linear`, `raid0` and `raid1`. Run with `--filter FullyQualifiedName~LibraryTests.Lvm` to check discovery, ext4 labels, space counts against Linux `statfs` and the SHA-256 hashes of `payload.txt`. Without this variable, the synthetic mapping tests still run.

Keep reference images read-only; use disposable images for mutation and native checker workloads. Report fixture revision, manifest coverage, actual reference comparisons, missing or excluded images and optional native dependencies. Unconfigured optional fixtures may skip; a configured but invalid dataset or required listed file missing must not silently turn a failed qualification into a pass. Compare portable manifest keys independently of host path separators while keeping original filesystem paths for I/O.

### Corpus sets

`Tests/CorpusTests.Btrfs`, `.ExFat`, `.Ext4`, `.Fat`, `.Iso9660`, `.Lvm`, `.Ntfs`, `.Partitions`, `.ReFs`, `.SquashFs`, `.Udf` and `.Xfs` read a set of small images each, made with Linux, and compare every object with what Linux shows. The NTFS images are made and listed mostly with Windows, and the ReFS ones only with it, and compared with what Windows shows. The NTFS test opens the volumes with `HideHiddenFiles` and `HideSystemFiles` off, as Windows lists those files; the metafiles stay hidden. The ReFS test opens them with `ReplayLog` on, as Windows applies the log on every mount; the default leaves it out. `.Vhd`, `.Vhdx` and `.Vmdk` read disk images, and compare the virtual disk with what Windows shows, for VMDK with what was written (no VMware program has read that set). [Tests/CorpusTests](Tests/CorpusTests) has the shared part and its self-tests. CI has no sets: it runs the self-tests, and the format projects are skipped without a set. They need modern .NET, so they say nothing about net46 and net48.

The sets come from [DiscUtils/Test-Fixtures](https://github.com/DiscUtils/Test-Fixtures): the manifests are in Git, and the listings and images are release files. In a checkout, `python tools/corpus/common/fetch.py squashfs` downloads those of one format beside its manifests. Its `docs/using-the-sets.md` says what a reader has to do with a fixture, and `Guide.cs` follows it.

| Variable | Meaning |
| --- | --- |
| `DISCUTILS_DATASET` | A checkout of Test-Fixtures that has the sets in `images/<format>`. |
| `DISCUTILS_CORPUS` | A folder with a subfolder for each format. It goes before `DISCUTILS_DATASET`. |
| `DISCUTILS_CORPUS_<FORMAT>` | The folder with one format's manifests, for example `DISCUTILS_CORPUS_EXT4`. It goes before both. |
| `DISCUTILS_CORPUS_<FORMAT>_IMAGES` | The folder with the listings and images, when they are not beside the manifests. |
| `DISCUTILS_CORPUS_ONLY` | Only these fixtures, separated by `;`. |
| `DISCUTILS_CORPUS_REPORT` | A folder for the report. `<format>/<framework>` in it gets `summary.md`, `results.tsv` with each case, `measures.tsv` with the time by the clock and of the processor and the most memory at once of each disk, and `differences/`. |
| `DISCUTILS_CORPUS_BASELINE` | `write`: write the lists of known failures from this run instead of comparing with them. |
| `DISCUTILS_CORPUS_KNOWN_HANGS` | `run`: read also what `known-hangs.tsv` lists. |

```sh
dotnet test Tests/CorpusTests.SquashFs/CorpusTests.SquashFs.csproj -c Release -f net10.0
```

#### The tests

| Test | What it does |
| --- | --- |
| `Fixture` | Reads a disk from front to back and compares it with its listing. |
| `ReadsInOtherOrders` | Reads the files that were right again, in other orders. |
| `GivesUsedAndFreeSpace` | Compares the space of the volume. Btrfs, exFAT, ext4, FAT, NTFS, ReFS and XFS have it. |
| `SetIsComplete` | Every file that a manifest of the set names is there. |
| `KnownFailuresAreCurrent` | The lists name only fixtures that the set has. |
| `ListingsPassAsTheirOwnReading` | Each listing, given as the reader's answer, is right. It tests the comparison, and not DiscUtils. |
| `DetectionFindsTheTable` | Partition tables only: DiscUtils finds the kind of table without being told. Its list is `known-detection-failures.tsv`. |

The first three are theories with a row per fixture. Each row opens the disk anew and does all of its work itself, so that it can be run and debugged alone. They are classes of their own, as xunit runs classes at the same time. A small image is taken whole into memory, and a large one is read through its file. Large fixtures are read one at a time.

#### Known failures

What DiscUtils does not pass yet is in the lists of each project. `known-failures.tsv` has a row for each case that is wrong, and one with `-` for what is wrong on a disk outside its cases. A row is compared by its verdict, its kinds of difference (such as `size` or `missing`) and the number of objects that differ. More or fewer of these fail the test, and so does a case that is right now. What does not show: another wrong value of the same kind at the same number of objects. The report has the values, so compare `differences/` before and after a change.

A change that fixes cases therefore updates the list: run the set with `DISCUTILS_CORPUS_BASELINE=write`, and review the diff of the file. Write it on Windows and with one framework (`-f`). With `DISCUTILS_CORPUS_ONLY` only the lines of those fixtures change.

The last column, the reason, says what DiscUtils does wrong, for people. It is optional, no test reads it, and many rows have none. A written list keeps it. On a row that changed it is marked `[before: ...]` with what the row said before: review it and take the mark away.

#### What counts as right

- In a long chain of folders that have nothing but the next one, far down only some are asked for (`Observation.NextBelow`). DiscUtils looks up each path from the root, so all of them would take many minutes. The paths of those that are asked for go through the others, which are not missing.
- Folders of cases that were taken out (`no_case` in the manifest) are read, and not compared.
- A time without a `Z` in the listing is local, zone not recorded: the clock reading as stored has to come back, from a `DateTime` of the kind `Unspecified` or `Local`. One that is given as UTC or shifted by an offset is wrong. Where the machine has no offset from UTC, `Local` cannot be told from UTC and counts as wrong: give `Unspecified`.
- An empty string as label says that there is none, unless the right label is empty.
- A name, link target or label that is not valid UTF-8 is compared by its bytes (`name_raw`, `target_raw`, `label_raw`): a string is right when it goes back to them in the encoding that the reader was told to use or uses by default (`NameEncoding` and `LabelEncoding` of the format), and one with replacement characters is wrong. Where the bytes are valid UTF-8 the text itself has to be right.
- A case can have further right answers (`also`), and the reader is held to the one that it is closest to.
- Where the manifest says `may_refuse`, an error when the disk opens is right too: the other cases are then not tested, and the other theories are skipped with the reason.

#### Limits of time and memory

- Any disk: a reader that does not get on for some time, or does not end in all, fails with "took too long" (`ReaderLimits`). It is not repeated.
- A broken disk also has a time and a memory limit in its manifest, else 10 s, 1 s per 100 MiB of the stored image, and 256 MiB, with more time where its listing is large. A reader that passes one is wrong. The row is first repeated alone (`Alone.cs`), so that none is blamed for what another one took.
- Any other disk has the memory limit in `Observation.cs`.
- On Windows these times are processor time of the thread that reads, so that other work on the computer does not count. By the clock a reader has four times as long, which ends one that only waits. On other systems the clock counts.
- The heap of a test process is held to 8 GiB (`CorpusTests.Format.props`). When that is reached, the row is repeated alone. Count with that much for each project that runs at the same time.

The times assume a machine about as fast as the one that the lists were made on. There is no setting for them: on a slow machine run one project at a time, and if that is not enough, raise them in `ReaderLimits`, `OtherOrders.cs` and `Fixture.cs`. Under a debugger none holds. Leave out `--blame-hang-timeout`: a shorter time than the whole set takes can end the run while its tests still go on.

Memory is measured as what the thread of the reader allocates between two signs that it gets on, such as an operation or a piece of a file. That is the reader's own and the same in each run, unlike the memory of the process, in which several disks are read. It finds a single allocation that is far too large, or a loop that fills a list, and not memory that grows slowly over many files, memory that is allocated outside the garbage collector, or what other threads of the reader take. What is over the limit is a failure of the kind `memory`. So is an `OutOfMemoryException`. A loop that allocates and reads the image is ended at the limit. One that never reads the image is not stopped until the time is up, or even then: list it in `known-hangs.tsv`.

#### Reading in other orders

`ReadsInOtherOrders` finds the files that are right from front to back, opens the volume anew and reads them again: backwards, in shuffled blocks of an odd size, in turns with another file, and at the end. The bytes are put back in their places and hashed by the same rules. Its known failures are in `known-order-failures.tsv`, with the fixture, the path and the kinds: `order` for content that differs, `end` for a read at the end that gives something, `past-end` for one that begins after it, `memory`, and `open` where the volume did not open again. A row is skipped, with the reason, when the fixture has no file to read again, or when the time was up before the last file: 30 s, or a broken disk's limit. A known failure that was not reached then is not taken for fixed. A line whose file is not read again any more fails its row. Of a large file only samples around the edges of its holes and in its data are read, and of files with the same content only some. The report has `orders.tsv`. `OtherOrders.cs` has the patterns.

#### Objects that hang or crash

Some objects make DiscUtils hang, or crash with a stack overflow, which would end the run. `known-hangs.tsv` of a project lists them: the fixture, the path (or `volume` where the disk cannot even be opened), `hang` or `crash`, and what DiscUtils does. They are not touched, and everything else on the disk is read and judged. The `Fixture` row of such a disk is skipped when all else is as the lists say, and fails otherwise. It names the object, what DiscUtils does, and the cases that could not be judged, which are `not-tested` in `results.tsv`. A case of the whole volume is among them only when no other case is about the object. To fix one, run its disk with `DISCUTILS_CORPUS_KNOWN_HANGS=run` and `DISCUTILS_CORPUS_ONLY`, under a debugger if you like, as no time limit holds there. Once it is fixed, delete the line. A run without that variable does not notice that DiscUtils no longer hangs, only the run with it fails then. A line whose fixture or object does not exist always fails. Name the object itself, and a folder or `volume` only when the hang is there: all below it is left out too.

A new hang fails its row with "took too long", the operation and the path: when the reader does not get on for some time, or does not end in all (`ReaderLimits`). Its thread is given up. It ends at its next read of the image, and when it never reads again it goes on in the background until the run ends, and takes a processor and the memory of its disk until then. When a few are stuck at the same time, the rows that are left fail at once with "too many stuck readings". A new stack overflow ends the whole run, which .NET cannot prevent, and the console then has the stack. `reading-now-<format>.txt` beside the test assembly has a line for each disk that is read at the time, with the operation and the path. It is deleted when a run ends normally, so after a crash it says where to look, and the next run keeps it as `reading-now-<format>.last.txt`.

#### VHD, VHDX and VMDK

In the sets of VHD, VHDX and VMDK the container itself is under test (`ContainerFormat.cs`), and the listing has ranges of the virtual disk in the place of objects. What is compared is the size, the sector size, the files of the chain of parents (none where the listing has no `parent_chain`), and each range by its hash, as if it were a file: its path in the lists and reports is `[start, length]`. A large range of zeros is read at its ends and at some places between. Where a read has to fail, sectors all over the range are tried, and each has to fail. Where a case lets a lenient reader give data for a range that has to fail, and the reader gives some, the ranges that the case names are read and compared. Every case is about the whole disk, so all cases of a fixture have the same verdict. In `ReadsInOtherOrders` neighbours are also read as one piece, in shuffled blocks that go across their borders. DiscUtils opens the files by their path, as it looks for parents itself: each row has a folder with an empty file at each place, and what is read there is the stored image (`PlacedFiles.cs`). No image is attached to the machine.

A disk can name its parent by nothing but a full path, which is not that of the machine that reads it. The manifest then says in `full_path` what the path is, where the image has it and for which file it stands, and the fixture has two rows (`FullPaths.cs`). In the row with the fixture's name the reader gets the path of a temporary folder in the place of the one in the image: the folder's name is filled up so that the two are equally long, and the bytes are replaced in what is read, not in the file. It is skipped outside Windows where the format holds only paths of Windows, and fails with a message where the temporary folder is too long, or has characters that the image cannot hold (a VMDK: only ASCII). In the row with `+finder` behind the name the image stays as it is, and the reader gets the disk from a file system that has the files at their places and the parent at that full path; a failure shows the paths that were asked for. It opens with the disk's constructor, as `VirtualDisk.OpenDisk()` puts a separator before every path, also before one of Windows. A child with a path of Windows lies at the root of that file system, so that row does not show a reader that puts the child's folder before the path; the other row does. The two rows have their own lines in the lists of known failures.

#### Used and free space

`GivesUsedAndFreeSpace` compares the used and free space of the whole volume with what the original driver said: `space` in the first line of the listing, with `by` for the system, and in a set without that field Linux' statfs(). No size of a single file is compared. Its known failures are in `known-space-failures.tsv`, with `used` or `free` and `too-high by` or `too-low by` a number of bytes, or `wrong:` and the number between two right values, or with `volume` and `throws`, `not-given`, or `no-rule` where the listing does not say what is right. On each volume that is judged the two together must go into the size, else `size` is `exceeded`. A volume whose journal still has to be applied is judged too, but its fault begins with `journal:`, and with `orphans:` where files that were being deleted or cut wait for that: these are no faults of the count. The report has `space.tsv`, where the verdict is `journal` or `orphans` then. Only a volume that has to open, that Linux read without an error and whose cases are all of class VAL is judged, and a row is skipped with its reason otherwise. What is right is in `SpaceOf` of each format:

- FAT: used and free space exactly, as both are a count of entries in the table. The numbers are those of Windows where it opens the disk, but not for `fat-val-chain-001`: Windows reads that FAT16 as a FAT12 and counts wrongly.
- exFAT: used and free space exactly, as both are a count of bits in the bitmap. The numbers are those of Windows where it opens the disk.
- ext4: free space exactly, as the sum of the groups' counts, all of it, without the superuser's reserve, or as what Linux gives a user, which is a little less. Used space exactly, with the metadata that Linux takes from the size or without it. `space.tsv` says which of these the reader gives.
- XFS: both between two bounds, as the format has several counts: at most the groups' free blocks with the free lists and the free space trees, which is also what an up to date superblock says, and at least the groups' free blocks alone or what Linux says, which holds some back.
- btrfs: used space exactly, either Linux' number, with all copies in units of the data's copies, or the superblock's, which counts each byte once and is what `btrfs filesystem show` prints. Free space at most what Linux calls free, as how much fits depends on the chunks that are still to be made. A volume is skipped where Linux adds a reserve that it estimates, or takes all block groups as full.
- NTFS: used and free space exactly, as both are a count of bits in the bitmap. The numbers are those of Windows.
- ReFS: used space exactly, and free space exactly, with what the running driver keeps back or without it. The numbers are those of Windows, which counts clusters that files reserved, and that lie nowhere yet, as used.
- ISO 9660, SquashFS and UDF: nothing, as DiscUtils says that it does not give the space. LVM, partition tables, VHD, VHDX and VMDK have no such number.

#### Other systems

The lists were made on Windows, and the sets have not been tried on Linux or macOS. Names with a backslash, and folders where case matters, can read differently there. Only Windows can write the lists.

#### Adding a format

1. Make `Tests/CorpusTests.<Format>/CorpusTests.<Format>.csproj` from another project's: it imports `CorpusTests.Format.props` and refers to the library. Add it to the solution beside the others.
2. Add `<Format>Format.cs`, a class over `FileSystemFormat`, `CorpusFormat` or, for a disk image, `ContainerFormat`. It opens the volume (`Opening`), and says which fields DiscUtils cannot give (`GapsOf`) and, where there is one, what space is right (`SpaceOf`).
3. Add `<Format>CorpusTest.cs` with the test classes of another format and the format's name in each attribute. It is the name of the set's folder, and of its variable.
4. Run it with `DISCUTILS_CORPUS_BASELINE=write`, and go through the lists. An object that hangs goes into `known-hangs.tsv` first.

### Baseline and hosted verification

For shared-library or large integration changes, record the baseline revision, preserve individual test outcomes and run affected modern and legacy targets. Verify all relevant target-framework builds; a modern build is not evidence that the desktop or .NET Standard targets compile. On Linux, suitable Mono-based execution may supplement desktop verification; record the actual runtime and selection, and do not claim Windows-native coverage from it. Compare published API metadata and representative precompiled consumers when changing shared APIs.

Distinguish product failures from runner acquisition, approval, testhost startup and dependency failures. A queued or unexecuted job is not a passing test. Inspect actual logs and failed assertions before retrying; do not weaken tests or change target declarations to obtain green CI. Preserve local working files and linked build outputs when redirecting build artifacts or cleaning intermediates.

### Cross-target consumer checks

When public or protected contracts vary by target, including conditional types, interface members and extension methods, check two independent cases. First compare the base and proposed assemblies for the same target using metadata and a caller compiled against the base. Also check that a consumer built for an older target works when a host selects another compatible asset of the **same package version**.

- Pick a representative pair for each affected difference, for example a `netstandard2.0` library in a `net11.0` application or a `net46` library in a `net48` application. Inspect the selected reference and runtime assets.
- Compile a small caller or external interface implementation once against the older target. Run that unchanged binary with the matching asset as a control and with the asset selected by the newer host. Verify the assembly actually loaded, type loading, member resolution and behavior, including dispatch where relevant.
- Separately compile representative source on affected targets to check overload resolution and extension ambiguity. Compare failures against the base under the same conditions. Record the targets, runtime, selected assets, results and any checks that could not be run.

### Compiler, analyzer and style verification

For code changes, inspect build output for affected library, utility and test projects on the relevant frameworks, not only test pass/fail summaries. Ensure compilation actually occurred; an incremental no-op build is not evidence that changed code is diagnostic-free. Compare baseline and changed builds under equivalent SDK, framework, configuration and analyzer settings when needed, recording diagnostic IDs, locations and causes rather than total counts alone. Fix newly introduced or newly exposed diagnostics attributable to the change (including consumers); report unavoidable residual warnings and pre-existing warnings separately. There is no requirement to clean unrelated historical diagnostics as part of a focused PR.

Follow [.editorconfig](.editorconfig) even for style rules configured as suggestions or silent. Review changed C# code for style and documentation; use a scoped editor/analyzer/formatter check where feasible, not an unrestricted solution-wide rewrite. A clean compiler log is not proof of style compliance or complete documentation: [Directory.Build.props](Directory.Build.props) currently enables XML documentation generation but suppresses CS1591 and CS0649. Preserve existing severity settings unless changing them is explicitly in scope. [LibraryTests.csproj](Tests/LibraryTests/LibraryTests.csproj) enables nullable analysis; verify test fixtures and helpers as well as production code. Do not disable nullable analysis or introduce suppressions merely to hide new warnings. See [code quality requirements](IMPLEMENTATION_GUIDELINES.md#code-style-documentation-and-diagnostic-hygiene).

## Outputs and packages

Build output paths and package generation are defined in the shared MSBuild props/targets, including `LocalNuGetPath` when configured. Release library builds generate packages with the LTRData.DiscUtils prefix. The [publish workflow](.github/workflows/publish-nuget.yml) is the authoritative automation entry point; building packages does not authorize publishing, signing policy changes or release tags.

Report the SDK, OS, configuration, target framework, exact commands and skipped tests. Compilation alone does not demonstrate format interoperability, crash durability or actual mounted behavior.
