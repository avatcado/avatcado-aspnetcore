#!/bin/sh
set -eu

destination=${1:?Supply a new artifact directory}
work=$(mktemp -d "${TMPDIR:-/tmp}/avatcado-aspnetcore.XXXXXXXX")
export DOTNET_CLI_TELEMETRY_OPTOUT=1
export DOTNET_GENERATE_ASPNET_CERTIFICATE=false
export DOTNET_NOLOGO=1
export NUGET_PACKAGES="$work/packages"
export AVATCADO_TEST_FEED=${AVATCADO_TEST_FEED:-https://api.nuget.org/v3/index.json}
export AVATCADO_REVIEWED_FEED="$work/reviewed"
mkdir "$destination" "$work/feed" "$work/consumer" "$work/reviewed"
unset AVATCADO_API_KEY AVATCADO_BASE_URL AVATCADO_WEBHOOK_SECRET

# Never resolve the SDK from an unreviewed public or cached package.
sh scripts/prepare-client.sh "$work"
sdk="$work/reviewed/Avatcado.0.1.0.nupkg"
cat > "$work/development.config" <<'CONFIG'
<configuration>
  <packageSources>
    <clear />
    <add key="reviewed" value="%AVATCADO_REVIEWED_FEED%" />
    <add key="dependencies" value="%AVATCADO_TEST_FEED%" />
  </packageSources>
  <packageSourceMapping>
    <packageSource key="reviewed"><package pattern="Avatcado" /></packageSource>
    <packageSource key="dependencies"><package pattern="*" /></packageSource>
  </packageSourceMapping>
</configuration>
CONFIG

build_project() {
    dotnet restore "$1" --configfile "$work/development.config" --disable-parallel --no-http-cache
    cmp "$sdk" "$NUGET_PACKAGES/avatcado/0.1.0/avatcado.0.1.0.nupkg"
    dotnet build "$1" -c Release --no-restore --disable-build-servers -m:1
}

build_project tests/Avatcado.AspNetCore.Tests
build_project examples/Checkout
for tfm in net10.0 net11.0; do
    dotnet "tests/Avatcado.AspNetCore.Tests/bin/Release/$tfm/Avatcado.AspNetCore.Tests.dll" \
        -noLogo -noColor -failSkips -failWarns -result-xml "$work/$tfm.xml"
    dotnet "examples/Checkout/bin/Release/$tfm/Checkout.dll" > "$work/checkout.log"
    printf '%s\n' 400 200 422 202 202 204 204 400 'One unique job accepted.' > "$work/checkout.expected"
    diff -u "$work/checkout.expected" "$work/checkout.log"
done

build_project scripts/Verify
dotnet pack src/Avatcado.AspNetCore -c Release --no-build --no-restore --output "$work/feed"
package="$work/feed/Avatcado.AspNetCore.0.1.0.nupkg"
dotnet scripts/Verify/bin/Release/net10.0/Verify.dll "$package" "$work" "$work/net10.0.xml" "$work/net11.0.xml"

# The shared framework supplies dependency injection. Install only the two reviewed packages.
cp "$sdk" "$work/feed/"
export AVATCADO_INSTALL_FEED="$work/feed"
cat > "$work/consumer.config" <<'CONFIG'
<configuration>
  <packageSources>
    <clear />
    <add key="installed" value="%AVATCADO_INSTALL_FEED%" />
  </packageSources>
</configuration>
CONFIG
cp scripts/Consumer/*.cs scripts/Consumer/*.csproj tests/fixtures/contract-v1.json "$work/consumer/"
(
    cd "$work/consumer"
    export NUGET_PACKAGES="$work/installed"
    dotnet restore Consumer.csproj --configfile "$work/consumer.config" --no-http-cache
    cmp "$sdk" "$NUGET_PACKAGES/avatcado/0.1.0/avatcado.0.1.0.nupkg"
    cmp "$package" "$NUGET_PACKAGES/avatcado.aspnetcore/0.1.0/avatcado.aspnetcore.0.1.0.nupkg"
    dotnet build Consumer.csproj -c Release --no-restore --disable-build-servers -m:1
    for tfm in net10.0 net11.0; do
        runner="bin/Release/$tfm/Consumer.dll"
        dotnet "$runner"
        if dotnet "$runner" --gateway >"$work/missing-broker.log" 2>&1; then
            echo 'Missing broker passed the opt-in check.' >&2
            exit 1
        fi
    done
)

# Compile the documented quick start against the same installed package.
mkdir "$work/quickstart"
cp scripts/Consumer/Consumer.csproj "$work/quickstart/"
awk '/^```csharp$/ {copy=1; next} /^```$/ {copy=0} copy' README.md > "$work/quickstart/Program.cs"
(
    cd "$work/quickstart"
    export NUGET_PACKAGES="$work/installed"
    dotnet restore Consumer.csproj --configfile "$work/consumer.config" --no-http-cache
    dotnet build Consumer.csproj -c Release --no-restore --disable-build-servers -m:1
    printf '%s\n' Registered Unregistered Unavailable > expected.txt
    for tfm in net10.0 net11.0; do
        dotnet "bin/Release/$tfm/Consumer.dll" > actual.txt
        diff -u expected.txt actual.txt
    done
)

# Compile the server configuration example without opening sockets or providing a key.
awk '/^```cs$/ {copy=1; next} /^```$/ {copy=0} copy' README.md > "$work/quickstart/Program.cs"
(
    cd "$work/quickstart"
    export NUGET_PACKAGES="$work/installed"
    dotnet build Consumer.csproj -c Release --no-restore --disable-build-servers -m:1
)

cp "$package" "$destination/"
echo "Verified installed package in $work/consumer."
