param([string]$RenderDirectory, [string]$OutputDirectory)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
New-Item -ItemType Directory $OutputDirectory -Force | Out-Null
$font = [System.Drawing.Font]::new('Segoe UI', 11)
try {
    foreach ($scene in 'corridor','bright','outdoor','tiny_1x1','tiny_1x7','tiny_9x1','tiny_3x5','odd_17x11','odd_257x145','crop_border','resize_back') {
        $images = @(Get-ChildItem $RenderDirectory -Filter "$($scene)_*.png" | Sort-Object Name)
        $cols = 6; $cw = 320; $ch = 202
        $rows = [int][Math]::Ceiling($images.Count / $cols)
        $sheet = [System.Drawing.Bitmap]::new($cw * $cols, $ch * $rows)
        $g = [System.Drawing.Graphics]::FromImage($sheet)
        try {
            $g.Clear([System.Drawing.Color]::FromArgb(25,25,28))
            for ($i=0; $i -lt $images.Count; $i++) {
                $x=($i % $cols)*$cw; $y=[int][Math]::Floor($i/$cols)*$ch
                $image=[System.Drawing.Image]::FromFile($images[$i].FullName)
                try {
                    $g.DrawImage($image, [System.Drawing.Rectangle]::new($x,$y+22,$cw,180))
                    $name=$images[$i].BaseName.Substring($scene.Length+1)
                    $g.DrawString($name,$font,[System.Drawing.Brushes]::White,[float]($x+4),[float]($y+1))
                } finally {$image.Dispose()}
            }
            $sheet.Save((Join-Path $OutputDirectory "$scene.png"),[System.Drawing.Imaging.ImageFormat]::Png)
        } finally {$g.Dispose();$sheet.Dispose()}
    }
} finally {$font.Dispose()}
Write-Host 'Created 11 labeled image review sheets.'
