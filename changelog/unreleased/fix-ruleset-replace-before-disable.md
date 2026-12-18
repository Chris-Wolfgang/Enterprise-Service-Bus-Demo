type: internal

`Fix-BranchRuleset.ps1` now creates and verifies the new `Protect main branch` ruleset before disabling the existing rulesets; if `Setup-BranchRuleset.ps1` is missing, fails or creates nothing, it reverts its rename, disables nothing and exits 1, so `main` is never left unprotected.
