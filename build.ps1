$ErrorActionPreference = 'Stop'
$frameworkDir = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
if (!(Test-Path -LiteralPath (Join-Path $frameworkDir 'csc.exe'))) {
    $frameworkDir = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319'
}
Push-Location -LiteralPath $PSScriptRoot
try {
    $references = @('System.dll', 'System.Core.dll', 'System.Xml.dll', 'System.Xaml.dll',
        'System.Drawing.dll', 'System.Windows.Forms.dll', 'System.Runtime.Serialization.dll', 'System.Web.Extensions.dll',
        'WPF\WindowsBase.dll', 'WPF\PresentationCore.dll', 'WPF\PresentationFramework.dll')
    $options = @('/nologo', '/target:winexe', '/platform:anycpu', '/optimize+', '/codepage:65001',
        '/out:VisionScript · 视觉脚本.exe', '/resource:src\MainWindow.xaml,MainWindow.xaml',
        '/resource:src\IconEditor.xaml,IconEditor.xaml',
        '/resource:src\FlowEditor.xaml,FlowEditor.xaml',
        '/resource:src\ImagePointEditor.xaml,ImagePointEditor.xaml',
        '/resource:src\SearchEditor.xaml,SearchEditor.xaml',
        '/resource:src\LogViewer.xaml,LogViewer.xaml',
        '/resource:src\Mcp\Connect.xaml,Connect.xaml', '/resource:src\Mcp\提示词.txt,Prompt.txt',
        '/resource:src\Theme.xaml,Theme.xaml', '/resource:src\VisionScript.ico,VisionScript.ico',
        '/win32manifest:src\app.manifest', '/win32icon:src\VisionScript.ico')
    foreach ($reference in $references) { $options += '/reference:' + (Join-Path $frameworkDir $reference) }
    $sources = Get-ChildItem -LiteralPath 'src','src\Mcp' -File -Filter '*.cs' | ForEach-Object { $_.FullName }
    & (Join-Path $frameworkDir 'csc.exe') @options @sources
    if ($LASTEXITCODE -ne 0) { throw "编译失败（退出码 $LASTEXITCODE）。" }
    Write-Host "已生成 $(Join-Path $PSScriptRoot 'VisionScript · 视觉脚本.exe')"
} finally {
    Pop-Location
}
