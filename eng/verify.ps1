[CmdletBinding()]
param(
    [switch]$Fix,
    [switch]$SkipPrettier
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
# Push/Pop rather than Set-Location: the gate must be runnable from anywhere
# without relocating the caller's shell, including when a step below throws.
Push-Location $root
try {
    # Asset generation uses TypeScript even when formatting is skipped. Provision once for both
    # paths; -SkipPrettier skips only the formatting command it names.
    if (-not (Test-Path "node_modules") -or
        (Get-Item "package-lock.json").LastWriteTimeUtc -gt (Get-Item "node_modules").LastWriteTimeUtc) {
        npm ci --ignore-scripts --prefer-offline --no-audit --no-fund `
            --fetch-retries=2 --fetch-timeout=30000
        if ($LASTEXITCODE -ne 0) { throw "npm ci failed" }
    }

    if (-not $SkipPrettier) {
        if ($Fix) {
            npm run format
        }
        else {
            npm run format:check
        }
        if ($LASTEXITCODE -ne 0) { throw "Prettier check failed" }
    }

    # The shipped asset is generated from its TypeScript source. This rebuilds it
    # into memory and compares, so neither a source edit that was never compiled
    # nor a hand edit of the generated file can ship.
    npm run steam-assets:check
    if ($LASTEXITCODE -ne 0) { throw "Steam UI asset is not current with its TypeScript source" }

    # Every one of the toolkit's emitted-asset checks, run against WSGM's composed asset rather than
    # the toolkit's prelude, then WSGM's module-discovery check. They cover the scenarios that cost
    # device sessions: reclaiming a previous bridge's work rather than tearing it down, and restoring
    # exactly what was displaced. Nothing else in this gate can observe that: the C# tests never
    # execute the injected JavaScript, and the drift check proves only that the asset is current.
    npm run steam-assets:claims
    if ($LASTEXITCODE -ne 0) { throw "Steam UI emitted-asset checks failed" }

    node --test eng/steam-fingerprints.test.mjs eng/steam-clients.test.mjs eng/steam-esm-bindings.test.mjs eng/steam-patch-health.test.mjs
    if ($LASTEXITCODE -ne 0) { throw "Steam fingerprint, client and patch-health reader checks failed" }

    # The shipped fingerprints against the installed Steam client and the newest snapshot of the
    # other channel (docs/steam-cef-system.md, "Checking both Steam channels"). Both Stable and Beta
    # are supported, and a Steam update that moves a module is a defect, never an unrelated result.
    # Without an installed client nothing was checked, which is said loudly and is not a pass.
    node eng/check-steam-fingerprints.mjs --other-channel
    if ($LASTEXITCODE -eq 2) {
        Write-Warning "SKIPPED: no installed Steam client, so the Steam fingerprint check did not run. This is not a pass."
    }
    elseif ($LASTEXITCODE -ne 0) { throw "A Steam fingerprint does not match exactly one module on a supported channel" }

    & "$PSScriptRoot\check-agent-guidance.ps1"

    # Parse every retained PowerShell entry point in this repository and its recursive submodules.
    # This is syntax-only: deployment, shell, installer, and hardware scripts must never be invoked
    # by the unattended verification gate merely to prove that they still parse.
    $powerShellFiles = @(
        git ls-files --recurse-submodules -- "*.ps1" "*.psm1" |
            Where-Object { Test-Path -LiteralPath $_ -PathType Leaf }
    )
    if ($LASTEXITCODE -ne 0 -or $powerShellFiles.Count -eq 0) {
        throw "Enumerating tracked PowerShell scripts failed"
    }
    foreach ($powerShellFile in $powerShellFiles) {
        $tokens = $null
        $parseErrors = $null
        [void][Management.Automation.Language.Parser]::ParseFile(
            (Join-Path $root $powerShellFile),
            [ref]$tokens,
            [ref]$parseErrors)
        if ($parseErrors.Count -gt 0) {
            $details = $parseErrors | ForEach-Object {
                "$powerShellFile`:$($_.Extent.StartLineNumber): $($_.Message)"
            }
            throw "PowerShell syntax validation failed:`n$($details -join [Environment]::NewLine)"
        }
    }
    Write-Host "Parsed $($powerShellFiles.Count) tracked PowerShell scripts."

    # A stray control byte in a source file is invisible in every diff and every review. This has
    # already shipped twice as a path written with a single backslash before a "b", which is a
    # backspace rather than a directory separator, and both times it broke a build script in a way
    # only running it would reveal. Binary assets legitimately contain these bytes and are skipped
    # by extension.
    $binary = @(".png", ".jpg", ".jpeg", ".gif", ".ico", ".exe", ".dll", ".pdf", ".zip", ".sarif")
    $controlChars = @()
    foreach ($tracked in @(git ls-files)) {
        if ($binary -contains [IO.Path]::GetExtension($tracked).ToLowerInvariant()) { continue }
        $full = Join-Path $root $tracked
        if (-not (Test-Path -LiteralPath $full -PathType Leaf)) { continue }
        $bytes = [IO.File]::ReadAllBytes($full)
        $at = [Array]::FindIndex($bytes, [Predicate[byte]] {
            param($b) $b -in 7, 8, 11, 12, 27
        })
        if ($at -ge 0) { $controlChars += "${tracked}: byte $at is 0x{0:X2}" -f $bytes[$at] }
    }
    if ($controlChars.Count -gt 0) {
        throw "Control characters in tracked text files:`n$($controlChars -join [Environment]::NewLine)"
    }
    Write-Host "No tracked text file carries a stray control character."

    # Cheap source scan, before anything is built: a test or probe that can resolve the real
    # %LOCALAPPDATA%\WSGM directory is a defect regardless of whether it compiles.
    & "$PSScriptRoot\check-no-live-data-paths.ps1"

    # The manifest identity is a hand-maintained copy of the csproj version.
    & "$PSScriptRoot\check-version-sync.ps1"

    # The setup step that installs the USB/IP driver carries its own copy of the pinned identity,
    # because it runs where the lock file does not exist. This is what stops the two drifting into
    # a setup that installs a version nobody reviewed.
    & "$PSScriptRoot\assert-controller-pin.ps1"

    # Setup installs PawnIO from this pin; keep it exact and reviewable.
    & "$PSScriptRoot\assert-pawnio-pin.ps1"

    # The vendored Rust library is validated and built before the .NET build,
    # which needs its staged output present. -Validate adds the library's own
    # gates (clippy as errors, unit tests) so a change there fails here rather than
    # in a release build.
    & "$PSScriptRoot\build-steam-input-lease.ps1" -Validate

    # This small solution does not benefit from one MSBuild node per logical CPU; on the
    # high-core reference handheld that left dozens of idle child processes after test runs.
    dotnet restore WSGM.slnx -m:1
    if ($LASTEXITCODE -ne 0) { throw "dotnet restore failed" }
    # The developer tools stay out of the solution (and so out of format and the warning-free
    # build), but a refactor that breaks them must still fail here. Tracked files only, so bin and
    # obj never appear.
    $toolProjects = @(git ls-files -- "tools/*.csproj")
    if ($LASTEXITCODE -ne 0 -or $toolProjects.Count -eq 0) {
        throw "Enumerating tracked tool projects failed"
    }
    foreach ($toolProject in $toolProjects) {
        dotnet restore $toolProject -m:1
        if ($LASTEXITCODE -ne 0) { throw "dotnet restore failed for $toolProject" }
    }

    # Rider's formatter is the layout authority. The same ReSharper engine runs here as
    # jb cleanupcode with the built-in Full Cleanup profile and the solution settings layer, and
    # the gate is that it changes nothing. Nothing under external/ is ours to restyle from here:
    # each submodule has its own gate, and vendored upstream source keeps its diff against upstream
    # (src/WSGM/ThirdParty is a symlink into it).
    dotnet tool restore
    if ($LASTEXITCODE -ne 0) { throw "dotnet tool restore failed" }
    # Hash exactly the files the cleanup processes, before and after, so tracked, staged, unstaged
    # and untracked C# all count and edits to any other file never do.
    $thirdPartyRoot = Join-Path $root "src\WSGM\ThirdParty\"
    $layoutFiles = @(
        Get-ChildItem -LiteralPath (Join-Path $root "src"), (Join-Path $root "tests") -Recurse -File -Filter "*.cs" |
            Where-Object {
                $_.FullName -notmatch '\\(bin|obj)\\' -and
                -not $_.FullName.StartsWith($thirdPartyRoot, [StringComparison]::OrdinalIgnoreCase)
            } |
            ForEach-Object { $_.FullName }
    )
    $layoutBefore = @{}
    foreach ($layoutFile in $layoutFiles) {
        $layoutBefore[$layoutFile] = (Get-FileHash -LiteralPath $layoutFile -Algorithm SHA256).Hash
    }
    dotnet jb cleanupcode WSGM.slnx --settings=WSGM.slnx.DotSettings --profile="Built-in: Full Cleanup" `
        --include="src\**\*.cs;tests\**\*.cs" --exclude="**\obj\**;**\bin\**;src\WSGM\ThirdParty\**" --no-build --verbosity=WARN
    if ($LASTEXITCODE -ne 0) { throw "jb cleanupcode failed" }
    if (-not $Fix) {
        $layoutChanged = @(
            $layoutFiles |
                Where-Object { (Get-FileHash -LiteralPath $_ -Algorithm SHA256).Hash -cne $layoutBefore[$_] } |
                ForEach-Object { [IO.Path]::GetRelativePath($root, $_) }
        )
        if ($layoutChanged.Count -gt 0) {
            throw "Rider's Full Cleanup changed: $($layoutChanged -join ', '); review them or run eng/verify.ps1 -Fix"
        }
    }

    # The documentation diagnostics are build errors already (warnaserror below). Left in the
    # style pass, the fixer for them splices `/// <inheritdoc/>` into the middle of a declaration
    # under -Fix, which corrupted CardButton.cs on 2026-09-03; they are for a person to write.
    $documentationDiagnostics = @("--exclude-diagnostics", "CS1591", "CS1573")
    $formatModes = @(
        @{ Name = "style"; Severity = @("--severity", "warn"); Excluded = $documentationDiagnostics; Failure = "C# style check failed" },
        @{ Name = "analyzers"; Severity = @("--severity", "warn"); Excluded = $documentationDiagnostics; Failure = "C# analyzer check failed" }
    )
    foreach ($mode in $formatModes) {
        $formatArgs = @("format", "WSGM.slnx", $mode.Name, "--no-restore") + $mode.Severity +
            @("--verbosity", "minimal") + $mode.Excluded + @("--exclude", "external/", "--exclude", "src/WSGM/ThirdParty/")
        if (-not $Fix) { $formatArgs += "--verify-no-changes" }
        & dotnet @formatArgs
        if ($LASTEXITCODE -ne 0) { throw $mode.Failure }
    }

    dotnet build WSGM.slnx --configuration Release --no-restore --warnaserror -m:1
    if ($LASTEXITCODE -ne 0) { throw "dotnet build failed" }

    # Every test project in the solution runs once. Only WSGM.Tests carries the coverage collector,
    # so only its run asks for coverage; a solution-wide request reports the collector missing from
    # every other suite.
    $testProjects = @(([xml](Get-Content -LiteralPath WSGM.slnx -Raw)).Solution.Folder |
        Where-Object Name -eq "/tests/" | ForEach-Object { $_.Project.Path })
    if ($testProjects.Count -eq 0) { throw "WSGM.slnx lists no test projects" }
    foreach ($testProject in $testProjects) {
        $testArgs = @("test", $testProject, "--configuration", "Release", "--no-build",
            "--logger", "console;verbosity=normal", "-m:1")
        if ($testProject -eq "tests/WSGM.Tests/WSGM.Tests.csproj") {
            $testArgs += @("--settings", "coverlet.runsettings", "--collect", "XPlat Code Coverage",
                "--results-directory", "TestResults")
        }
        & dotnet @testArgs
        if ($LASTEXITCODE -ne 0) { throw "dotnet test failed for $testProject" }
    }

    # The same global properties as the solution build, so the project references the tools share
    # with it (WSGM, the UI tests, LiveBackdrop) are reused rather than built a second time. Tool
    # warnings are not product warnings, so this step only guards compilation.
    foreach ($toolProject in $toolProjects) {
        dotnet build $toolProject --configuration Release --no-restore -m:1
        if ($LASTEXITCODE -ne 0) { throw "dotnet build failed for $toolProject" }
    }
}
finally {
    Pop-Location
}
