$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $PSScriptRoot
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$csc = Join-Path $framework 'csc.exe'
$wpf = Join-Path $framework 'WPF'
$metadata = Join-Path $env:WINDIR 'System32\WinMetadata'
$runtime = Join-Path $env:WINDIR 'Microsoft.NET\assembly\GAC_MSIL\System.Runtime'
$contract = Get-ChildItem -LiteralPath $runtime -Recurse -File -Filter 'System.Runtime.dll' | Select-Object -First 1
if (!(Test-Path -LiteralPath $csc -PathType Leaf) -or !$contract) {
    throw 'O build precisa das ferramentas x64 do .NET Framework no Windows.'
}
$output = Join-Path $PSScriptRoot 'build'
[void][IO.Directory]::CreateDirectory($output)
$identity = Join-Path $output 'VersaoPublica.cs'
$release = Get-Content -LiteralPath 'SOURCE-RELEASE.json' -Raw | ConvertFrom-Json
$files = @(Get-ChildItem -LiteralPath 'src' -File -Filter '*.cs' | Sort-Object Name)
$resources = [ordered]@{
    'src\Main.xaml' = 'Main.xaml'
    'src\SmartEdit.xaml' = 'SmartEdit.xaml'
    'src\ExportDestination.xaml' = 'ExportDestination.xaml'
    'src\AssistantFeedback.xaml' = 'AssistantFeedback.xaml'
    'src\Startup.xaml' = 'Startup.xaml'
    'src\Reaper.xaml' = 'Reaper.xaml'
    'src\DevelopmentNotice.xaml' = 'DevelopmentNotice.xaml'
    'src\Assets\StorageFire.frames' = 'StorageFire.frames'
}
$inputs = @($files.FullName) + @($resources.Keys | ForEach-Object { (Resolve-Path -LiteralPath $_).Path }) + @((Resolve-Path -LiteralPath 'src\halo.ico').Path)
$lines = $inputs | ForEach-Object { (Get-FileHash -LiteralPath $_ -Algorithm SHA256).Hash }
$sha = [Security.Cryptography.SHA256]::Create()
try {
    $fingerprint = [BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes(($lines -join [char]10)))).Replace('-', '').ToLowerInvariant()
} finally { $sha.Dispose() }
$version = $release.version
$attributes = @(
    '[assembly:System.Reflection.AssemblyFileVersion("' + $version + '")]'
    '[assembly:System.Reflection.AssemblyInformationalVersion("' + $version + '+public.' + $fingerprint.Substring(0,12) + '")]'
    '[assembly:System.Reflection.AssemblyMetadata("SourceFingerprint","' + $fingerprint + '")]'
    '[assembly:System.Reflection.AssemblyMetadata("BuildState","codigo publico")]'
    '[assembly:System.Reflection.AssemblyMetadata("Distribution","UsuarioFinal")]'
    '[assembly:System.Reflection.AssemblyProduct("HALO CUT")]'
    '[assembly:System.Reflection.AssemblyTitle("HALO CUT")]'
)
[IO.File]::WriteAllLines($identity,$attributes,[Text.UTF8Encoding]::new($false))
$refs = @('WindowsBase','PresentationCore','PresentationFramework') | ForEach-Object { '/r:'+(Join-Path $wpf "$_.dll") }
$refs += @('Windows.Foundation','Windows.Globalization','Windows.Media') | ForEach-Object { '/r:'+(Join-Path $metadata "$_.winmd") }
$refs += '/r:'+$contract.FullName
$common = @('/nologo','/optimize+','/codepage:65001','/platform:x64','/r:System.Web.Extensions.dll','/r:System.Xaml.dll',
    '/r:System.Windows.Forms.dll','/r:System.IO.Compression.dll','/r:System.IO.Compression.FileSystem.dll')
$embedded = $resources.GetEnumerator() | ForEach-Object { '/resource:'+$_.Key+','+$_.Value }
$exe = Join-Path $output 'AMK Beat Sync.exe'
& $csc @common @refs /target:winexe ("/out:"+$exe) '/win32icon:src\halo.ico' @embedded @($files.FullName) $identity
if ($LASTEXITCODE -ne 0) { throw 'Falha ao compilar o HALO CUT.' }
Get-Item -LiteralPath $exe
