# Implementation guidelines for filesystems and virtual disk formats

This guide is for contributors, including AI coding agents, adding or substantially extending a storage format in LTRData.DiscUtils. Its purpose is to avoid rediscovering the architecture and to make implementations usable by existing DiscUtils consumers, not merely by a format-specific example application.

The shared requirements for streams, transformations, correctness, untrusted input, compatibility, testing and review (sections 5–10 as applicable) also govern changes to existing implementations, including incremental bug fixes, optimizations and refactoring in all libraries. For network protocols and transports, use the additional [protocol implementation guidelines](docs/protocol-implementation-guidelines.md). The format-specific checklists in sections 3–4 apply only where relevant.

Use the current checkout of this fork as the authority for API signatures and behavior. Older versions of DiscUtils, external examples and existing legacy implementations may not reflect the preferred design. Use the references below as starting points, not as code to copy indiscriminately.

**Required** items are integration and correctness expectations for the capabilities undertaken. **Recommended** items should be implemented when applicable or explicitly accounted for in the proposal. A useful read-only implementation is welcome; creation, modification, recovery and optional interfaces can be separate contributions. Do not claim unsupported capabilities.

## 1. Before implementing

1. Identify the format specification, versions, variants, incompatible features, and representative independent implementations or tools. Record authoritative references and licensing/provenance for any reused material.
2. Check existing issues, pull requests and format packages for overlapping work. Distinguish an ordinary filesystem, an archive filesystem view, a virtual disk, and a volume/partition mapping layer.
3. State the intended capabilities: read, create, modify existing, metadata, sparse/allocation mapping, compression/encryption, multi-device or parent layers, recovery and async I/O as relevant. Identify features outside scope and how they will be detected.
4. Read the applicable shared contracts and one or two reference implementations below before adding new abstractions. Explain any proposed change to shared APIs separately; avoid unrelated refactoring.
5. Plan independent fixtures, malformed input tests, integration through generic APIs and target-framework validation before writing the parser.

## 2. Repository and architecture map

| Area | Starting point |
| --- | --- |
| Common filesystem and disk contracts, volume and partition discovery | [DiscUtils.Core](Library/DiscUtils.Core) |
| Generic directory-entry, file and directory model | [Core/Vfs](Library/DiscUtils.Core/Vfs) |
| Sparse streams, buffers, binary parsing, stream composition | [DiscUtils.Streams](Library/DiscUtils.Streams) |
| Read-only Unix filesystems and extent mapping | [Ext](Library/DiscUtils.Ext), [XFS](Library/DiscUtils.Xfs), [Btrfs](Library/DiscUtils.Btrfs) |
| Writable filesystems | [FAT](Library/DiscUtils.Fat), [exFAT](Library/DiscUtils.ExFat), [NTFS](Library/DiscUtils.Ntfs) |
| Read-only filesystem with a separate image builder | [SquashFS](Library/DiscUtils.SquashFs), [ISO 9660](Library/DiscUtils.Iso9660) |
| Archive-backed filesystem views | [VirtualFileSystem](Library/DiscUtils.VirtualFileSystem) |
| Relatively simple fixed/dynamic virtual disks | [VDI](Library/DiscUtils.Vdi) |
| Virtual disks with parent chains, sparse content and creation | [VHD](Library/DiscUtils.Vhd), [VHDX](Library/DiscUtils.Vhdx), [VMDK](Library/DiscUtils.Vmdk) |
| Shared and format-specific tests | [LibraryTests](Tests/LibraryTests), [RegistrationTests](Tests/RegistrationTests), [NativeAotSmoke](Tests/NativeAotSmoke) |

A typical composition is:

    backing stream(s) -> VirtualDisk.Content -> partition/volume stream
                      -> DiscFileSystem -> OpenFile -> SparseStream

A filesystem normally receives a stream starting at the filesystem itself, not a whole partitioned disk. A virtual disk exposes logical sector content, not the bytes of its container headers. Partition and volume discovery belong to their existing layers. Keep the layers independently usable and composable; do not introduce host filesystem or OS-mount dependencies into format readers.

## 3. Filesystem implementations

### 3.1 Common object model (required)

Start with [IFileSystem](Library/DiscUtils.Core/IFileSystem.cs) and [DiscFileSystem](Library/DiscUtils.Core/DiscFileSystem.cs). Use DiscUtils file and directory information objects (DiscFileInfo, DiscDirectoryInfo, DiscFileSystemInfo), not host filesystem equivalents or a parallel public object model.

For a filesystem with a directory-entry/inode-style model, prefer evaluating the existing VFS infrastructure first:

- A public format-specific filesystem derived from VfsFileSystemFacade, forwarding applicable optional interfaces to the implementation.
- An internal VfsFileSystem or VfsReadOnlyFileSystem with the appropriate directory-entry, file, directory and context types.
- VfsDirEntry, IVfsFile, IVfsDirectory and, where appropriate, IVfsSymlink and IVfsFileWithStreams.

Ext is a useful starting point for this arrangement. Direct derivation from DiscFileSystem or ReadOnlyDiscFileSystem is also appropriate when the format is a poor fit for the VFS model; FAT is an example of a direct implementation. Do not introduce a new VFS abstraction solely for one format.

### 3.2 Basic filesystem behavior (required)

Implement and test the applicable common contract, not just a custom list/extract API:

- Root and nested directory navigation, existence checks, file/directory distinction, file information, file length, attributes and opening files using the common FileMode/FileAccess semantics.
- Lazy enumeration of files, directories and mixed entries, including search patterns and recursion. Prefer the existing shared path and wildcard logic where suitable. Respect the on-disk case sensitivity and name/encoding rules; do not use host path semantics.
- UTC creation, access and modification times as available; distinguish absent or unrepresentable metadata from genuine values and document any necessary fallback. Reuse base-class conversions and format-specific time utilities.
- FriendlyName, volume label and volume identity where meaningful; Size, UsedSpace and AvailableSpace in bytes. Implement reliable space accounting when possible. If used/free accounting is not supported, report SupportsUsedAvailableSpace accordingly rather than returning fictitious totals.
- Return SparseStream from OpenFile and stream content on demand. Support seek, partial reads, EOF, and independent file handles. Use the target filesystem's semantics for symlinks and hard links, including cycle handling and resolution relative to the image, never the host.
- Set CanWrite according to actual implementation and stream access. A read-only open must not modify the source, even if the supplied stream is writable. Unsupported mutations must fail explicitly.
- Implement or document relevant options and FileSystemParameters, including name encoding where applicable. Make ownership and disposal behavior explicit.

### 3.3 Optional standard interfaces (recommended when semantically applicable)

Assess these interfaces individually. Consumers discover capabilities by interface checks, so implement them on the public filesystem object rather than only on an internal VFS class. Do not implement a capability with dummy values or blanket NotImplementedException stubs.

| Contract | Purpose / reference |
| --- | --- |
| [IUnixFileSystem](Library/DiscUtils.Core/IUnixFileSystem.cs) | UnixFileSystemInfo, UID/GID, permissions, file type and other representable Unix metadata. See Ext, Btrfs, XFS. |
| [IAllocationExtentsFileSystem](Library/DiscUtils.Core/IAllocationExtentsFileSystem.cs) | PathToExtents: physical allocation ranges in the underlying filesystem stream. See Btrfs and XFS for nontrivial allocation models. |
| [IClusterBasedFileSystem](Library/DiscUtils.Core/IClusterBasedFileSystem.cs) | Extends allocation extents with sector/cluster geometry, conversions, cluster ranges and allocated cluster counts. See Ext and FAT. |
| [IFileSystemWithClusterMap](Library/DiscUtils.Core/IFileSystemWithClusterMap.cs) | Full ClusterMap with allocation roles and associations. See NTFS. |
| [IDosFileSystem](Library/DiscUtils.Core/IDosFileSystem.cs) | DOS/Windows-style short names, standard information, file IDs and volume metadata. See FAT. |
| [IFileSystemWithAltStreams](Library/DiscUtils.Core/IFileSystemWithAltStreams.cs) | Named alternate data streams. |
| [IWindowsFileSystem](Library/DiscUtils.Core/IWindowsFileSystem.cs) | DOS metadata, alternate streams, security descriptors, reparse points and hard-link queries. See NTFS. |
| [IFileSystemWithEnumerationOptions](Library/DiscUtils.Core/IFileSystemWithEnumerationOptions.cs) | Framework-conditional EnumerationOptions overloads; respect the current contract and existing shared behavior. |

Allocation mapping is particularly valuable to forensic, disk cloning and storage-analysis applications. Implement it whenever the format offers a reliable mapping:

- PathToExtents reports byte positions in the underlying filesystem stream, not offsets in the logical file or physical offsets in an enclosing VHD.
- Dedicated allocation, logical file length and stored/compressed byte count are different concepts. Do not derive allocated cluster counts solely from logical length.
- Respect holes, unwritten extents, inline/resident data, compressed extents, shared blocks, fragmentation and multiple devices where applicable. Document representation and limitations. An empty extent set is not a substitute for an unknown mapping.
- Use the simpler allocation-extent interface if a meaningful global fixed-size cluster model cannot be exposed. Do not fabricate a sector/cluster model to satisfy an interface.

### 3.4 Creation, modification and recovery (when in scope)

Distinguish building a new filesystem from formatting a writable stream and from modifying existing filesystems. A builder may implement [IFileSystemBuilder](Library/DiscUtils.Core/IFileSystemBuilder.cs) where applicable, exposing its existing generic file/directory and metadata inputs. See the SquashFS builder. A builder does not imply writable reader support.

For writable filesystems, implement the relevant create, open, truncate, append, extend, overwrite, rename, delete, and metadata semantics. Validate allocation/free-space accounting, reuse of freed blocks, directory updates and persistence after reopening. Honor read-only flags and requested access on all mutation paths, including streams already returned to callers.

Treat dirty, journaled, hibernated or otherwise inconsistent volumes conservatively. Do not clear dirty flags, skip required recovery, or silently write back repaired metadata. Refuse unsafe operations; clearly distinguish in-memory recovery from persistent recovery. Persistent recovery must have explicit semantics, exclusive/offline access where required, and tested write ordering. See [NTFS journal durability](docs/ntfs-journal-replay-durability.md) for one format-specific example, not a universal algorithm.

### 3.5 Mutation ownership and failure recovery (required for writable operations)

Define what owns each allocation and when ownership transfers to published metadata. Validate access, ranges and incompatible representations before changing allocation or metadata. In particular, a writable open of an optimized or transformed file must not silently expose a raw representation that cannot safely be modified as logical file data. Reject unsupported mutations or provide an explicitly documented stored-representation access path.

For each multi-step mutation, identify the authoritative representation, completed progress, dirty metadata and recoverable versus indeterminate failure boundaries. Compensate only reservations known to be private and not transferred; do not free storage whose ownership is uncertain. Keep logical length, initialized length, physical allocation and cached accounting consistent. Prepare replacement representations privately where appropriate; do not discard the old representation before the new one is established. Validate allocation bitmaps and mappings independently in tests.

When a structural failure leaves consistency indeterminate, prefer explicit containment over speculative repair or continuing ordinary operations against uncertain state. Where a mount-local fault mechanism is used, guard cached and retained views as well as backing I/O, preserve the first failure and any cleanup failures, and still attempt independent resource release without publishing further changes. Do not close borrowed resources. Document the actual recovery boundary rather than promising universal rollback, atomicity or power-loss safety.

The NTFS design notes in [docs](docs/) provide examples of operation context, structural fault containment, allocation ownership and representation transitions. Apply the invariants to the actual format rather than copying NTFS-specific mechanisms.

## 4. Virtual disk / image container implementations

### 4.1 Class responsibilities (required)

Start with [VirtualDisk](Library/DiscUtils.Core/VirtualDisk.cs), [VirtualDiskLayer](Library/DiscUtils.Core/VirtualDiskLayer.cs), [VirtualDiskExtent](Library/DiscUtils.Core/VirtualDiskExtent.cs), and [VirtualDiskFactory](Library/DiscUtils.Core/Internal/VirtualDiskFactory.cs).

Follow the separation used by VDI, VHD and VHDX where appropriate:

| Typical class | Responsibility |
| --- | --- |
| Disk : VirtualDisk | Complete logical disk, capacity, logical sector size, geometry, disk type/parameters, Content, Layers and differencing creation where supported. |
| DiskImageFile : VirtualDiskLayer | One image layer, metadata, sparse/parent information, backing extents and OpenContent(parent, ownsParent). |
| ContentStream / DiskStream : SparseStream or MappedStream | Translate logical disk byte offsets to the underlying image data; implement allocation, zero/parent behavior and I/O. |
| DiskFactory : VirtualDiskFactory | Format/extension registration, supported variants, generic open/create, layer opening and advertised type information. |
| DiskBuilder : DiskImageBuilder | Optional conversion/build path from logical source content to a new image representation. |

These are responsibilities, not mandatory filenames or class counts. A format with several extent files may require additional classes.

Expose logical disk content through the common disk APIs so partition detection, VolumeManager and filesystem readers work without format-specific knowledge. Capacity is the logical byte length; BlockSize is the logical sector size, not the container allocation block size. Support appropriate non-512-byte sectors; distinguish logical sectors, physical sectors, allocation units and file-offset units. Derive or report geometry according to actual format semantics.

Use FileLocator and existing stream-based entry points rather than requiring host file paths. Where a format needs companion files or parent layers, document restrictions of the single-stream API. Honor FileAccess, supported variants, and ownership of backing streams and supplied parents. Opening an existing image must not create or truncate it on a failed probe.

### 4.2 Sparse data, parent chains and writes

- Correctly distinguish stored data, implicit zeroes, explicit zero overrides and inherited parent data. An unallocated child block is not always zero. A zero operation on a child must not accidentally expose nonzero parent bytes.
- Validate the parent chain, identity, capacity, sector sizes and layout compatibility. Reject missing, mismatched, cyclic or unsupported chains; do not silently substitute an empty parent.
- Keep parents read-only during child writes. Merge, resize, differencing creation and physical space reclamation are independent features, not implicit consequences of write support.
- Support reads and writes across allocation boundaries, partial sectors where the stream API permits, and correct read-modify-write of neighboring data. Never expose stale data from newly allocated blocks.
- Implement allocation metadata updates and ordering so a reopened image sees the correct data. Do not advertise crash consistency or durability beyond tested guarantees.
- Where supported, expose Clear/ClearAsync with efficient zeroing/deallocation, respecting the sparse stream contract, position, range, parent inheritance and format-specific durability constraints. Physical allocation reclamation is optional.

## 5. Streams, binary parsing and performance

### 5.1 Shared infrastructure (required)

Read [SparseStream](Library/DiscUtils.Streams/SparseStream.cs) before implementing a content stream. Use [MappedStream](Library/DiscUtils.Streams/MappedStream.cs) when its physical mapping contract is applicable. Review the buffer abstraction ([IBuffer](Library/DiscUtils.Streams/Buffer/IBuffer.cs), Buffer, BufferStream, IMappedBuffer) and existing SubStream, ZeroStream, SparseMemoryStream, AligningStream, Block helpers and stream wrappers.

Use [NonSparseStream](Library/DiscUtils.Streams/NonSparseStream.cs) for full logical coverage with a known length. Its default extent is a snapshot per access, including one zero-length extent for an empty stream. Override memory-based async methods for real asynchronous I/O. Before removing a wrapper, check ownership, disposal guards and events, flush forwarding and explicit extent maps. Retain the read-only sparse base when its sealed write policy is required.

Keep coordinate systems distinct:

| API | Coordinates / meaning |
| --- | --- |
| SparseStream.Extents / GetExtentsInRange | Logical ranges backed by data in that stream's address space; holes read as zero. |
| MappedStream.MapContent | Mapping of a logical range to underlying storage according to the mapped-stream contract. |
| IAllocationExtentsFileSystem.PathToExtents | Physical byte ranges in the stream on which the filesystem is opened. |
| PathToClusters | Dedicated cluster ranges in the filesystem's own allocation model. |

Report sparse extents conservatively and accurately, including inherited data where relevant. Reuse [StreamExtent](Library/DiscUtils.Streams/StreamExtent.cs) for range operations. Prefer efficient range queries over scanning every allocation unit or filtering all extents on each request. Test callers that use extents to skip holes during sparse copying.

Honor Stream semantics: offset/count, Position, Length, seek origin, short reads, EOF, zero-length I/O, capabilities, disposal and errors. Do not assume a single Read fills a buffer. Use explicit Ownership.None / Ownership.Dispose conventions when appropriate. Avoid closing caller-owned streams on success or failure and release owned resources on failed construction.

### 5.2 Efficient I/O and parsing (recommended)

- Prefer Span<byte>/ReadOnlySpan<byte> for synchronous parsing and Memory<byte>/ReadOnlyMemory<byte> for asynchronous I/O. Use current stream compatibility bases and avoid unnecessary copies between array, span and memory overloads.
- Use existing [StreamUtilities](Library/DiscUtils.Streams/Util/StreamUtilities.cs) (ReadExactly, ReadMaximum, ReadStruct and async equivalents), endian, encoding and math utilities. Consider [IByteArraySerializable](Library/DiscUtils.Streams/IByteArraySerializable.cs) for structured on-disk records. Account for byte order, field width and on-disk packing explicitly.
- Use 64-bit offsets and sizes, checked conversions/arithmetic where input can overflow, bounded stack allocations, and pooled/reusable buffers for hot paths where beneficial. Clear bytes when required for correctness or confidentiality. Never expose uninitialized or stale buffers.
- Avoid reading whole disks, files, or unbounded metadata tables into memory. Parse lazily or in bounded blocks, cache only when useful, and permit large/sparse images on 32-bit and 64-bit runtimes.
- Review existing compression code in [Core/Compression](Library/DiscUtils.Core/Compression), stream utilities and format-specific codec dependencies before implementing another codec. Document dependency/platform restrictions.

### 5.3 Async, concurrency and flushing (required where applicable)

Implement real asynchronous content reads/writes where backing storage supports them, especially for virtual disk and file content hot paths. Support Memory-based async overloads, CancellationToken propagation, and equivalent observable sync/async semantics. Validate operation entry and honor pre-cancellation before storage preparation; valid empty operations should not cause allocation or representation changes. Test actual suspension and token forwarding, not merely an already-completed Task. Advance public cursors according to successful completion and document any completed internal progress that can survive failure or cancellation. Do not abandon dependent cleanup or metadata publication after a protected step has completed merely because cancellation arrived late. Do not use Task.Run or synchronous I/O disguised as async merely to satisfy a signature; document unavoidable synchronous fallback paths.

When changing an operation, inspect its equivalent synchronous/asynchronous implementations, overloads, framework-specific branches, optimized/fallback paths and wrappers/facades. Compare their validation, state transitions, counters and resets, loop progress, offsets, returned counts, error classification, retries, cleanup, ownership and durability. I/O scheduling and cancellation may differ intentionally; the logical contract and supported behavior should not. Prefer shared deterministic calculations, validators and state-transition helpers where practical, while keeping genuine synchronous and asynchronous I/O. Avoid introducing sync-over-async, async-over-sync or unrelated large refactoring just to remove duplication. Test equivalent scenarios through each affected entry point, including failures and forwarding. For defects, check whether a counterpart contains the same or a related defect; explain any intentional difference or out-of-scope finding.

Never advertise IsThreadSafe unless shared stream position, metadata, caches and enumeration/stream lifetime are protected across all relevant operations. Independent handles must not corrupt each other's state. Review SparseStream.Synchronized and VirtualDisk.AsSynchronized; wrapping one shared cursor does not make a larger multi-step filesystem operation atomic. Design for safe positioned I/O or coordinated access without excessive locking. Document the concurrency contract.

Writable streams and wrappers must propagate Flush(), FlushAsync and [SparseStream.Flush(bool flushToDisk)](Library/DiscUtils.Streams/SparseStream.cs) through all relevant layers, using existing helpers such as FlushWrappedStream. Distinguish ordinary buffer flush from a stronger durability request; the backing storage must actually support the latter to make a durable-write guarantee. Test propagation and any metadata/data ordering that the format relies upon.

### 5.4 Compression, hashing and other data transformations

Use one common implementation per algorithm wherever practical, including compression/decompression, checksums, hashing and cryptographic transformations. Keep format-specific framing, chunk layout, metadata and stream adaptation separate from the algorithm. A genuine format variant or incompatible historical contract may justify a distinct implementation; explain why shared policy or entry points are insufficient.

Follow modern .NET API conventions:

- Prefer stateless, thread-safe static convenience methods with documented defaults for operations that do not require retained state. Provide explicit per-call settings or configurable instances when useful. Static methods must not depend on mutable shared instance settings; use operation-local state or safely initialized immutable tables. Concurrent calls with independent buffers must not interfere.
- Keep configurable or incremental instance state isolated. Document instance concurrency, ownership and disposal requirements; thread safety of static methods does not imply thread safety of streams, incremental instances or caller-owned buffers. Shared default instances must not allow one consumer's configuration to affect another. Use immutable shared instances or independent configurable instances as appropriate.
- Preserve existing public and protected entry points, constructors, virtual slots and meaningful configuration behavior. A static-to-instance change or an optional-parameter replacement for a parameterless constructor breaks existing binaries. Keep compatibility entry points forwarding to a common core; do not silently ignore formerly effective settings.
- Distinguish specification-conforming behavior, actual native interoperability and historical library behavior. Where Windows and a specification disagree, prefer Windows-compatible behavior for ordinary Windows-created data, with explicitly selectable strict behavior where meaningful. Establish the compatibility of existing defaults before changing them. Do not assume a new native-compatible mode exactly matches the historical implementation. Encoding policy and decoding tolerance are independent concerns.
- Define success, consumed/written counts, output bounds, partial final blocks, padding, malformed/truncated input and unsupported variants. A format reader must validate the decoder result and required output length rather than accepting partially decoded output as success. Do not invent semantics for unknown representations or substitute zeros for undecodable data.

Qualify shared algorithm changes through existing consumers as well as new formats. Compare against authoritative specifications and independent native/reference vectors, including behavior at exact output boundaries. Test concurrent static operations, explicit mode isolation, independence from mutable instance settings, legacy entry points and representative precompiled consumers when changing existing APIs.

### 5.5 Shared helpers and compatibility code

Review support code separately from the format or protocol logic. Group new and changed helpers by operation.

1. Search for equivalent behavior, including different names and inline code. For example, look for `IsPow2`, `IsPowerOfTwo` and the equivalent bit test. Check [Streams utilities](Library/DiscUtils.Streams/Util), [compatibility code](Library/DiscUtils.Streams/Compatibility), [Core internals](Library/DiscUtils.Core/Internal), sibling projects and the rest of the diff. Check accessibility and the dependency versions and assets actually referenced by the project, including `LTRData.Extensions` where applicable. Distinguish APIs available to the PR from those added later.
2. Compare the contracts at the call sites. Check relevant boundaries such as zero, signedness, overflow, whether a logarithm requires an exact power of two, byte order, field width, text casing, short reads and exceptions. For conditional overloads and extensions, check which member the compiler selects on each distinct path. An integer literal can select a different write width on another target. Verify the bytes touched, including adjacent fields, before subsequent writes can mask a difference.
3. Reuse an equivalent accessible implementation. Prefer a small adapter for a local policy difference. If separate code is warranted, identify the specific semantic, dependency or performance constraint and the evidence for it. Avoid adding a public API or a dependency between format projects just to share a few lines.

## 6. Untrusted input and failure policy (required)

Treat every field in an image as untrusted, even if the format is usually used on local disks. Validate magic, versions, feature flags, checksums where required, table lengths, offsets, block sizes, counts, bounds and cross-references before using them. Bound traversal of trees, chains, symlinks and decompression; detect cycles and non-progress. Prevent unchecked arithmetic, oversized allocations, reads outside the intended stream and excessive recursion/work from malformed inputs.

Detection is a lightweight, non-mutating probe. Return no match for ordinary unrelated or too-short streams; avoid hiding unrelated I/O failures. Opening performs deeper validation. Reject unknown incompatible features and unsupported write-critical features before exposing unsafe operations. Distinguish a corrupt/truncated image, an unsupported format feature, an access failure and an invalid caller argument using appropriate existing exception conventions. Never silently return zero data or an incomplete directory because parsing failed.

Do not execute external programs, mount filesystems, or follow arbitrary host paths or network locations based on image metadata. Formats with parents, external extents or companion files should use the existing FileLocator abstraction and caller-authorized resolution policy; document the trust boundary and do not allow image metadata to bypass it. Explicitly requested external fixtures/tools belong in tests, not normal format parsing.

## 7. Discovery, packaging and compatibility (required)

- Use a focused Library/DiscUtils.<Format> project and the DiscUtils.<Format> namespace for a new independently consumable format. Inherit shared build/package settings; NuGet package IDs use LTRData.DiscUtils.<Format>. Update [DiscUtils.slnx](DiscUtils.slnx) and appropriate project references, including the relevant aggregate package(s).
- Filesystem discovery: implement a VfsFileSystemFactory with the VfsFileSystemFactory attribute and return appropriate VfsFileSystemInfo handles for opening detected volumes/streams. Use Ext/FileSystemFactory.cs as a starting point.
- Disk discovery: implement and attribute VirtualDiskFactory as in VDI/DiskFactory.cs or another suitable format. Advertise only supported variants and correct type/extension metadata; wire supported creation/build APIs into the factory.
- Built-in registration is generated at build time. Add the appropriate explicit Format namespace's Formats.Register() call to the relevant composition helper(s), and check both individual and aggregate registration scope. Do not add assembly scanning, module initializers or reflection-only registration for a built-in format. Read [format registration and Native AOT](docs/native-aot-format-registration.md) for the authoritative mechanism.
- Preserve supported target frameworks from [Library/Directory.Build.props](Library/Directory.Build.props). Prefer existing compatibility APIs. When only the implementation varies, keep published callable members available across compatible targets and put the conditional inside the member. If a framework extension would cause ambiguity, consider retaining the static signature on its original declaring type across targets and enabling extension syntax only where needed. Check [source and binary compatibility](BUILD.md#cross-target-consumer-checks). Avoid silently raising the minimum framework or requiring a specific OS or architecture.
- Follow repository-level build configuration and style in .editorconfig and Directory.Build.props/targets. Keep public APIs small, document public members and format assumptions, and use existing shared utilities before adding dependencies.
- Add the package README explaining capabilities, supported versions/variants, usage, required dependencies, limitations and read/create/modify distinctions; update the root README capability matrix and relevant aggregate-package READMEs.

### Code style, documentation and diagnostic hygiene

These requirements apply to all changed code, including test methods, fixtures, mocks, fake protocol peers and utilities. Passing tests do not excuse avoidable diagnostics or inconsistent style.

- Inspect the applicable [.editorconfig](.editorconfig), build props/targets and project-specific settings before editing. Follow existing naming, formatting, language and file organization preferences (for example file-scoped namespaces, using placement, braces and implicit typing where configured). Silent/suggestion severity affects reporting, not the preferred convention. Review the diff for style consistency; avoid unrelated formatting churn and wholesale cleanup of historical code.
- Provide meaningful XML documentation for new or changed public/protected API contracts as applicable, including non-obvious parameter units, return values, ownership, failure semantics, supported capabilities and relevant restrictions. Use `<inheritdoc/>` when the inherited contract fully describes the member. Explain non-obvious internal invariants and test helper contracts where useful. Do not add redundant comments that merely restate names. Existing project-wide suppression of CS1591 is not an exemption from documentation expectations.
- In nullable-enabled code, model real invariants rather than making the compiler quiet. Initialize mandatory members in constructors or at declaration, or use `required` for mandatory object-initializer members where compatible with the project's target frameworks and API contract. Mark genuinely absent or not-yet-initialized values nullable and establish non-null state through appropriate validation, locals or flow-analysis attributes supported by the targets. Test helpers and test data must follow the same rules as production code.
- Do not use blanket `#nullable disable`, new `NoWarn`/pragma suppressions, broad analyzer exclusions, gratuitous nullable annotations, fabricated default values or null-forgiving operators to hide defective initialization or uncertain flow. A narrowly scoped suppression or null-forgiving operator is acceptable only for a real, documented invariant the compiler cannot express or infer, or deliberate invalid-input testing. Preserve public/protected signatures and source/binary contracts; adding `required` to an existing public member or changing nullability annotations can affect consumers and needs compatibility review. Do not undertake a repository-wide nullable migration as part of an unrelated fix.
- Inspect actual compiler and analyzer diagnostics in affected production and test projects for relevant target frameworks, including warnings in consumers introduced by the change. Compare against an equivalent baseline where needed, by diagnostic ID, location and cause rather than total counts. Resolve newly introduced warnings and newly exposed warnings attributable to the patch at their cause; report and justify any unavoidable residual diagnostics. Do not alter warning severity or project configuration solely to obtain a clean build. See [BUILD.md](BUILD.md#compiler-analyzer-and-style-verification).

For example, a test fixture object whose stream is always supplied by its initializer can use a required non-null member (where supported); an optional callback should instead be nullable and invoked only when present. A field populated only after connecting a fake peer is not inherently non-null throughout the object's lifetime: represent the lifecycle and validate access rather than adding `null!` to silence CS8618. When testing an intentionally absent argument against a non-nullable API, a localized, explained null-forgiving expression may be appropriate.

## 8. Testing and review evidence (required)

Place format tests below [Tests/LibraryTests](Tests/LibraryTests). The exception is the corpus of independently made images: a format with such a set has a `Tests/CorpusTests.<format>` project over [Tests/CorpusTests](Tests/CorpusTests), see [BUILD.md](BUILD.md#corpus-sets). Reuse shared filesystem and disk test patterns when applicable, and register suitable new instances with shared test data sources where practical. Review the current test project, shared test build properties and CI workflows before choosing test commands or target frameworks.

Include applicable coverage for:

- Independent, reproducible fixtures created by established implementations (for example mkfs/mksquashfs or qemu-img), with creation commands, tool versions, provenance and expected metadata/content. Self-generated round trips are useful but insufficient by themselves.
- Direct open and generic detection/registration; unrelated/truncated input, unsupported variants and incorrect or ambiguous signatures. Test relevant aggregate registration and Native AOT behavior.
- Empty images, root/nested/large directories, Unicode and case rules, file and metadata semantics, sparse/fragmented/inline/compressed files, allocation ranges, and large offsets beyond 2 GiB/4 GiB as applicable.
- Small and unaligned reads, short-reading backing streams, boundaries, EOF, seeks, sync/async parity, cancellation, independent handles, and ownership/disposal on success and failure.
- Fixed/dynamic/differencing variants where supported, cross-block reads/writes, inherited versus zero regions, sector-size variation, logical hashes against independent references.
- For creation or modification: reopen and validate persisted data, metadata and allocation, test an independent reader/checker, and exercise read-only access, flush propagation and interruption/failure cases where ordering is important.
- Malformed, adversarial and truncated metadata; avoid hangs, out-of-bounds I/O, uncontrolled allocations and fabricated successful results.

Keep checked-in test fixtures compact and legally distributable. Where external tools are optional, distinguish genuinely unavailable tools or capabilities from test failures. Keep core tests runnable without platform-specific dependencies where feasible. Report exact commands, frameworks/OSes tested and any skipped coverage; passing one framework does not establish compatibility with all others.

### 8.1 Regression evidence and compatibility qualification

- When an investigation reproduces a meaningful defect or establishes an important recovery invariant, retain a focused deterministic permanent regression wherever practical. Verify remaining state after failures, not just the exception: allocation ownership, metadata, initialized data, cursor, resource lifetime and retry as applicable. Include an independent reopen or snapshot before retry when retry could hide a persisted defect. Use controlled fault injection and exact capacity/boundary tests rather than relying on random layout or incidental timing.
- Prefer independent oracles (native implementations, format specifications, reference manifests, raw metadata checks) over expected values generated by the implementation under test. Negative controls against the faulty version help demonstrate that a regression test actually detects the defect. Keep unsupported representations explicit; a missing example is not proof of invalidity.
- For cross-cutting changes, record a known baseline and compare individual test identities and outcomes, not only total pass counts. Preserve meaningful coverage from both sides when integrating a contribution. Classify pre-existing failures separately from new regressions.
- For changes to published assemblies, compare public/protected metadata on applicable target frameworks and exercise representative consumers compiled against the old assemblies without recompilation. Include virtual dispatch and intentional observable behavior changes; a successful source rebuild alone does not establish binary compatibility.
- For performance-sensitive changes, compare representative Release workloads under equivalent conditions. Record allocations and backing I/O/flush counts as well as timing, and distinguish added required work from unintended overhead. Serial async latency is not a universal throughput measurement.

### 8.2 Test dimensions and state transitions

Design tests from the contract, specification and invariants rather than the implementation under test. Select relevant dimensions proportionate to the change; a full Cartesian product is not required, but cover important interactions and explain material omissions.

| Dimension | Examples to consider |
| --- | --- |
| Quantity and repetition | Zero, one, multiple, maximum; successive operations; repeated inner and outer sequences. |
| Boundaries and units | Below, at and above limits; aligned/unaligned; crossing sectors, allocation units, chunks or protocol boundaries; large offsets and checked conversions. |
| Optional information and capability | Present, absent, normative default, explicit non-default, invalid, unsupported and conflicting values. |
| State and representation | New, existing, partially completed, reopened; sparse/inherited/initialized data; representation transitions and cached views. |
| Completion and failure | Normal and alternative legal completions, short transfers, errors at intermediate steps, cancellation, disconnection, retry and fault containment. |
| Equivalent execution paths | Sync/async, overloads, facade/wrapper forwarding, optimized/fallback and applicable legacy/modern framework paths. |
| Independent evidence | Specification-derived expectations, independent fixtures or reference tools, raw metadata/wire assertions; self-generated round trips as supplementary evidence. |

Examples:

- A protocol transfer with several PDUs in one sequence does not test several sequences. Exercise one and multiple sequences with one and multiple PDUs each, including counter resets and continued command usability.
- A filesystem allocation test that fills one extent does not exercise transitions across several extents, reuse after freeing, or persisted state after failure and reopen.
- A compression round trip alone can hide a matching encoder/decoder mistake. Check independent encoded vectors, truncated data, partial final chunks, exact output bounds and multiple chunks.
- A virtual disk test that writes zeros into an unallocated child block must also distinguish explicit zero overrides from inherited parent data and verify neighboring data and reopened state.
- A wrapper test that calls an async method must verify actual async dispatch, cancellation propagation and the same logical result as sync; an already completed task is not sufficient evidence.

Check initialization and reset of state, loop termination and forward progress, exact output and returned counts, positions and subsequent operations. Assert the required failure behavior and resulting state, not just that some exception occurred. Use parameterized tests and reusable peers/fixtures where practical. Demonstrate the regression against the faulty revision where feasible; report limitations honestly. Never weaken or remove meaningful coverage to obtain a passing run.

## 9. Pull request checklist

The PR description should summarize the intended scope, specification sources, design references and deviations from this guide. Include a small capability matrix (implemented, unsupported, not applicable or deferred) for read/create/modify, variants, relevant interfaces, sparse/allocation mapping, async I/O, concurrency and recovery. State how unsupported features are handled, not merely that they are missing.

- [ ] Uses the common filesystem/virtual disk/stream APIs and existing shared infrastructure.
- [ ] Compared new helpers and fallbacks with existing alternatives, justified local differences and checked affected target-specific bindings.
- [ ] Evaluates relevant standard interfaces and documents omitted capabilities.
- [ ] Correct capabilities, ownership, read-only behavior, sparse semantics and error handling.
- [ ] Generic discovery and explicit format registration work.
- [ ] Package, aggregate references, solution and documentation updated as applicable.
- [ ] Independent fixtures and regression tests cover the claimed scope; actual test results reported.
- [ ] Equivalent implementation paths were compared and relevant boundary, repeated-state and failure scenarios exercised.
- [ ] Finished changes were reviewed independently against applicable contracts and specifications; assumptions, deviations and remaining gaps are recorded.
- [ ] Changed production and test code follows applicable style, XML documentation and nullable conventions; new compiler/analyzer diagnostics are resolved or explicitly justified.
- [ ] No unrelated API/architecture changes or unsupported capability claims.

An incomplete but correct, explicitly scoped contribution is preferable to a broad implementation with placeholders, silently incorrect results or untested promises. For changes to common contracts, or designs that cannot fit existing abstractions, describe the issue and obtain maintainer agreement before making large cross-cutting changes.

## 10. Specification-driven implementation and review

For externally defined behavior, identify the normative specification, revision, relevant sections, errata and supported feature subset before making changes. Identify required versus optional behavior, defaults, valid ranges, units, ordering, state transitions and the applicability of each requirement to the actual version, variant, transport or operating mode. Do not conflate an implementation policy with a normative limit.

Distinguish these sources of evidence:

- A normative specification defines required/permitted behavior.
- An independent native/reference implementation demonstrates actual interoperability, including intentional compatibility deviations.
- Existing DiscUtils behavior defines historical compatibility constraints, not necessarily correct standards interpretation.
- A reproduction demonstrates the observed failure; a passing test establishes only its exercised scenario; a benchmark measures the specified workload.

Where these sources disagree, document the discrepancy, reference and chosen behavior. Honor the existing compatibility policy, including section 5.4 for Windows-compatible transformations. Do not silently generalize one implementation's behavior into a standard. If normative sources are unavailable or ambiguous, state that explicitly; do not invent citations or claim unverified conformance.

After implementing, review the actual completed code/diff against the authoritative requirements independently of the implementation reasoning. Inspect counterpart methods, assumptions and whether they are enforced, interaction with unchanged code, alternate legal paths, malformed inputs, state transitions and test oracles. Resolve relevant findings and report any deferred issues; a separate reviewer or agent can help, but a separate session is not mandatory.

For substantial standardized changes, include a compact traceability table in the implementation report or PR (requirement, specification revision/section, implementation location, test/evidence and any gap). Smaller changes can state the applicable requirements and regression evidence in prose. Distinguish implemented, unsupported, deferred and unverified behavior.
