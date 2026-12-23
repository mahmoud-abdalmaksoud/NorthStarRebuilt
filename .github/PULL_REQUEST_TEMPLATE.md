## Summary

<!-- Briefly describe what this PR changes and why. -->

## Related Issue(s)

<!-- e.g., Closes #123 -->

## Type of Change

- [ ] `feat` — New feature or enhancement
- [ ] `fix` — Bug fix
- [ ] `docs` — Documentation only
- [ ] `refactor` — Code change that neither fixes a bug nor adds a feature
- [ ] `test` — Adding or updating tests
- [ ] `ci` / `chore` — Build, CI/CD, tooling, or maintenance

## Verification Performed

- [ ] `./scripts/ci/verify-local.ps1` (or `bash scripts/ci/run-tests.sh fast` & `security`)
- [ ] EF Core migration drift check (`-IncludeEfDriftCheck` / `validate-ef-migrations.sh check`) — *if any `DbContext` model changed*
- [ ] Integration tests (`-IncludeIntegration`) — *if applicable*
- [ ] Docs-only change (verified relative Markdown links and formatting)

## Checklist

- [ ] Changes are minimal, focused, and follow module boundaries under `src/`
- [ ] Commit messages follow Conventional Commits
- [ ] `packages.lock.json` updated (if dependencies changed)
- [ ] Documentation updated where behavior, paths, or commands changed
- [ ] No secrets, `.env` values, or credentials committed
- [ ] No security vulnerability details disclosed publicly (see `SECURITY.md`)
