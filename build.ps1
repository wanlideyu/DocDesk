param([switch]$Test,[switch]$Stage)
$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $PSScriptRoot
$compiler = 'C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\Roslyn\csc.exe'
$fx = Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319'
$refs = @('mscorlib','System','System.Core','System.Xml','System.Xaml','System.Drawing','System.Windows.Forms',
          'WPF\WindowsBase','WPF\PresentationCore','WPF\PresentationFramework','WPF\UIAutomationTypes','WPF\UIAutomationProvider')
$argsList = @('/nologo','/noconfig','/nostdlib+','/langversion:latest','/codepage:65001','/optimize+',
    '/resource:Window.xaml,DocDesk.Window.xaml','/win32icon:folder.ico','/win32manifest:app.manifest')
foreach ($ref in $refs) { $argsList += "/reference:$fx\$ref.dll" }
if ($Test) {
    $argsList += @('/target:exe','/main:DocDesk.SmokeTest','/out:SmokeTest.exe','SmokeTest.cs')
} else {
    $outputName = if($Stage){'文稿台.next.exe'} else {'文稿台.exe'}
    $argsList += @('/target:winexe','/main:DocDesk.Program',"/out:$outputName")
}
& $compiler @argsList App.cs Files.cs Monitor.cs FileActions.cs
if ($LASTEXITCODE) {throw 'Build failed'}
