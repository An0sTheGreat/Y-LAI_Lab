# Publishes the launcher: builds it into dist\ and uploads the exe to a GitHub pre-release (app-<sha7>) that the in-app updater
# downloads. dist\Y-LAI Lab.exe in git is frozen (a pre-commit hook refuses it); publishing needs the commit pushed and `gh` signed in.
if (Get-Process 'Y-LAI Lab', 'Agent Orchestrator' -ErrorAction SilentlyContinue) {
    Write-Error 'Close Y-LAI Lab first: a running exe cannot be overwritten.'
    exit 1
}
# The SDK stamps the commit it builds from into the exe (1.1.0+<sha>): the in-app updater's version (Updater.cs). Each publish
# needs its notes in CHANGELOG.md first, under a heading that starts with that commit's first 7 characters.
$sha = (git -C $PSScriptRoot rev-parse HEAD).Trim()
if (Select-String -Path "$PSScriptRoot\CHANGELOG.md" -Pattern '^## Next publish' -Quiet -Encoding UTF8) {
    Write-Error "CHANGELOG.md still has a '## Next publish' heading: rename it to '## <sha7> $([char]0x2014) <date>' first."
    exit 1
}
if (-not (Select-String -Path "$PSScriptRoot\CHANGELOG.md" -Pattern "^## $($sha.Substring(0, 7))" -Quiet)) {
    Write-Error "CHANGELOG.md has no section for $($sha.Substring(0, 7)): add one first."
    exit 1
}
$sha7 = $sha.Substring(0, 7)
$tag = "app-$sha7"
if (-not (Get-Command gh -ErrorAction SilentlyContinue)) {
    Write-Error 'Install GitHub CLI first: winget install GitHub.cli'
    exit 1
}
gh auth status *> $null
if ($LASTEXITCODE -ne 0) {
    Write-Error 'Sign in to GitHub CLI first: gh auth login'
    exit 1
}
git -C $PSScriptRoot fetch origin master
git -C $PSScriptRoot merge-base --is-ancestor $sha origin/master
if ($LASTEXITCODE -ne 0) {
    Write-Error "Push $sha7 first: the release tag points at it."
    exit 1
}
dotnet publish "$PSScriptRoot\launcher\AgentOrchestrator\AgentOrchestrator.csproj" -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o "$PSScriptRoot\dist"
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
# ponytail: the old name stays for the transition (old copies' updater restarts it; it forwards to Y-LAI Lab.exe). Drop it once every PC has updated.
Copy-Item "$PSScriptRoot\dist\Y-LAI Lab.exe" "$PSScriptRoot\dist\Agent Orchestrator.exe" -Force
# The exe in git is frozen: keep this build out of git status and git add -A.
git -C $PSScriptRoot update-index --skip-worktree -- "dist/Y-LAI Lab.exe"
# The release asset is named Y-LAI-Lab.exe (no space); its notes are this version's CHANGELOG section.
$asset = Join-Path $env:TEMP 'Y-LAI-Lab.exe'
$notes = Join-Path $env:TEMP "Y-LAI-Lab-notes-$sha7.md"
Copy-Item "$PSScriptRoot\dist\Y-LAI Lab.exe" $asset -Force
$section = @()
$in = $false
foreach ($line in (Get-Content "$PSScriptRoot\CHANGELOG.md" -Encoding UTF8)) {
    if ($line.StartsWith('## ')) { if ($in) { break }; $in = $line.StartsWith("## $sha7") }
    elseif ($in) { $section += $line }
}
[IO.File]::WriteAllText($notes, (($section -join "`n").Trim() + "`n"), (New-Object Text.UTF8Encoding $false))
gh release view $tag *> $null
if ($LASTEXITCODE -eq 0) { gh release upload $tag $asset --clobber }
else { gh release create $tag $asset --prerelease --latest=false --target $sha --title "Y-LAI Lab app $sha7" --notes-file $notes }
$code = $LASTEXITCODE
Remove-Item $asset, $notes -Force -ErrorAction SilentlyContinue
if ($code -ne 0) { exit $code }
