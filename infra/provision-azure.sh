#!/usr/bin/env bash
# ---------------------------------------------------------------------------
# Provisions the AI Code Reviewer on a student Azure subscription.
# Idempotent: re-run after changing a name, region, or model.
#
# Size, cost, and security notes:
#   * Azure OpenAI is created with the S0 SKU and a small GlobalStandard
#     deployment so the $100 student credit lasts the full year.
#   * Container Apps runs with min-replicas 0 (scale to zero) inside the free
#     monthly grant.
#   * The container app uses a system-assigned managed identity; the API key of
#     the OpenAI resource is never baked into the image.
#
# Configuration (environment variables, defaults in brackets):
#   AZURE_RESOURCE_GROUP      [ai-code-reviewer-rg]
#   AZURE_LOCATION            [swedencentral]
#   OPENAI_ACCOUNT_NAME       [<resource-group>-openai]  must be globally unique
#   MODEL_NAME                [gpt-4o-mini]
#   MODEL_VERSION             [latest]
#   MODEL_DEPLOYMENT          [gpt-4o-mini]
#   MODEL_CAPACITY            [5]     thousands of TPM
#   LOG_ANALYTICS_NAME        [<resource-group>-logs]
#   CONTAINERAPP_ENV_NAME     [<resource-group>-env]
#   CONTAINER_APP_NAME        [code-reviewer-app]
#   API_KEY                   [generated]  value clients send in X-API-Key
#   GITHUB_REPOSITORY         [owner/repo] used when printing OIDC commands
# ---------------------------------------------------------------------------

set -euo pipefail

RESOURCE_GROUP="${AZURE_RESOURCE_GROUP:-ai-code-reviewer-rg}"
LOCATION="${AZURE_LOCATION:-swedencentral}"
OPENAI_ACCOUNT_NAME="${OPENAI_ACCOUNT_NAME:-${RESOURCE_GROUP}-openai}"
MODEL_NAME="${MODEL_NAME:-gpt-4o-mini}"
MODEL_VERSION="${MODEL_VERSION:-latest}"
MODEL_DEPLOYMENT="${MODEL_DEPLOYMENT:-gpt-4o-mini}"
MODEL_CAPACITY="${MODEL_CAPACITY:-5}"
LOG_ANALYTICS_NAME="${LOG_ANALYTICS_NAME:-${RESOURCE_GROUP}-logs}"
CONTAINERAPP_ENV_NAME="${CONTAINERAPP_ENV_NAME:-${RESOURCE_GROUP}-env}"
CONTAINER_APP_NAME="${CONTAINER_APP_NAME:-code-reviewer-app}"
PLACEHOLDER_IMAGE="mcr.microsoft.com/azuredocs/containerapps-helloworld:latest"
GITHUB_REPOSITORY="${GITHUB_REPOSITORY:-<owner>/<repo>}"

API_KEY="${API_KEY:-$(openssl rand -hex 24)}"

log() { printf '\n==> %s\n' "$*"; }

command -v az >/dev/null || { echo "Azure CLI (az) is required." >&2; exit 1; }

if ! az account show >/dev/null 2>&1; then
  echo "Run 'az login' first." >&2
  exit 1
fi

SUBSCRIPTION_ID="$(az account show --query id -o tsv)"
TENANT_ID="$(az account show --query tenantId -o tsv)"

log "Registering resource providers (safe to repeat)"
az provider register --namespace Microsoft.App --wait --only-show-errors
az provider register --namespace Microsoft.CognitiveServices --wait --only-show-errors
az provider register --namespace Microsoft.Insights --wait --only-show-errors

log "Resource group: ${RESOURCE_GROUP} (${LOCATION})"
az group create --name "$RESOURCE_GROUP" --location "$LOCATION" --only-show-errors >/dev/null

log "Azure OpenAI account: ${OPENAI_ACCOUNT_NAME}"
if az cognitiveservices account show --name "$OPENAI_ACCOUNT_NAME" --resource-group "$RESOURCE_GROUP" --only-show-errors >/dev/null 2>&1; then
  echo "Already exists."
else
  az cognitiveservices account create \
    --name "$OPENAI_ACCOUNT_NAME" \
    --resource-group "$RESOURCE_GROUP" \
    --location "$LOCATION" \
    --kind OpenAI \
    --sku S0 \
    --custom-domain "$OPENAI_ACCOUNT_NAME" \
    --yes \
    --only-show-errors >/dev/null
fi

log "Model deployment: ${MODEL_DEPLOYMENT} (${MODEL_NAME}, capacity ${MODEL_CAPACITY})"
if az cognitiveservices account deployment show \
  --name "$OPENAI_ACCOUNT_NAME" \
  --resource-group "$RESOURCE_GROUP" \
  --deployment-name "$MODEL_DEPLOYMENT" \
  --only-show-errors >/dev/null 2>&1; then
  echo "Already exists."
else
  az cognitiveservices account deployment create \
    --name "$OPENAI_ACCOUNT_NAME" \
    --resource-group "$RESOURCE_GROUP" \
    --deployment-name "$MODEL_DEPLOYMENT" \
    --model-name "$MODEL_NAME" \
    --model-version "$MODEL_VERSION" \
    --model-format OpenAI \
    --sku-name GlobalStandard \
    --sku-capacity "$MODEL_CAPACITY" \
    --only-show-errors >/dev/null
fi

OPENAI_ENDPOINT="$(az cognitiveservices account show \
  --name "$OPENAI_ACCOUNT_NAME" \
  --resource-group "$RESOURCE_GROUP" \
  --query properties.endpoint -o tsv)"
OPENAI_ID="$(az cognitiveservices account show \
  --name "$OPENAI_ACCOUNT_NAME" \
  --resource-group "$RESOURCE_GROUP" \
  --query id -o tsv)"

log "Log Analytics workspace: ${LOG_ANALYTICS_NAME}"
az monitor log-analytics workspace create \
  --workspace-name "$LOG_ANALYTICS_NAME" \
  --resource-group "$RESOURCE_GROUP" \
  --location "$LOCATION" \
  --only-show-errors >/dev/null

WORKSPACE_ID="$(az monitor log-analytics workspace show \
  --workspace-name "$LOG_ANALYTICS_NAME" \
  --resource-group "$RESOURCE_GROUP" \
  --query customerId -o tsv)"
WORKSPACE_KEY="$(az monitor log-analytics workspace get-shared-keys \
  --workspace-name "$LOG_ANALYTICS_NAME" \
  --resource-group "$RESOURCE_GROUP" \
  --query primarySharedKey -o tsv)"

log "Application Insights: ${CONTAINER_APP_NAME}-ai"
if az monitor app-insights component show \
  --app "${CONTAINER_APP_NAME}-ai" \
  --resource-group "$RESOURCE_GROUP" \
  --only-show-errors >/dev/null 2>&1; then
  echo "Already exists."
else
  az monitor app-insights component create \
    --app "${CONTAINER_APP_NAME}-ai" \
    --resource-group "$RESOURCE_GROUP" \
    --location "$LOCATION" \
    --application-type web \
    --only-show-errors >/dev/null
fi

APPINSIGHTS_CONNECTION_STRING="$(az monitor app-insights component show \
  --app "${CONTAINER_APP_NAME}-ai" \
  --resource-group "$RESOURCE_GROUP" \
  --query connectionString -o tsv)"

log "Container Apps environment: ${CONTAINERAPP_ENV_NAME}"
if az containerapp env show \
  --name "$CONTAINERAPP_ENV_NAME" \
  --resource-group "$RESOURCE_GROUP" \
  --only-show-errors >/dev/null 2>&1; then
  echo "Already exists."
else
  az containerapp env create \
    --name "$CONTAINERAPP_ENV_NAME" \
    --resource-group "$RESOURCE_GROUP" \
    --location "$LOCATION" \
    --logs-workspace-id "$WORKSPACE_ID" \
    --logs-workspace-key "$WORKSPACE_KEY" \
    --only-show-errors >/dev/null
fi

log "Container app: ${CONTAINER_APP_NAME}"
if az containerapp show \
  --name "$CONTAINER_APP_NAME" \
  --resource-group "$RESOURCE_GROUP" \
  --only-show-errors >/dev/null 2>&1; then
  echo "Already exists."
else
  az containerapp create \
    --name "$CONTAINER_APP_NAME" \
    --resource-group "$RESOURCE_GROUP" \
    --environment "$CONTAINERAPP_ENV_NAME" \
    --image "$PLACEHOLDER_IMAGE" \
    --target-port 8080 \
    --ingress external \
    --min-replicas 0 \
    --max-replicas 2 \
    --cpu 0.5 \
    --memory 1.0Gi \
    --system-assigned \
    --only-show-errors >/dev/null
fi

PRINCIPAL_ID="$(az containerapp show \
  --name "$CONTAINER_APP_NAME" \
  --resource-group "$RESOURCE_GROUP" \
  --query identity.principalId -o tsv)"

if [[ -z "$PRINCIPAL_ID" || "$PRINCIPAL_ID" == "null" ]]; then
  log "Assigning a system-assigned identity"
  az containerapp identity assign \
    --name "$CONTAINER_APP_NAME" \
    --resource-group "$RESOURCE_GROUP" \
    --system-assigned \
    --only-show-errors >/dev/null
  PRINCIPAL_ID="$(az containerapp show \
    --name "$CONTAINER_APP_NAME" \
    --resource-group "$RESOURCE_GROUP" \
    --query identity.principalId -o tsv)"
fi

log "Granting 'Cognitive Services OpenAI User' to the managed identity"
az role assignment create \
  --assignee-object-id "$PRINCIPAL_ID" \
  --assignee-principal-type ServicePrincipal \
  --role "Cognitive Services OpenAI User" \
  --scope "$OPENAI_ID" \
  --only-show-errors >/dev/null 2>&1 || echo "Role assignment already present."

log "Wiring application secrets and settings"
az containerapp secret set \
  --name "$CONTAINER_APP_NAME" \
  --resource-group "$RESOURCE_GROUP" \
  --secrets "api-key=${API_KEY}" \
  --only-show-errors >/dev/null

az containerapp update \
  --name "$CONTAINER_APP_NAME" \
  --resource-group "$RESOURCE_GROUP" \
  --set-env-vars \
    "AzureOpenAi__Endpoint=${OPENAI_ENDPOINT}" \
    "AzureOpenAi__Deployment=${MODEL_DEPLOYMENT}" \
    "ApiAuth__ApiKey=secretref:api-key" \
    "ApplicationInsights__ConnectionString=${APPINSIGHTS_CONNECTION_STRING}" \
    "ASPNETCORE_ENVIRONMENT=Production" \
  --only-show-errors >/dev/null

APP_FQDN="$(az containerapp show \
  --name "$CONTAINER_APP_NAME" \
  --resource-group "$RESOURCE_GROUP" \
  --query properties.configuration.ingress.fqdn -o tsv)"

cat <<EOF

===========================================================================
Provisioning complete.

  Resource group     : ${RESOURCE_GROUP}
  OpenAI endpoint    : ${OPENAI_ENDPOINT}
  Model deployment   : ${MODEL_DEPLOYMENT}
  Container app URL  : https://${APP_FQDN}
  Review API key     : ${API_KEY}

Store the API key in a password manager. It is only shown here.

Next steps
----------
1. Make the container image public so Container Apps can pull it without
   registry credentials (after the first successful deploy):
     GitHub > Packages > ${GITHUB_REPOSITORY} > Package settings > Change visibility: Public
   Alternatively create a read-only PAT and run:
     az containerapp registry set -n ${CONTAINER_APP_NAME} -g ${RESOURCE_GROUP} \\
       --server ghcr.io --username <github-user> --password <read-only-pat>

2. Create the deploy identity (OIDC, no long-lived secrets):
     az ad app create --display-name "${CONTAINER_APP_NAME}-deploy"
     APP_ID=\$(az ad app list --display-name "${CONTAINER_APP_NAME}-deploy" --query "[0].appId" -o tsv)
     az ad sp create --id "\$APP_ID"
     az role assignment create --assignee "\$APP_ID" \\
       --role "Contributor" --scope "/subscriptions/${SUBSCRIPTION_ID}/resourceGroups/${RESOURCE_GROUP}"
     az ad app federated-credential create --id "\$APP_ID" --parameters '{
       "name": "github-main",
       "issuer": "https://token.actions.githubusercontent.com",
       "subject": "repo:${GITHUB_REPOSITORY}:ref:refs/heads/main",
       "audiences": ["api://AzureADTokenExchange"]
     }'
     az ad app federated-credential create --id "\$APP_ID" --parameters '{
       "name": "github-environment-production",
       "issuer": "https://token.actions.githubusercontent.com",
       "subject": "repo:${GITHUB_REPOSITORY}:environment:production",
       "audiences": ["api://AzureADTokenExchange"]
     }'

3. Store the GitHub Actions secrets:
     gh secret set AZURE_CLIENT_ID --body "\$APP_ID"
     gh secret set AZURE_TENANT_ID --body "${TENANT_ID}"
     gh secret set AZURE_SUBSCRIPTION_ID --body "${SUBSCRIPTION_ID}"
     gh secret set AZURE_RESOURCE_GROUP --body "${RESOURCE_GROUP}"
     gh secret set CONTAINER_APP_NAME --body "${CONTAINER_APP_NAME}"

4. Register the pull request webhook (Settings > Webhooks > Add webhook):
     Payload URL : https://${APP_FQDN}/api/webhooks/github
     Content type: application/json
     Secret      : a long random string, then set GitHub__WebhookSecret and
                   GitHub__Token as container app secrets and GitHub__Enabled=true.
     Events      : Pull requests
===========================================================================
EOF