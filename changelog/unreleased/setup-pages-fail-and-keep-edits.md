type: internal

`Setup-GitHubPages.ps1` now exits 1 and keeps itself when a step fails instead of reporting success and self-deleting, and creates the `gh-pages` branch without switching branches, so uncommitted changes (including its own DocFX placeholder edits) are no longer discarded.
