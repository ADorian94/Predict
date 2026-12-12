# Unsupported historical local .NET 9 / Android API 35 build wrapper

**Archive only. Not a current build recipe, supported executable, or release path.**

These three local-only sources are preserved byte-for-byte from the integration
review's `local-audit/source-backup/`. The extra `.txt` suffix is intentional:
Python test discovery and normal build entry points must not execute them. Their
embedded commands, artifact paths, tool versions and evidence links describe an
older environment; they are not instructions for building the current app.

| Original local-only path | Archived path | SHA256 (original and copy) |
| --- | --- | --- |
| `tools/build_dev.py` | `tools/build_dev.py.txt` | `cb43ded765fcc354ab27e09ba0f407429ea0f35c450b85826f713effc3466822` |
| `tests/test_dev_build_wiring.py` | `tests/test_dev_build_wiring.py.txt` | `37374d6b6ddfb8a0f57cc7b8a1eb73848d734ee36a663dce93c32cbe82b2b7f2` |
| `docs/local-dev-build.md` | `docs/local-dev-build.md.txt` | `e9c7ac0eb2973073299d5039b3ec15620f4fe1f4029853f5c5735d3b63f3e2d1` |

## Why it is not installed as an active wrapper

The historical wrapper hardcodes `net9.0-android`, Android API 35 preflight and a
particular JDK 17 installation. The app now pins SDK/workload `10.0.403`, targets
`net10.0-android36.0` and retains application versionCode 9. Simply renaming its
framework/API/JDK would not validate current MAUI workloads or a supported native
build. The SDK 9 attestation inspector is a separate temporary helper, not the
application toolchain and not a reason to downgrade the app.

The wrapper also disables NuGet Audit for its cached-offline invocation and
starts a process before applying/readback of CPU affinity. Its mocked tests can
verify the intended failure cleanup, but cannot prove no build work happens
before affinity is set or that later descendants remain pinned. Its historical
wording is preserved as evidence, not adopted as a current safety guarantee.
No security controls, environment variables, CPU settings or dependency-audit
policy are changed by preserving this archive.

## Review and validation boundaries

The original seven wrapper tests are exercised only in a disposable isolated
scratch layout, with native process creation mocked; no historical APK build is
launched. This checks historical argument/environment/cleanup behavior, not
.NET 10/API 36 compatibility, native toolchain stability or device acceptance.
The current repository's regression entry point remains
`python tools/ci/run_regressions.py`; it does not include these `.txt` tests.
For current build policy consult [the active CI documentation](../../ci.md),
`global.json`, `Predict.csproj` and the current workflows, not the archived guide.
The integration evidence and exact delta hashes are recorded separately in
`helper-integration-report.md` at the local integration task root.

No obsolete no-ads build mode or historical workflows are reactivated. A future
active local wrapper requires a separately reviewed current-toolchain design and
real native validation; this archive deliberately makes no retargeting guesses.
