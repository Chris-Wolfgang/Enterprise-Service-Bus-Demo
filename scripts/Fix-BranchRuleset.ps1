#!/usr/bin/env pwsh
<#
.SYNOPSIS
    Fixes branch rulesets by disabling existing ones and recreating with the correct configuration.

.DESCRIPTION
    This script inspects the existing branch rulesets for a repository, renames any ruleset named
    "Protect main branch" to "Protect main branch (old)", runs Setup-BranchRuleset.ps1 to create a
    fresh "Protect main branch" ruleset, and disables the existing rulesets.

    The replacement is created and verified BEFORE anything is disabled, so the branch is never left
    without protection: the rename leaves the old ruleset active, and the existing rulesets are only
    disabled once an active "Protect main branch" ruleset that did not exist before is found through
    the API. If Setup-BranchRuleset.ps1 is missing, fails, is cancelled, or the new ruleset cannot be
    verified, the rename is reverted, nothing is disabled, and the script exits 1.

    The script presents a plan of all changes before executing and prompts for confirmation.

.PARAMETER Repository
    The repository in owner/repo format. If not provided, uses the current repository.

.PARAMETER Force
    Skip the confirmation prompt and proceed automatically. Alias: -y

.EXAMPLE
    .\Fix-BranchRuleset.ps1
    Inspects and fixes rulesets for the current repository with interactive confirmation

.EXAMPLE
    .\Fix-BranchRuleset.ps1 -Force
    Inspects and fixes rulesets without prompting for confirmation

.EXAMPLE
    .\Fix-BranchRuleset.ps1 -Repository "Chris-Wolfgang/my-repo"
    Inspects and fixes rulesets for a specific repository

.NOTES
    Requires: GitHub CLI (gh) authenticated with admin permissions
    Install gh: https://cli.github.com/
#>

[CmdletBinding()]
param(
    [Parameter()]
    [string]$Repository = "{{GITHUB_USERNAME}}/{{REPO_NAME}}",

    [Parameter()]
    [Alias("y")]
    [switch]$Force
)

# Check if gh CLI is installed
try {
    $null = gh --version
} catch {
    Write-Error "GitHub CLI (gh) is not installed or not in PATH."
    Write-Host "Install from: https://cli.github.com/" -ForegroundColor Yellow
    exit 1
}

# Check if authenticated
try {
    $null = gh auth status 2>&1
    if ($LASTEXITCODE -ne 0) {
        Write-Error "Not authenticated with GitHub CLI."
        Write-Host "Run: gh auth login" -ForegroundColor Yellow
        exit 1
    }
} catch {
    Write-Error "Failed to check GitHub CLI authentication status."
    exit 1
}

# Normalize Repository: strip leading "@" and trailing ".git" that can
# leak in from SSH remotes (e.g. git@github.com:owner/repo.git -> @owner/repo).
# Both prefixes make gh api /repos/... calls fail with 404.
if ($Repository) {
    $Repository = $Repository.TrimStart('@')
    if ($Repository.EndsWith('.git')) { $Repository = $Repository.Substring(0, $Repository.Length - 4) }
}

# Determine repository
if ($Repository -eq "{{GITHUB_USERNAME}}/{{REPO_NAME}}" -or -not $Repository) {
    Write-Host "Detecting current repository..." -ForegroundColor Cyan
    try {
        $repoInfo = gh repo view --json nameWithOwner | ConvertFrom-Json
        $Repository = $repoInfo.nameWithOwner
        Write-Host "Using repository: $Repository" -ForegroundColor Green
    } catch {
        if ($Repository -eq "{{GITHUB_USERNAME}}/{{REPO_NAME}}") {
            Write-Error "Could not detect repository. Please run the setup script first to replace placeholders, or specify -Repository parameter."
        } else {
            Write-Error "Could not detect repository. Please run from within a git repository or specify -Repository parameter."
        }
        exit 1
    }
} else {
    Write-Host "Using specified repository: $Repository" -ForegroundColor Green
}

# Fetch all rulesets
Write-Host "`nFetching existing rulesets..." -ForegroundColor Cyan

try {
    # Capture stderr to a temp file so gh's progress/warnings can't poison
    # the JSON stream on stdout (mixing them via 2>&1 can break ConvertFrom-Json
    # even on a successful API call).
    $rulesetsErr = [System.IO.Path]::GetTempFileName()
    try {
        # Don't use --paginate here: it concatenates multiple JSON array
        # payloads when results span pages, which breaks ConvertFrom-Json.
        # Rulesets are typically few per repo; per_page=100 in a single
        # call is enough and produces valid JSON.
        $rulesetsJson = gh api `
            -H "Accept: application/vnd.github+json" `
            -H "X-GitHub-Api-Version: 2022-11-28" `
            "/repos/$Repository/rulesets?per_page=100" `
            2> $rulesetsErr
    } finally {
        if (Test-Path -LiteralPath $rulesetsErr) {
            $errText = (Get-Content -LiteralPath $rulesetsErr -Raw -ErrorAction SilentlyContinue)
            Remove-Item -LiteralPath $rulesetsErr -Force
        }
    }

    if ($LASTEXITCODE -ne 0) {
        Write-Error "Failed to fetch rulesets (exit code $LASTEXITCODE). gh stderr: $errText"
        exit 1
    }

    $rulesets = $rulesetsJson | ConvertFrom-Json
} catch {
    Write-Error "Failed to fetch rulesets: $($_.Exception.Message)"
    exit 1
}

if (-not $rulesets -or $rulesets.Count -eq 0) {
    Write-Host "No rulesets found for $Repository. Nothing to fix." -ForegroundColor Green
    exit 0
}

# Build the plan
$plan = @()
$targetRulesetName = "Protect main branch"

Write-Host "`nFound $($rulesets.Count) ruleset(s):" -ForegroundColor Cyan
Write-Host ""

foreach ($ruleset in $rulesets) {
    $status = if ($ruleset.enforcement -eq "disabled") { "disabled" } else { $ruleset.enforcement }
    Write-Host "  [$($ruleset.id)] $($ruleset.name) (enforcement: $status)" -ForegroundColor Gray

    $actions = @()

    # If this is the target name, rename it
    if ($ruleset.name -eq $targetRulesetName) {
        $actions += @{
            type        = "rename"
            description = "Rename '$($ruleset.name)' -> '$($ruleset.name) (old)'"
            newName     = "$($ruleset.name) (old)"
        }
    }

    # If not already disabled, disable it
    if ($ruleset.enforcement -ne "disabled") {
        $actions += @{
            type        = "disable"
            description = "Disable '$($ruleset.name)' (currently: $status)"
        }
    }

    if ($actions.Count -gt 0) {
        $plan += @{
            ruleset = $ruleset
            actions = $actions
        }
    }
}

Write-Host ""

# Present the plan
if ($plan.Count -eq 0) {
    Write-Host "All rulesets are already disabled and none need renaming. Nothing to do." -ForegroundColor Green
    exit 0
}

# Setup-BranchRuleset.ps1 creates the replacement. It deletes itself after its first successful run,
# so check for it before changing anything rather than after the old rulesets are already disabled.
$setupScript = Join-Path $PSScriptRoot "Setup-BranchRuleset.ps1"
if (-not (Test-Path -LiteralPath $setupScript)) {
    Write-Host "Setup-BranchRuleset.ps1 not found next to this script ($setupScript)." -ForegroundColor Red
    Write-Host "It creates the replacement ruleset, so nothing was changed. Restore it from the template and re-run." -ForegroundColor Yellow
    exit 1
}

Write-Host "Planned changes:" -ForegroundColor Yellow
Write-Host ""

$stepNumber = 1
foreach ($item in $plan) {
    foreach ($action in $item.actions) {
        Write-Host "  $stepNumber. $($action.description)" -ForegroundColor White
        $stepNumber++
    }
}
Write-Host ""
Write-Host "Order: rename first (the old ruleset stays active), then create the new '$targetRulesetName' ruleset" -ForegroundColor Gray
Write-Host "with Setup-BranchRuleset.ps1, then disable only after the new ruleset is verified active." -ForegroundColor Gray

Write-Host ""

# Prompt for confirmation
if ($Force) {
    Write-Host "Auto-confirmed via -Force flag." -ForegroundColor Green
} else {
    $response = Read-Host "Proceed with these changes? (y/N)"
    if ($response -ne 'y' -and $response -ne 'Y') {
        Write-Host "Cancelled. No changes were made." -ForegroundColor Yellow
        exit 0
    }
}

Write-Host ""

# Execute the plan
function Invoke-RulesetUpdate {
    # PUTs a partial ruleset update. Returns $true on success.
    param([object]$RulesetId, [hashtable]$Payload, [string]$Description)

    Write-Host "  Updating ruleset [$RulesetId]: $Description..." -ForegroundColor Cyan
    $tempFile = [System.IO.Path]::GetTempFileName()
    $Payload | ConvertTo-Json -Depth 5 | Out-File -FilePath $tempFile -Encoding utf8NoBOM
    try {
        $result = gh api `
            --method PUT `
            -H "Accept: application/vnd.github+json" `
            -H "X-GitHub-Api-Version: 2022-11-28" `
            "/repos/$Repository/rulesets/$RulesetId" `
            --input $tempFile 2>&1

        if ($LASTEXITCODE -eq 0) {
            Write-Host "  Done." -ForegroundColor Green
            return $true
        }
        Write-Host "  Failed: $result" -ForegroundColor Red
        return $false
    } catch {
        Write-Host "  Error: $($_.Exception.Message)" -ForegroundColor Red
        return $false
    } finally {
        if (Test-Path $tempFile) {
            Remove-Item $tempFile -Force
        }
    }
}

function Undo-Rename {
    # Gives every ruleset renamed in step 1 its original name back. Returns the number of failures.
    param([object[]]$Renamed)

    $undoErrors = 0
    foreach ($r in $Renamed) {
        if (-not (Invoke-RulesetUpdate -RulesetId $r.id -Payload @{ name = $r.name } -Description "Revert rename -> '$($r.name)'")) { $undoErrors++ }
    }
    return $undoErrors
}

function Exit-WithoutDisabling {
    # Reverts the renames and stops. Nothing has been disabled at this point, so the old rulesets
    # keep protecting the branch.
    param([string]$Reason, [object[]]$Renamed)

    Write-Host ""
    Write-Host $Reason -ForegroundColor Red
    if (@($Renamed).Count -gt 0) {
        Write-Host "Reverting the rename so the existing ruleset keeps its name..." -ForegroundColor Yellow
        $undoErrors = Undo-Rename -Renamed $Renamed
        if ($undoErrors -gt 0) {
            Write-Host "$undoErrors rename(s) could not be reverted; rename them back by hand at https://github.com/$Repository/settings/rules" -ForegroundColor Red
        }
    }
    Write-Host "No ruleset was disabled; the existing rulesets still protect the branch." -ForegroundColor Yellow
    exit 1
}

$originalIds = @($rulesets | ForEach-Object { $_.id })

# Step 1: rename only. Enforcement is left as it is, so the old ruleset keeps protecting the branch
# while it is out of the way of the new one's name.
Write-Host "Step 1: rename" -ForegroundColor Cyan
$renamed = @()
foreach ($item in $plan) {
    $rename = $item.actions | Where-Object { $_.type -eq "rename" } | Select-Object -First 1
    if (-not $rename) { continue }
    if (Invoke-RulesetUpdate -RulesetId $item.ruleset.id -Payload @{ name = $rename.newName } -Description $rename.description) {
        $renamed += @{ id = $item.ruleset.id; name = $item.ruleset.name }
    } else {
        Exit-WithoutDisabling -Reason "Renaming '$($item.ruleset.name)' failed." -Renamed $renamed
    }
}

# Step 2: create the replacement, then verify it through the API rather than trusting the exit code
# alone (Setup-BranchRuleset.ps1 exits 0 when its own prompt is answered 'no').
Write-Host ""
Write-Host "Step 2: running Setup-BranchRuleset.ps1 to create a fresh ruleset..." -ForegroundColor Cyan
Write-Host ""
$global:LASTEXITCODE = 0
try {
    & $setupScript -Repository $Repository
    $setupExit = $LASTEXITCODE
} catch {
    Write-Host "Setup-BranchRuleset.ps1 threw: $($_.Exception.Message)" -ForegroundColor Red
    $setupExit = 1
}
if ($setupExit -ne 0) {
    Exit-WithoutDisabling -Reason "Setup-BranchRuleset.ps1 failed (exit code $setupExit)." -Renamed $renamed
}

Write-Host ""
Write-Host "Verifying the new '$targetRulesetName' ruleset..." -ForegroundColor Cyan
$verifyErr = [System.IO.Path]::GetTempFileName()
try {
    $verifyJson = gh api `
        -H "Accept: application/vnd.github+json" `
        -H "X-GitHub-Api-Version: 2022-11-28" `
        "/repos/$Repository/rulesets?per_page=100" `
        2> $verifyErr
    $verifyExit = $LASTEXITCODE
} finally {
    Remove-Item -LiteralPath $verifyErr -Force -ErrorAction SilentlyContinue
}
$newRuleset = $null
if ($verifyExit -eq 0) {
    try {
        $newRuleset = @($verifyJson | ConvertFrom-Json) |
            Where-Object { $_.name -eq $targetRulesetName -and $_.enforcement -eq "active" -and $originalIds -notcontains $_.id } |
            Select-Object -First 1
    } catch {
        $newRuleset = $null
    }
}
if (-not $newRuleset) {
    Exit-WithoutDisabling -Reason "No new active '$targetRulesetName' ruleset was found after Setup-BranchRuleset.ps1 ran." -Renamed $renamed
}
Write-Host "  Found [$($newRuleset.id)] $($newRuleset.name) (enforcement: active)." -ForegroundColor Green

# Step 3: the replacement is active, so the existing rulesets can now be disabled.
Write-Host ""
Write-Host "Step 3: disable" -ForegroundColor Cyan
$errors = 0
foreach ($item in $plan) {
    $disable = $item.actions | Where-Object { $_.type -eq "disable" } | Select-Object -First 1
    if (-not $disable) { continue }
    if (-not (Invoke-RulesetUpdate -RulesetId $item.ruleset.id -Payload @{ enforcement = "disabled" } -Description $disable.description)) { $errors++ }
}

Write-Host ""

if ($errors -gt 0) {
    Write-Host "$errors action(s) failed. The new ruleset [$($newRuleset.id)] is active; review the errors above." -ForegroundColor Red
    exit 1
}
Write-Host "All changes applied successfully. The new ruleset [$($newRuleset.id)] is active." -ForegroundColor Green
Write-Host "View rulesets at: https://github.com/$Repository/settings/rules" -ForegroundColor Cyan
