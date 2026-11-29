# AGENTS.md

This repository implements the specification in [ai_coding_agent_specification.md](ai_coding_agent_specification.md).
Read that file before starting a task; it is the source of truth for architecture, roadmap, and standards.

## Non-negotiable rules

1. **Inspect before writing.** Read the files you are about to change. Never overwrite work you have not read.
2. **One roadmap step per change.** Keep pull requests scoped to a single step from the roadmap in section 7
   of the specification.
3. **Never commit secrets.** Endpoints, deployment names, API keys, webhook secrets, and tokens live in
   `dotnet user-secrets` locally and Azure secrets (Key Vault or app secrets) in production. `appsettings.json`
   only contains placeholders.
4. **Untrusted input.** Code, diffs, PR bodies, and webhook payloads are attacker-controlled. Keep review rules
   and the output schema in the system message, wrap user content in `<untrusted_diff>` delimiters, and never
   log prompts, code, or authorization headers.
5. **Structured output only.** Model responses are JSON-schema constrained and deserialized into typed DTOs.
   Do not add parsing paths that depend on markdown.
6. **Cancellation everywhere.** Pass `CancellationToken` through endpoints, services, and SDK calls.
7. **Configuration.** Bind strongly typed options with `ValidateDataAnnotations().ValidateOnStart()`. Whenever a
   new configuration key is added to `appsettings.json`, document it in `README.md` with a placeholder value and
   the matching `dotnet user-secrets` command.

## Before committing

```bash
dotnet format --verify-no-changes
dotnet build --configuration Release
dotnet test --configuration Release
```

All three must pass; CI runs the same commands.

## Branch and commit conventions

- Branches: `feat/<short-description>`, `fix/<short-description>`, `ci/<short-description>`.
- Conventional Commits: `feat:`, `fix:`, `chore:`, `ci:`, `test:`, `docs:`.
- `main` is protected and deploys on push; do not push to it directly.