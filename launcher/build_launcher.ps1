param([string]$Url = 'https://github.com/xxantiheroxx83-blip/what-remains-of-tomorrow', [string]$Out = 'WhatRemainsOfTomorrowLauncher.exe')
Set-Location $PSScriptRoot
"static class Address { public const string Url = `"$Url`"; }" | Set-Content Address.cs -Encoding utf8
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe /optimize+ /out:$Out /win32icon:icon.ico /resource:back.jpg,back /resource:title.png,title /resource:icon.ico,icon /r:System.Web.Extensions.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll Launcher.cs Address.cs
