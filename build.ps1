# Builds MouseProbe.exe next to this script with the .NET Framework compiler that ships with Windows.
$csc = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
& $csc /nologo /optimize /target:winexe /r:System.Windows.Forms.dll /r:System.Drawing.dll /out:"$PSScriptRoot\MouseProbe.exe" "$PSScriptRoot\MouseProbe.cs"
