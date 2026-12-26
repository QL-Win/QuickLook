param([string]$Snapshot)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationFramework, PresentationCore, WindowsBase, System.Drawing
$release = Join-Path $PSScriptRoot '..\Build\Release'
[void][Reflection.Assembly]::LoadFrom("$release\QuickLook.Common.dll")
[void][Reflection.Assembly]::LoadFrom("$release\QuickLook.Plugin\QuickLook.Plugin.ImageViewer\QuickLook.Plugin.ImageViewer.dll")

$app = New-Object Windows.Application
$app.Resources['SegoeFluent'] = [Windows.Media.FontFamily]::new('Segoe Fluent Icons')
$window = New-Object Windows.Window
foreach ($style in 'MainWindowStyles.xaml','MainWindowStyles.Dark.xaml') {
    $resources = New-Object Windows.ResourceDictionary
    $resources.Source = [Uri]::new("/QuickLook.Common;component/Styles/$style",[UriKind]::Relative)
    $app.Resources.MergedDictionaries.Add($resources)
}
$window.ShowInTaskbar = $false
$window.ShowActivated = $false
$window.Left = -10000
$window.Width = 510
$window.Height = 422
$window.WindowStyle = 'None'
$panel = New-Object QuickLook.Plugin.ImageViewer.ImagePanel
$panel.ContextObject = New-Object QuickLook.Common.Plugin.ContextObject
$panel.ShowZoomLevelInfo = $false
$window.Content = $panel
$path = Join-Path ([IO.Path]::GetTempPath()) ([IO.Path]::GetRandomFileName() + '.png')
$bitmap = New-Object Drawing.Bitmap 360,200
$g = [Drawing.Graphics]::FromImage($bitmap)
$g.Clear([Drawing.Color]::MidnightBlue)
$g.FillRectangle([Drawing.Brushes]::DarkOrange,0,0,180,100)
$g.FillRectangle([Drawing.Brushes]::MediumSeaGreen,180,0,180,100)
$g.FillRectangle([Drawing.Brushes]::SteelBlue,0,100,180,100)
$g.DrawString('TOP', (New-Object Drawing.Font 'Arial',25),[Drawing.Brushes]::White,130,18)
$bitmap.Save($path,[Drawing.Imaging.ImageFormat]::Png)
$g.Dispose()
$bitmap.Dispose()
try {
    $hash = (Get-FileHash $path).Hash
    $source = New-Object Windows.Media.Imaging.BitmapImage
    $source.BeginInit()
    $source.CacheOption = 'OnLoad'
    $source.UriSource = [Uri]$path
    $source.EndInit()
    $panel.Source = $source
    $window.Show()
    $window.UpdateLayout()
    $panel.DoZoomToFit()
    $rotate = @($window.InputBindings | Where-Object { $_.Key -eq 'R' -and $_.Modifiers -eq 'Control' })
    if ($rotate.Count) { $rotate[0].Command.Execute($null) }
    $window.UpdateLayout()
    $render = New-Object Windows.Media.Imaging.RenderTargetBitmap 510,422,96,96,([Windows.Media.PixelFormats]::Pbgra32)
    $render.Render($panel)
    if ($Snapshot) {
        $encoder = New-Object Windows.Media.Imaging.PngBitmapEncoder
        $encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($render))
        $file = [IO.File]::Create($Snapshot)
        $encoder.Save($file)
        $file.Dispose()
    }
    if ($rotate.Count -ne 1) { throw 'Expected one Ctrl+R binding' }
    $pixel = New-Object byte[] 4
    $render.CopyPixels([Windows.Int32Rect]::new(185,125,1,1),$pixel,4,0)
    if (($pixel -join ',') -ne '180,130,70,255') { throw 'Expected steel blue in the top left' }
    $image = $panel.FindName('viewPanelImage')
    foreach ($direction in @('0,1','-1,0','0,-1','1,0')) {
        $v = $image.LayoutTransform.Value.Transform([Windows.Vector]::new(1,0))
        $v.Normalize()
        if ("$([Math]::Round($v.X)),$([Math]::Round($v.Y))" -ne $direction) { throw "Wrong direction at $direction" }
        if ($direction -ne '1,0') { $rotate[0].Command.Execute($null) }
    }
    $left = @($window.InputBindings | Where-Object { $_.Key -eq 'R' -and $_.Modifiers -eq ([Windows.Input.ModifierKeys]::Control -bor [Windows.Input.ModifierKeys]::Shift) })
    if ($left.Count -ne 1) { throw 'Expected one Ctrl+Shift+R binding' }
    $left[0].Command.Execute($null)
    if ($image.LayoutTransform.Value.M12 -ge 0) { throw 'Expected counterclockwise rotation' }
    $window.Height = 320
    $window.UpdateLayout()
    $panel.ZoomToFit = $true
    $panel.DoZoomToFit()
    $rotate[0].Command.Execute($null)
    if (!$panel.ZoomToFit -or $panel.ZoomFactor -ne $panel.ZoomToFitFactor) { throw 'Lost zoom to fit' }
    $panel.Zoom(1.6)
    $rotate[0].Command.Execute($null)
    if ($panel.ZoomFactor -ne 1.6) { throw 'Lost manual zoom' }
    $panel.Dispose()
    $panel = New-Object QuickLook.Plugin.ImageViewer.ImagePanel
    $panel.ContextObject = New-Object QuickLook.Common.Plugin.ContextObject
    $panel.Source = $source
    $window.Content = $panel
    $window.UpdateLayout()
    $panel.DoZoomToFit()
    $window.Dispatcher.Invoke([Action]{},[Windows.Threading.DispatcherPriority]::Background)
    if ($window.InputBindings.Count -ne 2) { throw 'Stale preview shortcuts' }
    if ($panel.FindName('viewPanelImage').LayoutTransform.Value.M12 -ne 0) { throw 'Rotation carried over' }
    if ((Get-FileHash $path).Hash -ne $hash) { throw 'Image changed on disk' }
    'Passed four rotations and source check'
} finally {
    $window.Close()
    $panel.Dispose()
    Remove-Item -LiteralPath $path
}