type: internal

`Setup-BranchRuleset.ps1` now honours an explicit `-Repository` (including this repository's own name) and only auto-detects the repository when none is given, so a run from another clone no longer creates the ruleset in the wrong repository.
