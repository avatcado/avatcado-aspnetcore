# Contributing

Use the .NET 11 SDK, ASP.NET Core 10 and 11 runtimes and a POSIX shell. Run `dotnet --list-runtimes` and confirm both versions of `Microsoft.AspNetCore.App` and `Microsoft.NETCore.App` are installed. Git is required for the source bootstrap.

## Start from a reviewed SDK

Until the SDK is released on NuGet, select exactly one reviewed input. The first option is a local copy of `Avatcado.0.1.0.nupkg` and the SHA-256 digest recorded by its verification job.

```sh
export AVATCADO_DOTNET_NUPKG=/absolute/path/to/Avatcado.0.1.0.nupkg
export AVATCADO_DOTNET_SHA256=replace_with_the_reviewed_lowercase_digest
```

Alternatively, set only `AVATCADO_DOTNET_REVISION` to the reviewed public commit in [avatcado/avatcado-dotnet](https://github.com/avatcado/avatcado-dotnet). Use all 40 lowercase hexadecimal digits. The script fetches that commit, checks the resolved identity and builds the client in a temporary directory. Missing or ambiguous inputs fail closed.

## Verify the package

Run these commands at the repository root. Supply a destination that does not exist.

```sh
dotnet format whitespace . --folder --exclude '**/bin/**' '**/obj/**' --verify-no-changes
sh scripts/check.sh artifacts
```

The script restores public test dependencies from NuGet.org and resolves the SDK exclusively from the reviewed feed. For offline development, set `AVATCADO_TEST_FEED` to an absolute directory containing those public dependencies and use the local SDK package option. The checks use a fresh package cache. The test data, example app, installed consumer and README quick start use synthetic inputs throughout.

The command runs both runtime suites, verifies all 53 contract cases, checks five signed callbacks and their mutations, exercises the full HTTP example, inspects the package and XML docs, and rejects a broken package, skipped tests, repeated contract cases and a report reused across frameworks. It creates a separate consumer with only the two reviewed packages and the framework. The verified integration package is copied to `artifacts/` only after every check passes.

The last line identifies the temporary consumer directory. Keep that directory's parent until you finish testing. It contains `development.config`, the reviewed package, local feed, restored packages, compiled consumers and test reports. Remove the temporary directory when finished. To rerun the example after a successful check, use `dotnet examples/Checkout/bin/Release/net10.0/Checkout.dll` or choose `net11.0`.

## Optional isolated broker

By default the installed consumer runs only offline. A separate local contract broker can exercise the HTTP transport. From the temporary consumer directory, set `AVATCADO_BASE_URL` to an explicit `http://127.0.0.1:PORT` origin, then run `dotnet bin/Release/net10.0/Consumer.dll --gateway`. The broker must support all 53 simultaneous operations and `GET /__sdk/callbacks`. The consumer uses only the synthetic fixture credential, verifies all individual responses, checks five callbacks and rejects mutations. Missing or non-loopback origins fail. No customer accounts or credentials are required.

## Submit changes

Start with a failing test. Preserve existing behavior and document compatibility changes. Keep local validation independent of outbound HTTP, maintain cancellation and distinguish unavailable data from a registration answer. Use synthetic data only. See [SECURITY.md](SECURITY.md) for private reporting.

## Release policy

The 0.1 line supports ASP.NET Core 10 and 11 with the compatible 0.1 SDK line. Keep patch changes backward compatible. Describe breaking pre-1.0 changes and migration steps in [CHANGELOG.md](CHANGELOG.md) before the next minor release. Review SDK and framework updates separately and run the complete support matrix.

Public CI accepts a reviewed SDK commit from `AVATCADO_DOTNET_REVISION`, uses read-only repository permissions and retains one verified NuGet package per candidate. Its artifact name includes the source commit, package digest and filename. CI has no registry upload permission.

Promotion is a separate protected process. Require successful public checks and isolated staging verification of the same candidate, verify source identity and package digest, confirm the required SDK is available on NuGet, and review the release notes. Do not rebuild after approval. Recheck installation and both runtime consumers against the published package. Stop promotion on any discrepancy. For a faulty release, unlist it where appropriate and publish a reviewed corrective version.
