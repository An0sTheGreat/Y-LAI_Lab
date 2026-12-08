# Publishes the launcher to dist\. dist\*.exe is stored with Git LFS (.gitattributes), so commit and push it to ship it:
# other machines get it with git pull (Git LFS must be installed there; Git for Windows includes it).
if (Get-Process 'Y-LAI Lab', 'Agent Orchestrator' -ErrorAction SilentlyContinue) {
    Write-Error 'Close Y-LAI Lab first: a running exe cannot be overwritten.'
    exit 1
}
# The SDK stamps the commit it builds from into the exe (1.1.0+<sha>): the in-app updater's version (Updater.cs). Each publish
# needs its notes in CHANGELOG.md first, under a heading that starts with that commit's first 7 characters.
$sha = (git -C $PSScriptRoot rev-parse HEAD).Trim()
if (-not (Select-String -Path "$PSScriptRoot\CHANGELOG.md" -Pattern "^## $($sha.Substring(0, 7))" -Quiet)) {
    Write-Error "CHANGELOG.md has no section for $($sha.Substring(0, 7)): add one first."
    exit 1
}
dotnet publish "$PSScriptRoot\launcher\AgentOrchestrator\AgentOrchestrator.csproj" -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o "$PSScriptRoot\dist"
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
# ponytail: the old name stays for the transition (old copies' updater restarts it; it forwards to Y-LAI Lab.exe). Drop it once every PC has updated.
Copy-Item "$PSScriptRoot\dist\Y-LAI Lab.exe" "$PSScriptRoot\dist\Agent Orchestrator.exe" -Force
