# Builds the app with the C# compiler that ships with Windows.
$fw = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
$out = Join-Path (Split-Path $PSScriptRoot) 'PcAudioRecorder.exe'
if (-not (Test-Path "$PSScriptRoot\app.ico")) { & "$PSScriptRoot\make-icon.ps1" }
& "$fw\csc.exe" /nologo /codepage:65001 /target:winexe /platform:x64 /optimize+ "/out:$out" "/win32icon:$PSScriptRoot\app.ico" "/lib:$fw\WPF" `
    /r:PresentationFramework.dll /r:PresentationCore.dll /r:WindowsBase.dll /r:System.Web.Extensions.dll "/r:$fw\System.Xaml.dll" "$PSScriptRoot\*.cs"
