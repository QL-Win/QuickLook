param([string]$Snapshot)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationFramework, PresentationCore, WindowsBase, System.Drawing
$release = Join-Path $PSScriptRoot '..\Build\Release'
[void][Reflection.Assembly]::LoadFrom("$release\QuickLook.Common.dll")
[void][Reflection.Assembly]::LoadFrom("$release\QuickLook.Plugin\QuickLook.Plugin.ImageViewer\QuickLook.Plugin.ImageViewer.dll")
[void][Reflection.Assembly]::LoadFrom("$release\QuickLook.Plugin\QuickLook.Plugin.PDFViewer\QuickLook.Plugin.PDFViewer.dll")

function Wait-Dispatcher([int]$Milliseconds) {
    $frame = New-Object Windows.Threading.DispatcherFrame
    $timer = New-Object Windows.Threading.DispatcherTimer
    $timer.Interval = [TimeSpan]::FromMilliseconds($Milliseconds)
    $timer.add_Tick({ $timer.Stop(); $frame.Continue = $false }.GetNewClosure())
    $timer.Start()
    [Windows.Threading.Dispatcher]::PushFrame($frame)
}

function Assert-Fits($Panel, [string]$When) {
    $size = $Panel.GetScrollSize()
    if ($size.Width -ne 0 -or $size.Height -ne 0) { throw "Overflow of $($size.Width) x $($size.Height) $When" }
}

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
$panel.EnableRotation = $true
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
        if ("$([int]$v.X),$([int]$v.Y)" -ne $direction) { throw "Wrong direction at $direction" }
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
    $panel.EnableRotation = $true
    $panel.ContextObject = New-Object QuickLook.Common.Plugin.ContextObject
    $panel.Source = $source
    $window.Content = $panel
    $window.UpdateLayout()
    $panel.DoZoomToFit()
    $window.Dispatcher.Invoke([Action]{},[Windows.Threading.DispatcherPriority]::Background)
    if ($window.InputBindings.Count -ne 2) { throw 'Stale preview shortcuts' }
    if ($panel.FindName('viewPanelImage').LayoutTransform.Value.M12 -ne 0) { throw 'Rotation carried over' }
    $panel.Dispose()

    # a wide image needs less than the manual minimum of 10% after a quarter turn
    $wide = [Windows.Media.Imaging.BitmapSource]::Create(6000,1200,96,96,[Windows.Media.PixelFormats]::Gray8,$null,(New-Object byte[] (6000 * 1200)),6000)
    $window.Width = 1000
    $window.Height = 250
    $panel = New-Object QuickLook.Plugin.ImageViewer.ImagePanel
    $panel.EnableRotation = $true
    $panel.ContextObject = New-Object QuickLook.Common.Plugin.ContextObject
    $panel.ShowZoomLevelInfo = $false
    $panel.Source = $wide
    $window.Content = $panel
    $window.UpdateLayout()
    $panel.DoZoomToFit()
    Wait-Dispatcher 50
    foreach ($binding in @($window.InputBindings)) {
        $binding.Command.Execute($null)
        Wait-Dispatcher 700
        if (!$panel.ZoomToFit -or $panel.ZoomFactor -ge $panel.MinZoomFactor) { throw 'Expected fit below the manual minimum' }
        Assert-Fits $panel 'after a quarter turn'
        $fit = $panel.ZoomFactor
        $panel.Zoom($fit * 0.9)
        if ($panel.ZoomFactor -ne $fit) { throw 'Zooming out from fit changed the zoom' }
        $panel.Zoom($fit * 1.1)
        if ($panel.ZoomFactor -ne $panel.MinZoomFactor) { throw 'Manual zoom went below its minimum' }
        $panel.DoZoomToFit()
        Assert-Fits $panel 'after fitting again'
        1..3 | ForEach-Object { $binding.Command.Execute($null) }
        $panel.ZoomToFit = $true
        $panel.DoZoomToFit()
    }
    $panel.Dispose()

    # PdfViewer hosts the same panel and redraws the page 500 ms after a zoom
    $objects = '<</Type/Catalog/Pages 2 0 R>>','<</Type/Pages/Kids[3 0 R]/Count 1>>','<</Type/Page/Parent 2 0 R/MediaBox[0 0 1600 200]>>'
    $text = "%PDF-1.4`n"
    $offsets = @()
    for ($i = 0; $i -lt 3; $i++) {
        $offsets += $text.Length
        $text += "$($i + 1) 0 obj`n$($objects[$i])`nendobj`n"
    }
    $xref = $text.Length
    $text += "xref`n0 4`n0000000000 65535 f `n" + (($offsets | ForEach-Object { '{0:D10} 00000 n ' -f $_ }) -join "`n") + "`ntrailer`n<</Size 4/Root 1 0 R>>`nstartxref`n$xref`n%%EOF`n"
    $pdf = New-Object QuickLook.Plugin.PDFViewer.PdfViewerControl
    $window.Content = $pdf
    $window.UpdateLayout()
    $pdf.LoadPdf([IO.MemoryStream]::new([Text.Encoding]::ASCII.GetBytes($text)))
    $pdf.CurrentPage = 0
    $page = $pdf.FindName('pagePanel')
    Wait-Dispatcher 700
    if ($page.Source -eq $null) { throw 'PDF page was not drawn' }
    @($window.InputBindings) | Select-Object -First 1 | ForEach-Object { $_.Command.Execute($null) }
    Wait-Dispatcher 700
    Assert-Fits $page 'in the PDF viewer after its delayed redraw'
    if ($window.InputBindings.Count -ne 0) { throw 'PDF viewer has rotation shortcuts' }

    if ((Get-FileHash $path).Hash -ne $hash) { throw 'Image changed on disk' }
    'Passed rotation, wide image, PDF viewer and source checks'
} finally {
    $window.Close()
    $panel.Dispose()
    if ($pdf) { $pdf.Dispose() }
    Remove-Item -LiteralPath $path
}