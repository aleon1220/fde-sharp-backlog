## Summary

<!-- Concise summary of the problem solved, architecture impact, and scope of this PR. -->

## Linked Issues & Milestone

<!-- Use Closes #<n> / Fixes #<n> / Resolves #<n> so project-sync.yml transitions issues automatically. -->
* Closes #

## Changes Included

* ...

## Mandatory Engineering & Verification Checklist

* [ ] **Lockfile Restore:** `dotnet restore SmartBacklogAssistant.slnx --locked-mode` passes (or `--force-evaluate` used intentionally with updated `packages.lock.json` committed).
* [ ] **Zero-Warning Release Build:** `dotnet build SmartBacklogAssistant.slnx -c Release -p:TreatWarningsAsErrors=true --no-restore` reports `0` warnings and `0` errors.
* [ ] **Full Grouped Test Suite:** `./scripts/test.sh -c Release --no-build` (Linux/macOS) and/or `.\scripts\test.ps1 -Configuration Release -NoBuild` (Windows, PowerShell 5.1-safe) pass `100%` isolated from host env vars and `TERM=dumb`.
* [ ] **PowerShell Script ASCII Invariant:** Any modified `scripts/*.ps1` files remain pure 7-bit ASCII without a UTF-8 BOM and parse cleanly with PowerShell `Parser::ParseFile`.
* [ ] **Headless CLI Smoke Checks:** Verified `TERM=dumb` runs of `status`, `config --show`, `draft --preview --offline --non-interactive`, and `process all --dry-run --offline --non-interactive`.
* [ ] **Docs & Schema Parity:** Updated affected guides in `docs/`, `docs/project/{BACKLOG,PLAN}.md`, `docs/archive.md`, and `schemas/settings.{schema,example}.json` if settings changed; retained minimalist `README.md`, `* ` bullets + fenced ```` ```bash ```` blocks in CI-checked guides, and `0` broken relative Markdown links.
* [ ] **Secret Hygiene:** Confirmed zero plaintext API keys/tokens appear in source code, `settings.json`, test fixtures, or terminal/CI outputs (`SecretRedactor` verified).
