# AI Code Reviewer

RESTful ASP.NET Core 8 API that reviews source code, git diffs, and GitHub pull requests with an Azure OpenAI
deployment, returning structured JSON findings (file, line range, severity, category, explanation, suggested fix).

Built to run inside a **$100 Azure for Students** subscription: scale-to-zero Azure Container Apps, a small
`GlobalStandard` model deployment, response caching, diff chunking, and hard token caps.

---

## Architecture

```text
POST /api/review ─────────────► API key auth ─► rate limiter ─► DiffChunker ─► IChatClient ─► JSON findings
POST /api/webhooks/github ────► HMAC verify ─► Channel queue ─► BackgroundService ─► GitHub review comment
GET  /health ─────────────────► anonymous liveness probe
```

- `Microsoft.Extensions.AI` `IChatClient` behind `Azure.AI.OpenAI`, so the model provider is swappable via configuration.
- All model output is JSON-schema constrained and deserialized into typed DTOs.
- Diffs are chunked by file/hunk under `Review:MaxDiffCharacters`, capped at `Review:MaxChunks`.
- Identical `(diff + deployment + focus areas)` payloads are served from an in-memory cache keyed by SHA-256.
- Untrusted code is wrapped in `<untrusted_diff>` delimiters with explicit prompt-injection guardrails.

### Repository layout

```text
.github/workflows/ci.yml            Build, format check, test on PRs
.github/workflows/deploy-azure.yml  Container image to ghcr.io, then Container Apps
infra/provision-azure.sh            Idempotent az CLI provisioning for the whole stack
src/CodeReviewer.Api/
  Endpoints/                        /health, /api/review, /api/webhooks/github
  Models/                           DTOs, enums, strongly typed options
  Prompts/SystemPrompt.cs           Reviewer rules and injection guardrails
  Services/                         DiffChunker, AiCodeReviewService, API key auth, GitHub pipeline
  Dockerfile                        Multi-stage build, non-root, port 8080
tests/CodeReviewer.Api.Tests/       Chunker, service, endpoint, and webhook tests
```

---

## Prerequisites

- .NET SDK 8.0.4xx (`global.json` pins the feature band)
- Docker (optional, for the container build)
- Azure CLI + an Azure subscription (only needed for deployment)

If `dotnet` is not installed on Linux/macOS:

```bash
curl -sSL https://dot.net/v1/dotnet-install.sh -o /tmp/dotnet-install.sh
bash /tmp/dotnet-install.sh --channel 8.0 --install-dir "$HOME/.dotnet"
export PATH="$HOME/.dotnet:$PATH"
```

---

## Run locally

```bash
dotnet restore
dotnet user-secrets --project src/CodeReviewer.Api set "AzureOpenAi:Endpoint" "https://<resource>.openai.azure.com/"
dotnet user-secrets --project src/CodeReviewer.Api set "AzureOpenAi:Deployment" "gpt-4o-mini"
dotnet user-secrets --project src/CodeReviewer.Api set "AzureOpenAi:ApiKey" "<key>"   # omit to use DefaultAzureCredential
dotnet user-secrets --project src/CodeReviewer.Api set "ApiAuth:ApiKey" "<32+ char secret>"

dotnet run --project src/CodeReviewer.Api
curl -s http://localhost:5285/health
```

Swagger UI is enabled in Development only.

### Call the review endpoint

```bash
curl -s -X POST http://localhost:5285/api/review \
  -H "Content-Type: application/json" \
  -H "X-API-Key: <32+ char secret>" \
  -d '{"diff": "diff --git a/src/A.cs b/src/A.cs\n--- a/src/A.cs\n+++ b/src/A.cs\n@@ -1,2 +1,3 @@\n var x = 1;\n+var y = x.Null();"}'
```

Response shape:

```json
{
  "reviewId": "5b0f...",
  "createdAt": "2026-01-01T00:00:00+00:00",
  "model": "gpt-4o-mini",
  "summary": "Adds a helper call that can dereference null.",
  "findings": [
    {
      "file": "src/A.cs",
      "startLine": 3,
      "endLine": 3,
      "severity": "High",
      "category": "Bug",
      "title": "Possible null dereference",
      "explanation": "x.Null() can return null and the value is used immediately.",
      "suggestion": "Guard with a null check before use.",
      "confidence": 0.8
    }
  ],
  "usage": { "promptTokens": 812, "completionTokens": 143, "latencyMs": 1240 },
  "chunkCount": 1,
  "truncated": false
}
```

Request fields: `diff` **or** `files: [{ path, content }]`, plus optional `languageHint`, `focusAreas`,
`modelDeployment`. Status codes: `200` reviewed, `400` invalid input, `401` bad/missing API key,
`429` rate limited, `502` model could not produce a usable review, `503` the API has no model configuration
(`AzureOpenAi:Endpoint` empty).

---

## Configuration

Every key can be set in `appsettings.json`, an environment variable (`Section__Key`), or user secrets.
Placeholder values live in `src/CodeReviewer.Api/appsettings.json`; secrets must never be committed.

| Key | Default | Purpose |
| --- | --- | --- |
| `AzureOpenAi:Endpoint` | `""` | Resource endpoint. Required before `/api/review` works. |
| `AzureOpenAi:Deployment` | `gpt-4o-mini` | Model deployment name. |
| `AzureOpenAi:ApiKey` | `""` | Local development only. Empty means `DefaultAzureCredential` (managed identity). |
| `AzureOpenAi:MaxOutputTokens` | `1500` | Hard cap per model call. |
| `AzureOpenAi:Temperature` | `0.1` | Reviewer determinism. |
| `ApiAuth:ApiKey` | `""` | Secret required in `X-API-Key`. Minimum 32 characters, validated at startup. |
| `Review:MaxDiffCharacters` | `30000` | Character budget per model call. |
| `Review:MaxChunks` | `8` | Maximum model calls per request; extra chunks are dropped and flagged `truncated`. |
| `Review:MaxConcurrentChunks` | `3` | Parallel chunk reviews. |
| `Review:CacheMinutes` | `1440` | Review cache lifetime; `0` disables caching. |
| `Review:MaxRequestBodyCharacters` | `400000` | Guardrail mirrored from the 5 MB Kestrel limit. |
| `RateLimiting:PermitLimit` | `10` | Requests per window, partitioned by API key hash. |
| `RateLimiting:WindowMinutes` | `1` | Fixed window length. |
| `GitHub:Enabled` | `false` | Enables webhook processing and review posting. |
| `GitHub:WebhookSecret` | `""` | Secret used to verify `X-Hub-Signature-256`. Required when enabled. |
| `GitHub:Token` | `""` | GitHub token with `pull-requests: write`. Required when enabled. |
| `GitHub:MaxQueuedReviews` | `20` | Bounded queue depth; oldest job is dropped when full. |
| `GitHub:InlineComments` | `true` | Post per-finding inline comments in addition to the summary. |
| `ApplicationInsights:ConnectionString` | `""` | Telemetry is enabled only when set. |

Local examples:

```bash
dotnet user-secrets --project src/CodeReviewer.Api set "GitHub:WebhookSecret" "<random secret>"
dotnet user-secrets --project src/CodeReviewer.Api set "GitHub:Token" "<fine-grained PAT with Pull requests: Read and write>"
dotnet user-secrets --project src/CodeReviewer.Api set "GitHub:Enabled" "true"
```

In Azure the same keys are environment variables, e.g. `AzureOpenAi__Endpoint`,
`ApiAuth__ApiKey=secretref:api-key`, `ApplicationInsights__ConnectionString`.

---

## Verify before committing

```bash
dotnet format --verify-no-changes
dotnet build --configuration Release
dotnet test --configuration Release
```

CI runs exactly these four steps (`.github/workflows/ci.yml`) on every pull request to `main`.

---

## Deploy to Azure

1. Provision everything (resource group, Azure OpenAI + deployment, Log Analytics, Container Apps
   environment, container app with system-assigned identity and the `Cognitive Services OpenAI User` role,
   Application Insights, secrets, environment variables):

   ```bash
   az login
   GITHUB_REPOSITORY="<owner>/<repo>" ./infra/provision-azure.sh
   ```

   The script prints the app URL, the generated review API key, the OIDC commands, the `gh secret set`
   commands, and the webhook registration values.

2. Create the OIDC federated credentials and store the GitHub Actions secrets (commands are printed by the
   script). No long-lived Azure credentials are used by CI/CD.

3. Make the `ghcr.io/<owner>/<repo>` package public once, after the first image push, so Container Apps can
   pull it without registry credentials. Otherwise configure registry credentials:

   ```bash
   az containerapp registry set -n code-reviewer-app -g ai-code-reviewer-rg \
     --server ghcr.io --username <github-user> --password <read-only-pat>
   ```

4. Merge to `main`. `.github/workflows/deploy-azure.yml` builds the image, pushes
   `ghcr.io/<owner>/<repo>:<sha>`, logs in with OIDC, and deploys the revision. `workflow_dispatch` is
   available for manual redeploys.

### GitHub pull request reviews

Add a webhook (Settings > Webhooks): payload URL `https://<app-fqdn>/api/webhooks/github`,
content type `application/json`, a long random secret, event **Pull requests**. Then set
`GitHub__WebhookSecret`, `GitHub__Token`, and `GitHub__Enabled=true` on the container app:

```bash
az containerapp secret set -n code-reviewer-app -g ai-code-reviewer-rg \
  --secrets github-webhook=<secret> github-token=<pat>
az containerapp update -n code-reviewer-app -g ai-code-reviewer-rg \
  --set-env-vars GitHub__Enabled=true \
    GitHub__WebhookSecret=secretref:github-webhook \
    GitHub__Token=secretref:github-token
```

The webhook verifies the HMAC signature, answers `202` immediately, and posts a `COMMENT` review with
inline comments from a background worker.

---

## Cost guardrails

- Azure Container Apps with `min-replicas 0` and a 0.5 vCPU / 1 GiB cap, inside the monthly free grant.
- No Azure Container Registry: images live in the free GitHub Container Registry.
- `GlobalStandard` `gpt-4o-mini` deployment with a small TPM allocation; chunk and output-token caps bound
  the cost of any single request.
- SHA-256 response cache prevents paying twice for the same diff and deployment.
- Application Insights is optional and capped by the free ingestion tier; logs contain token counts and
  latency, never source code.

## Security notes

- `ApiAuth:ApiKey` is validated at startup and compared in constant time.
- GitHub webhooks require a valid `X-Hub-Signature-256` HMAC over the raw body.
- Production uses managed identity (`DefaultAzureCredential`); no keys are baked into images.
- Code and diffs are always treated as untrusted input and are wrapped in `<untrusted_diff>` delimiters.
- Errors return ProblemDetails without provider messages, and prompts, tokens, and headers are never logged.