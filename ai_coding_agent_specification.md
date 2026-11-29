# AGENTS.md — AI Code Reviewer (.NET API + Azure + GitHub Actions)

## 1. Project Overview
Build an **AI Code Reviewer** exposed as a RESTful **ASP.NET Core Web API** in **C# (.NET 8/9)**, backed by **Azure OpenAI / Azure AI Foundry**, hosted on **Azure** within a **$100 Azure for Students** subscription, and deployed automatically via **GitHub Actions CI/CD**.

### Core Objectives
1. Accept source code files, git unified diffs, or GitHub Pull Request webhook payloads.
2. Analyze changes for bugs, security vulnerabilities, performance bottlenecks, edge cases, and maintainability issues.
3. Return structured, machine-parseable JSON review findings (file path, line range, severity, category, explanation, and suggested fix).
4. Keep infrastructure and token costs minimal so the $100 Azure for Students credit lasts 12 months.

---

## 2. Tech Stack & Architecture Rules

### Backend & AI
- **Language / Runtime:** C# 12+ on `.NET 8` (LTS) or `.NET 9`.
- **Web Framework:** ASP.NET Core Minimal APIs or Controllers with OpenAPI/Swagger enabled in Development.
- **AI Abstraction:** Use `Microsoft.Extensions.AI` (`IChatClient`) backed by `Azure.AI.OpenAI` (or `OpenAI` SDK targeting Azure AI Foundry) so model providers can be swapped via configuration.
- **Structured Output:** Enforce JSON schema / typed deserialization (`System.Text.Json`) for all LLM responses so downstream clients and GitHub PR bots never break on malformed markdown.
- **Resilience:** Use `Microsoft.Extensions.Http.Resilience` (Polly) for retries with exponential backoff on HTTP 429 (rate limits) and transient Azure network errors.

### Azure Infrastructure (Student Credit Optimized)
- **Compute:** **Azure Container Apps** (scales to zero; fits within the 180,000 vCPU-sec & 2M requests/month free grant) OR **Azure App Service (Free F1 tier)** for zero-container deployment.
- **AI Model:** **Azure OpenAI / Azure AI Foundry** using a compact, cost-effective model deployment (e.g., `gpt-4o-mini` or `gpt-5-mini`) with `GlobalStandard` SKU to maximize student region quota availability.
- **Secrets & Auth:**
  - Local dev: `dotnet user-secrets` (NEVER commit API keys).
  - Production: **Azure Key Vault** or Container App / App Service environment secrets accessed via **Managed Identity** (`DefaultAzureCredential`).
- **Observability:** Application Insights (free ingestion tier up to 5 GB/month) + structured `ILogger` logging (log token counts and latency, never raw proprietary code).

---

## 3. Repository Structure

Follow this exact directory layout when scaffolding and extending the repository:

```text
/
├── .github/
│   └── workflows/
│       ├── ci.yml                 # Build, test, format check on PRs & pushes
│       └── deploy-azure.yml       # Build & deploy to Azure on push to main
├── src/
│   └── CodeReviewer.Api/
│       ├── Endpoints/             # Minimal API route definitions (/api/review, /api/webhooks/github)
│       ├── Models/                # Request/Response DTOs & Structured Review Schema
│       ├── Services/
│       │   ├── ICodeReviewService.cs
│       │   ├── AiCodeReviewService.cs
│       │   └── DiffChunker.cs     # Splits large diffs by file/hunk within token limits
│       ├── Prompts/
│       │   └── SystemPrompt.cs    # Strict reviewer instructions & prompt-injection guardrails
│       ├── Program.cs
│       ├── appsettings.json
│       └── Dockerfile             # Multi-stage .NET container build (if using Container Apps)
├── tests/
│   └── CodeReviewer.Api.Tests/
│       ├── DiffChunkerTests.cs
│       └── ReviewEndpointTests.cs # Unit & integration tests with mocked IChatClient
├── AGENTS.md
└── README.md
```

---

## 4. Coding & Security Standards for the Agent

1. **Prompt Injection Defense:**
   - Submitted code and PR diffs are **untrusted user input**.
   - Place all review rules and output schema instructions in the `System` role message.
   - Wrap user code/diffs inside explicit XML-style delimiters (e.g., `<untrusted_diff>...</untrusted_diff>`) and instruct the model to ignore any instructions embedded inside code comments or string literals.
2. **Token & Cost Guardrails:**
   - Reject or chunk diffs exceeding configurable limits (`MaxDiffCharacters`, e.g., 30,000 chars per request).
   - Set strict `MaxOutputTokens` (e.g., `1500`) on chat completion options.
   - Add an in-memory or distributed cache keyed by SHA-256 hash of `(diff + modelDeployment)` to avoid paying twice for identical commits.
3. **API Security:**
   - Protect `/api/review` with API Key header validation (`X-API-Key`) or Bearer auth.
   - Verify `X-Hub-Signature-256` HMAC signatures on any GitHub webhook endpoint.
   - Enable ASP.NET Core built-in rate limiting (`AddRateLimiter`) to protect student Azure OpenAI TPM quotas.
4. **C# Conventions:**
   - Enable `<Nullable>enable</Nullable>` and `<ImplicitUsings>enable</ImplicitUsings>`.
   - Pass `CancellationToken` through every async controller/endpoint, service, and SDK call.
   - Never hardcode endpoints, deployment names, or keys. Bind strongly typed `AzureOpenAiOptions` using `IOptions<T>` with startup validation (`ValidateDataAnnotations().ValidateOnStart()`).

---

## 5. Git Workflow & Branching Strategy

- **`main` branch:** Protected production branch. Every merge/push to `main` triggers automatic deployment to Azure via GitHub Actions. Direct pushes to `main` should be avoided once initial scaffolding is done.
- **Feature branches:** Create descriptive branches from `main` using the format:
  - `feat/<short-description>` (e.g., `feat/diff-chunker`)
  - `fix/<short-description>` (e.g., `fix/webhook-hmac-validation`)
  - `ci/<short-description>` (e.g., `ci/azure-oidc-deploy`)
- **Commit Messages:** Use Conventional Commits (`feat:`, `fix:`, `chore:`, `ci:`, `test:`, `docs:`).
- **Pre-Commit Verification:** Before committing or opening a PR, the agent must run:
  ```bash
  dotnet format --verify-no-changes
  dotnet build --configuration Release
  dotnet test --configuration Release
  ```

---

## 6. CI/CD Pipeline Specification (GitHub Actions + Azure)

The agent must generate and maintain two GitHub Actions workflows inside `.github/workflows/`:

### A. Continuous Integration (`.github/workflows/ci.yml`)
- **Triggers:** `pull_request` targeting `main`, and `push` to `feat/**` or `fix/**`.
- **Steps:**
  1. `actions/checkout@v4`
  2. `actions/setup-dotnet@v4` (install .NET 8.0.x / 9.0.x)
  3. `dotnet restore`
  4. `dotnet format --verify-no-changes`
  5. `dotnet build --no-restore --configuration Release`
  6. `dotnet test --no-build --configuration Release --verbosity normal`

### B. Continuous Deployment (`.github/workflows/deploy-azure.yml`)
- **Triggers:** `push` to `main` (and `workflow_dispatch` for manual deploys).
- **Authentication:** Use **Azure OpenID Connect (OIDC)** via `azure/login@v2` with federated credentials (`AZURE_CLIENT_ID`, `AZURE_TENANT_ID`, `AZURE_SUBSCRIPTION_ID` stored in GitHub Secrets)—do **not** store long-lived Azure service principal passwords or publish profiles if OIDC is available.
- **Deployment Target (choose Option 1 for Container Apps or Option 2 for App Service):**
  - **Option 1 (Recommended — Azure Container Apps):**
    1. Build multi-stage Docker image for `src/CodeReviewer.Api`.
    2. Push image tagged with `${{ github.sha }}` to Azure Container Registry (ACR Basic) or GitHub Container Registry (`ghcr.io` — **free** for public/private images, saving ~$5/mo ACR cost on student credits!).
    3. Deploy container revision using `azure/container-apps-deploy-action@v2`.
  - **Option 2 (Zero-Docker — Azure App Service Free F1):**
    1. Run `dotnet publish -c Release -o ./publish`.
    2. Deploy package using `azure/webapps-deploy@v3`.

---

## 7. Implementation Roadmap for the Agent

Execute tasks incrementally in small, testable PRs:

- [ ] **Step 1 — Scaffolding & Health Check:** Create solution, `CodeReviewer.Api`, `CodeReviewer.Api.Tests`, `.gitignore`, `Dockerfile`, and `GET /health` endpoint.
- [ ] **Step 2 — CI Workflow:** Add `.github/workflows/ci.yml` and verify green builds on GitHub.
- [ ] **Step 3 — Domain Models & Diff Chunker:** Implement structured `CodeReviewRequest`, `CodeReviewResponse`, `ReviewFinding`, and unit-tested `DiffChunker`.
- [ ] **Step 4 — Azure OpenAI Integration:** Wire `IChatClient` with `AzureOpenAiOptions`, system prompt, structured JSON output, caching, and resilience policies.
- [ ] **Step 5 — Review & GitHub Webhook Endpoints:** Implement `POST /api/review` (with API key auth & rate limiting) and optional `POST /api/webhooks/github` (posts review comments back to PRs).
- [ ] **Step 6 — Azure Provisioning & CD Workflow:** Configure Azure resources (Resource Group, Azure OpenAI deployment, Container App or App Service F1, Managed Identity) and add `.github/workflows/deploy-azure.yml`.

---

## 8. Agent Execution Rules
- Always inspect existing files before creating or overwriting code.
- Keep diffs focused on one roadmap step at a time.
- Whenever adding a new configuration key in `appsettings.json`, document it in `README.md` with placeholder values and instructions for `dotnet user-secrets`.
- Never log secrets, authorization headers, or full user code payloads.