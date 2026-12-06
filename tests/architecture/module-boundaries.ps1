$ErrorActionPreference = 'Stop'
$moduleRoot = Join-Path $PSScriptRoot '../../apps/backend/src/Modules'
$expectedModules = 'Activity', 'Billing', 'Catalog', 'Identity', 'Media', 'Playback', 'Search'

foreach ($module in $expectedModules) {
    $projectPath = Join-Path $moduleRoot "$module/$module.csproj"
    [xml]$project = Get-Content -Raw -LiteralPath $projectPath
    foreach ($reference in $project.SelectNodes('//ProjectReference/@Include')) {
        $path = [IO.Path]::GetFullPath((Join-Path (Split-Path $projectPath) $reference.Value))
        $platformProject = [IO.Path]::GetFullPath((Join-Path $moduleRoot '../Platform/Platform.csproj'))
        if ($path -ne $platformProject) {
            throw "$module references $path. Only Platform can be referenced by module projects."
        }
    }
}

Write-Output "Verified project boundaries for $($expectedModules.Count) modules."
