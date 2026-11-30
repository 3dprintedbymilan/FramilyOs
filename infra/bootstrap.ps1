param(
  [string]$Repo = '3dprintedbymilan/FramilyOs',
  [string]$ResourceGroup = 'rg-framily-prod',
  [string]$Location = 'northeurope'
)
$ErrorActionPreference = 'Stop'
$sub = az account show --query id -o tsv
$tenant = az account show --query tenantId -o tsv

foreach ($ns in 'Microsoft.App','Microsoft.ContainerRegistry','Microsoft.DBforPostgreSQL','Microsoft.KeyVault','Microsoft.OperationalInsights','Microsoft.Storage','Microsoft.ManagedIdentity') {
  az provider register --namespace $ns | Out-Null
}
az group create -n $ResourceGroup -l $Location | Out-Null

$appId = az ad app list --display-name framily-github-deploy --query "[0].appId" -o tsv
if (-not $appId) { $appId = az ad app create --display-name framily-github-deploy --query appId -o tsv }
if (-not (az ad sp list --filter "appId eq '$appId'" --query "[0].id" -o tsv)) { az ad sp create --id $appId | Out-Null }

$cred = @{ name='github-production'; issuer='https://token.actions.githubusercontent.com'; subject="repo:${Repo}:environment:production"; audiences=@('api://AzureADTokenExchange') } | ConvertTo-Json
$tmp = New-TemporaryFile
Set-Content $tmp $cred
az ad app federated-credential create --id $appId --parameters "@$tmp" | Out-Null
Remove-Item $tmp

$scope = "/subscriptions/$sub/resourceGroups/$ResourceGroup"
az role assignment create --assignee $appId --role Contributor --scope $scope | Out-Null
az role assignment create --assignee $appId --role 'User Access Administrator' --scope $scope | Out-Null

$bytes = New-Object byte[] 24
[Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
$pg = 'Fr1-' + [Convert]::ToBase64String($bytes).Replace('/','x').Replace('+','y')

gh api -X PUT "repos/$Repo/environments/production" | Out-Null
gh secret set AZURE_CLIENT_ID --env production --repo $Repo --body $appId
gh secret set AZURE_TENANT_ID --env production --repo $Repo --body $tenant
gh secret set AZURE_SUBSCRIPTION_ID --env production --repo $Repo --body $sub
gh secret set POSTGRES_ADMIN_PASSWORD --env production --repo $Repo --body $pg
gh variable set AZURE_RESOURCE_GROUP --env production --repo $Repo --body $ResourceGroup
Write-Host "Done. Tag a release on main (e.g. v0.0.1) to deploy."
