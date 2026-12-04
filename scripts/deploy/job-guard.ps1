# Job-started hook of the Nexo server runner (ACTIONS_RUNNER_HOOK_JOB_STARTED).
# install-runner.ps1 copies it outside the repo (read-only for the runner account) and fills in the repository.
# The runner may run only a manual dispatch of deploy-bridge.yml from main of this repository: every other job
# (fork pull requests, pushes, other workflows or branches) fails here, before its first step.
$repository = '__REPOSITORY__'
$allowedWorkflow = "$repository/.github/workflows/deploy-bridge.yml@refs/heads/main"

$checks = [ordered]@{
    repository = ($env:GITHUB_REPOSITORY -eq $repository)
    event      = ($env:GITHUB_EVENT_NAME -eq 'workflow_dispatch')
    workflow   = ($env:GITHUB_WORKFLOW_REF -eq $allowedWorkflow)
}
$failed = @($checks.Keys | Where-Object { -not $checks[$_] })
if ($failed.Count -gt 0) {
    Write-Host "Refused by the Nexo server runner guard ($($failed -join ', ')): repository=$env:GITHUB_REPOSITORY event=$env:GITHUB_EVENT_NAME workflow=$env:GITHUB_WORKFLOW_REF"
    exit 1
}

Write-Host "Runner guard: manual deploy of $repository allowed (actor $env:GITHUB_ACTOR)"
exit 0
