# Builds TwinMix Voice.exe from the .cs files in this folder, with the C# compiler that ships with Windows. Nothing to install.
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
$net = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
$refs = "-lib:$net\WPF", '-r:PresentationCore.dll', '-r:PresentationFramework.dll', '-r:WindowsBase.dll', '-r:System.Xaml.dll', '-r:System.Windows.Forms.dll', '-r:System.Drawing.dll', '-r:System.Xml.dll', '-r:UIAutomationProvider.dll', '-r:UIAutomationTypes.dll'
& "$net\csc.exe" -nologo -o+ -unsafe -target:winexe -platform:x64 '-nowarn:0649,0169,0618' '-out:TwinMix Voice.exe' '-win32icon:Knight.ico' '-resource:Knight.ico,Knight.ico' '-resource:Theme.xaml,Theme.xaml' $refs *.cs
if ($LASTEXITCODE -ne 0) { exit 1 }
"Built TwinMix Voice.exe ($([int]((Get-Item 'TwinMix Voice.exe').Length / 1KB)) KB)"
