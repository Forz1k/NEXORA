# Internal guard shared by the private RC producer and its hosted installed
# migration. It deliberately matches the existing private-only CI lane, not
# the new public-safe disposable app-local qualification. No repo visibility
# change, credential or release side effect.
function Test-NexoraPrivateInstallerEventShape {
    param([Parameter(Mandatory)]$Event,[Parameter(Mandatory)][string]$EventName,
          [Parameter(Mandatory)][string]$Ref,[Parameter(Mandatory)][string]$Sha)
    try {
        if($Event.repository.full_name -cne 'Forz1k/NEXORA' -or ($Event.repository.private -isnot [bool]) -or $Event.repository.private -ne $true -or
            $Sha -cnotmatch '^[a-f0-9]{40}$'){return $false}
        if($EventName -ceq 'push'){
            return ($Ref -cin @('refs/heads/feature/v22-installer-validation','refs/heads/feature/island2-private-installer')) -and $Event.ref -ceq $Ref -and
                $Event.after -ceq $Sha -and $Event.deleted -is [bool] -and $Event.deleted -eq $false
        }
        if($EventName -ceq 'pull_request'){
            return $Ref -ceq 'refs/pull/41/merge' -and $Event.number -eq 41 -and
                $Event.pull_request.head.ref -ceq 'feature/v18-product-runtime' -and
                $Event.pull_request.head.repo.full_name -ceq 'Forz1k/NEXORA' -and
                $Event.pull_request.base.repo.full_name -ceq 'Forz1k/NEXORA'
        }
        return $false
    }catch{return $false}
}
function Assert-NexoraPrivateInstallerEvent {
    if(!$IsWindows -or ![Environment]::Is64BitProcess -or $env:GITHUB_ACTIONS -cne 'true' -or
        $env:RUNNER_ENVIRONMENT -cne 'github-hosted' -or $env:RUNNER_OS -cne 'Windows' -or
        $env:GITHUB_REPOSITORY -cne 'Forz1k/NEXORA' -or ![IO.Path]::IsPathFullyQualified($env:GITHUB_EVENT_PATH)){
        throw 'Private Windows build job required.'
    }
    $event=Get-Content -LiteralPath $env:GITHUB_EVENT_PATH -Raw | ConvertFrom-Json
    if(!(Test-NexoraPrivateInstallerEventShape -Event $event -EventName $env:GITHUB_EVENT_NAME -Ref $env:GITHUB_REF -Sha $env:GITHUB_SHA)){
        throw 'Private installer event or exact approved branch rejected.'
    }
}
