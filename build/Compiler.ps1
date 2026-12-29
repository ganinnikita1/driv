# Shared by the desktop application and the runners that compile its code.
function Get-DrivFramework {
    foreach ($runtime in 'Framework64','Framework') {
        $path = Join-Path $env:WINDIR "Microsoft.NET\$runtime\v4.0.30319"
        if (Test-Path -LiteralPath "$path\csc.exe" -PathType Leaf) { return $path }
    }
    throw 'The .NET Framework C# compiler is missing.'
}

function Get-DrivBuildOptions {
    param(
        [string]$Source = (Join-Path $PSScriptRoot '..\src'),
        [ValidateSet('anycpu','x64','x86')][string]$Platform = 'anycpu',
        [string[]]$Omit = @(),
        [string[]]$Automation = @(),
        [switch]$WithoutResources
    )
    $src = (Get-Item -LiteralPath $Source).FullName
    $framework = Get-DrivFramework
    '/nologo',"/platform:$Platform",'/langversion:5','/optimize+','/warn:4','/codepage:65001'
    '/r:System.Management.dll','/r:Microsoft.CSharp.dll','/r:System.Xaml.dll','/r:System.Web.Extensions.dll'
    '/r:System.Windows.Forms.dll','/r:System.Drawing.dll','/r:System.Net.Http.dll','/r:System.Xml.Linq.dll'
    foreach ($lib in (@('PresentationFramework','PresentationCore','WindowsBase') + $Automation)) {
        "/r:$framework\WPF\$lib.dll"
    }
    "/win32manifest:$src\app.manifest"
    if (!$WithoutResources) {
        "/win32icon:$src\driv.ico"
        "/resource:$src\driv.ico,driv.ico"
        foreach ($view in 'Theme','Main','Backups','SetupCenter') {
            "/resource:$src\UI\$view.xaml,$view.xaml"
        }
    }

    # Only the queue harness replaces production code, by exact relative path.
    $files = @(Get-ChildItem -LiteralPath $src -Recurse -File -Filter '*.cs' | Sort-Object FullName)
    $keep = @($files | Where-Object { $_.FullName.Substring($src.Length + 1) -notin $Omit })
    if ($keep.Count -eq 0 -or $files.Count - $keep.Count -ne $Omit.Count) {
        throw 'Unexpected source layout. Check the test adapters.'
    }
    $keep.FullName
}
