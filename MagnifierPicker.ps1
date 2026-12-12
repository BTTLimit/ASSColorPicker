param(
  [string]$Direction = '',
  [int]$Distance = -1,
  [int]$AutoFlip = -1,
  [int]$Zoom = -1
)

# 放大镜吸管：全屏取色；圆心在鼠标四个对角方向之一，距离可调，单击取色并复制 ASS 代码
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
try {
  Add-Type @"
using System;
using System.Text;
using System.Runtime.InteropServices;
public class DpiHelper {
  [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
  [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
  [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
  [DllImport("user32.dll")] public static extern bool BringWindowToTop(IntPtr hWnd);
  [DllImport("user32.dll")] public static extern int GetWindowText(IntPtr hWnd, StringBuilder sb, int n);
  [DllImport("kernel32.dll")] public static extern IntPtr GetConsoleWindow();
}
"@
  [DpiHelper]::SetProcessDPIAware() | Out-Null
} catch {
  # 受限环境下编译不了就按系统缩放走，功能不受影响
}

$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$iniPath = Join-Path $here 'magnifier.ini'

function Read-Cfg {
  $cfg = @{ direction = 'br'; distance = 90; autoFlip = 1; zoom = 8; radius = 72 }
  $lx = $null; $ly = $null
  if (Test-Path $iniPath) {
    foreach ($line in Get-Content $iniPath -Encoding UTF8) {
      $t = $line.Trim()
      if ($t -and -not $t.StartsWith('#') -and $t.Contains('=')) {
        $k, $v = $t.Split('=', 2)
        $k = $k.Trim(); $v = $v.Trim()
        switch ($k) {
          'direction' { if (@('tl','tr','bl','br') -contains $v) { $cfg.direction = $v } }
          'distance'  { $n = 0; if ([int]::TryParse($v, [ref]$n)) { $cfg.distance = [Math]::Max(24, [Math]::Min(600, $n)) } }
          'autoFlip'  { if ($v -eq '1' -or $v -match '^(?i:true|on|yes)$') { $cfg.autoFlip = 1 } elseif ($v -eq '0' -or $v -match '^(?i:false|off|no)$') { $cfg.autoFlip = 0 } }
          'zoom'      { $n = 0; if ([int]::TryParse($v, [ref]$n) -and $n -gt 0) { $cfg.zoom = $n } }
          'radius'    { $n = 0; if ([int]::TryParse($v, [ref]$n) -and $n -gt 0) { $cfg.radius = $n } }
          'offsetX'   { $n = 0; if ([int]::TryParse($v, [ref]$n)) { $lx = $n } }
          'offsetY'   { $n = 0; if ([int]::TryParse($v, [ref]$n)) { $ly = $n } }
        }
      }
    }
  }
  # 兼容 v1.7 的 offsetX/offsetY：换算成方向 + 距离
  if ($null -ne $lx -and $null -ne $ly -and $lx -ne 0 -and $ly -ne 0) {
    if ($lx -lt 0 -and $ly -lt 0) { $cfg.direction = 'tl' }
    elseif ($lx -gt 0 -and $ly -lt 0) { $cfg.direction = 'tr' }
    elseif ($lx -lt 0 -and $ly -gt 0) { $cfg.direction = 'bl' }
    else { $cfg.direction = 'br' }
    $cfg.distance = [Math]::Max(24, [Math]::Min(600, [int][Math]::Round([Math]::Sqrt($lx * $lx + $ly * $ly))))
  }
  return $cfg
}

function Save-Cfg($cfg) {
  Set-Content -Path $iniPath -Encoding UTF8 -Value @(
    '# 放大镜吸管配置',
    '# direction：放大镜圆心相对鼠标的方向，tl/tr/bl/br = 左上/右上/左下/右下',
    '# distance：放大镜圆心到鼠标的距离（像素）',
    '# autoFlip：1 = 放大镜超出屏幕时按越界的轴翻到屏幕内的一侧，0 = 固定用上面的方向',
    '# zoom：放大倍数   radius：放大镜半径（像素）',
    "direction=$($cfg.direction)",
    "distance=$($cfg.distance)",
    "autoFlip=$($cfg.autoFlip)",
    "zoom=$($cfg.zoom)",
    "radius=$($cfg.radius)"
  )
}

$cfg = Read-Cfg
if (@('tl','tr','bl','br') -contains $Direction) { $cfg.direction = $Direction }
if ($Distance -gt 0) { $cfg.distance = [Math]::Max(24, [Math]::Min(600, $Distance)) }
if ($AutoFlip -ge 0) { $cfg.autoFlip = if ($AutoFlip -eq 0) { 0 } else { 1 } }
if ($Zoom -gt 0) { $cfg.zoom = $Zoom }

# 安全超时：取色窗口最多停留这么久，避免一直压着屏幕不退（可用 MAG_TIMEOUT 覆盖）
$script:timeoutSec = 120
$envTimeout = 0
if ($env:MAG_TIMEOUT -and [int]::TryParse($env:MAG_TIMEOUT, [ref]$envTimeout) -and $envTimeout -gt 0) { $script:timeoutSec = $envTimeout }

$vs = [System.Windows.Forms.SystemInformation]::VirtualScreen

# 取色期间把挡视线的窗口藏起来（取色器 / 抠图器 / 命令行），退出时恢复
$script:hidden = @()
$script:hiddenTitles = @()
$script:keepApp = $env:MAG_KEEP_APP -eq '1'
if ($env:MAG_KEEP_VISIBLE -ne '1') {
  # 1) 按标题藏：取色器 / （可选）头像工坊 / 命令行
  $hidePattern = if ($script:keepApp) { 'ASS 取色器|Aegisub 颜色代码' } else { 'ASS 取色器|Aegisub 颜色代码|抠头像|头像工坊|命令提示符|cmd' }
  foreach ($proc in Get-Process | Where-Object { $_.MainWindowHandle -ne 0 -and $_.MainWindowTitle -match $hidePattern }) {
    if ($script:hidden -notcontains $proc.MainWindowHandle) {
      [DpiHelper]::ShowWindow($proc.MainWindowHandle, 0) | Out-Null
      $script:hidden += $proc.MainWindowHandle
      $script:hiddenTitles += $proc.MainWindowTitle
    }
  }
  # 2) 按独立浏览器 profile 精确定位取色器窗口：即使页面标题被改过也能藏
  try {
    $webPids = @(Get-CimInstance Win32_Process -Filter "Name='chrome.exe' or Name='msedge.exe'" -ErrorAction SilentlyContinue |
      Where-Object { $_.CommandLine -match 'ASSColorPicker' } | ForEach-Object { [int]$_.ProcessId })
    if ($webPids.Count -gt 0) {
      foreach ($proc in Get-Process -ErrorAction SilentlyContinue) {
        if ($webPids -contains $proc.Id -and $proc.MainWindowHandle -ne 0 -and $script:hidden -notcontains $proc.MainWindowHandle) {
          [DpiHelper]::ShowWindow($proc.MainWindowHandle, 0) | Out-Null
          $script:hidden += $proc.MainWindowHandle
          $script:hiddenTitles += $proc.MainWindowTitle
        }
      }
    }
  } catch { }
  $con = [DpiHelper]::GetConsoleWindow()
  if ($con -ne [IntPtr]::Zero -and -not $script:keepApp) {
    [DpiHelper]::ShowWindow($con, 0) | Out-Null
    $script:hidden += $con
    $script:hiddenTitles += 'cmd'
  }
}

# 隐藏之后再截图，避免把取色器 / 命令行本身的像素截进去；给窗口一点隐藏时间
if ($script:hidden.Count -gt 0) { Start-Sleep -Milliseconds 180 }

$shot = New-Object System.Drawing.Bitmap $vs.Width, $vs.Height
$g0 = [System.Drawing.Graphics]::FromImage($shot)
$g0.CopyFromScreen($vs.X, $vs.Y, 0, 0, $vs.Size)
$g0.Dispose()

# 底图：桌面截图压暗一次（每帧只画放大镜，帧率更稳）
$bg = New-Object System.Drawing.Bitmap $vs.Width, $vs.Height
$gb = [System.Drawing.Graphics]::FromImage($bg)
$gb.DrawImage($shot, 0, 0)
$dimFull = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(150, 0, 0, 0))
$gb.FillRectangle($dimFull, 0, 0, $bg.Width, $bg.Height)
$dimFull.Dispose()
$gb.Dispose()


$form = New-Object System.Windows.Forms.Form
$form.FormBorderStyle = 'None'
$form.StartPosition = 'Manual'
$form.Bounds = $vs
$form.TopMost = $true
$form.ShowInTaskbar = $false
$form.Cursor = [System.Windows.Forms.Cursors]::Cross

$script:timeoutTimer = New-Object System.Windows.Forms.Timer
$script:timeoutTimer.Interval = [Math]::Max(5000, $script:timeoutSec * 1000)
$script:timeoutTimer.Add_Tick({
  $script:timeoutTimer.Stop()
  $form.Close()
})
$script:timeoutTimer.Start()

$script:mx = [int]($vs.Width / 2)
$script:my = [int]($vs.Height / 2)
$script:picked = $null
$script:lastRect = [System.Drawing.Rectangle]::Empty

function LoupeCenter {
  $sx = 1; $sy = 1
  switch ($cfg.direction) {
    'tl' { $sx = -1; $sy = -1 }
    'tr' { $sx = 1; $sy = -1 }
    'bl' { $sx = -1; $sy = 1 }
    'br' { $sx = 1; $sy = 1 }
  }
  $off = [double]$cfg.distance / [Math]::Sqrt(2)
  $cx = [double]$script:mx + $sx * $off
  $cy = [double]$script:my + $sy * $off
  $r = [double]$cfg.radius
  if ($cfg.autoFlip -eq 1) {
    # 哪条轴越界就翻哪条轴，换到屏幕内的一侧（不一定是正对角）
    if (($cx - $r) -lt 0 -or ($cx + $r) -gt $vs.Width) { $cx = [double]$script:mx - $sx * $off }
    if (($cy - $r) -lt 0 -or ($cy + $r) -gt $vs.Height) { $cy = [double]$script:my - $sy * $off }
    # 仍然越界（极端情况）就夹进屏幕，保证放大镜圆完整可见
    $cx = [Math]::Max($r, [Math]::Min([double]$vs.Width - $r, $cx))
    $cy = [Math]::Max($r, [Math]::Min([double]$vs.Height - $r, $cy))
  }
  return @([int][Math]::Round($cx), [int][Math]::Round($cy))
}

function LoupeRect {
  $c = LoupeCenter
  $r = [int]$cfg.radius
  return New-Object System.Drawing.Rectangle (($c[0] - $r), ($c[1] - $r), (2 * $r), (2 * $r))
}

function InfoRect($lr) {
  $x = $lr.X + [int]($lr.Width / 2) - 95
  $x = [Math]::Max(4, [Math]::Min($vs.Width - 194, $x))
  $y = $lr.Y + $lr.Height + 12
  if ($y -gt $vs.Height - 70) { $y = $lr.Y - 66 }
  $y = [Math]::Max(4, $y)
  return New-Object System.Drawing.Rectangle $x, $y, 190, 54
}

function DrawScene($g) {
  $lr = LoupeRect
  $ir = InfoRect $lr
  $lx = $lr.X + [int]($lr.Width / 2)
  $ly = $lr.Y + [int]($lr.Height / 2)

  # 先把这块区域还原成压暗底图，避免残影
  $g.DrawImage($bg, $lr, $lr, 'Pixel')
  $g.DrawImage($bg, $ir, $ir, 'Pixel')

  $penDot = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(130, 255, 255, 255)), 1
  $penDot.DashStyle = 'Dot'
  $g.DrawLine($penDot, $script:mx, $script:my, $lx, $ly)
  $penDot.Dispose()

  $srcSize = [Math]::Max(2, [int]($lr.Width / $cfg.zoom))
  $src = New-Object System.Drawing.Rectangle (($script:mx - [int]($srcSize / 2))), (($script:my - [int]($srcSize / 2))), $srcSize, $srcSize
  $src.Intersect((New-Object System.Drawing.Rectangle 0, 0, $shot.Width, $shot.Height))

  $path = New-Object System.Drawing.Drawing2D.GraphicsPath
  $path.AddEllipse($lr)
  $state = $g.Save()
  $g.SetClip($path)
  if ($src.Width -gt 0 -and $src.Height -gt 0) {
    $g.InterpolationMode = 'NearestNeighbor'
    $g.PixelOffsetMode = 'Half'
    $g.DrawImage($shot, $lr, $src, 'Pixel')
  }
  $g.Restore($state)
  $ring = New-Object System.Drawing.Pen ([System.Drawing.Color]::White), 2
  $g.DrawEllipse($ring, $lr)
  $ring.Dispose()
  $path.Dispose()

  $pen = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(235, 255, 255, 255)), 1
  $g.DrawLine($pen, $lx - 9, $ly, $lx + 9, $ly)
  $g.DrawLine($pen, $lx, $ly - 9, $lx, $ly + 9)
  $g.DrawRectangle($pen, ($script:mx - 3), ($script:my - 3), 6, 6)
  $pen.Dispose()

  if ($script:mx -ge 0 -and $script:my -ge 0 -and $script:mx -lt $shot.Width -and $script:my -lt $shot.Height) {
    $c = $shot.GetPixel($script:mx, $script:my)
    $hex = '#{0:X2}{1:X2}{2:X2}' -f $c.R, $c.G, $c.B
    $ass = 'H{0:X2}{1:X2}{2:X2}' -f $c.B, $c.G, $c.R
    $bgB = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(225, 10, 14, 20))
    $g.FillRectangle($bgB, $ir)
    $bgB.Dispose()
    $sw = New-Object System.Drawing.SolidBrush $c
    $g.FillRectangle($sw, ($ir.X + 8), ($ir.Y + 11), 32, 32)
    $sw.Dispose()
    $font = New-Object System.Drawing.Font 'Consolas', 10
    $tb = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::White)
    $g.DrawString($hex, $font, $tb, ($ir.X + 48), ($ir.Y + 7))
    $g.DrawString($ass, $font, $tb, ($ir.X + 48), ($ir.Y + 28))
    $font.Dispose(); $tb.Dispose()
  }
  $script:lastRect = [System.Drawing.Rectangle]::Union($lr, $ir)
}

$form.Add_Paint({
  param($s, $e)
  $g = $e.Graphics
  $clip = $e.ClipRectangle
  if ($clip.Width -le 0 -or $clip.Height -le 0) { $clip = New-Object System.Drawing.Rectangle 0, 0, $vs.Width, $vs.Height }
  $g.DrawImage($bg, $clip, $clip, 'Pixel')
  DrawScene $g
})

$form.Add_MouseMove({
  param($s, $e)
  $p = [System.Windows.Forms.Cursor]::Position
  $old = $script:lastRect
  $script:mx = $p.X - $vs.X
  $script:my = $p.Y - $vs.Y
  $new = [System.Drawing.Rectangle]::Union((LoupeRect), (InfoRect (LoupeRect)))
  if ($old -ne [System.Drawing.Rectangle]::Empty) { $new = [System.Drawing.Rectangle]::Union($old, $new) }
  $form.Invalidate($new)
})

$form.Add_MouseDown({
  param($s, $e)
  if ($e.Button -eq [System.Windows.Forms.MouseButtons]::Left) {
    $p = [System.Windows.Forms.Cursor]::Position
    $script:mx = $p.X - $vs.X
    $script:my = $p.Y - $vs.Y
    if ($script:mx -ge 0 -and $script:my -ge 0 -and $script:mx -lt $shot.Width -and $script:my -lt $shot.Height) {
      $c = $shot.GetPixel($script:mx, $script:my)
      $script:picked = $c
      Set-Clipboard -Value ('H{0:X2}{1:X2}{2:X2}' -f $c.B, $c.G, $c.R)
    }
    $form.Close()
  } elseif ($e.Button -eq [System.Windows.Forms.MouseButtons]::Right) {
    $form.Close()
  }
})

$form.Add_KeyDown({
  param($s, $e)
  switch ($e.KeyCode) {
    'Escape'   { $form.Close() }
    'Left'     { switch ($cfg.direction) { 'tl' { $cfg.direction = 'bl' } 'bl' { $cfg.direction = 'br' } 'br' { $cfg.direction = 'tr' } 'tr' { $cfg.direction = 'tl' } }; $form.Invalidate(); $e.Handled = $true }
    'Right'    { switch ($cfg.direction) { 'tl' { $cfg.direction = 'tr' } 'tr' { $cfg.direction = 'br' } 'br' { $cfg.direction = 'bl' } 'bl' { $cfg.direction = 'tl' } }; $form.Invalidate(); $e.Handled = $true }
    'Up'       { $cfg.distance = [Math]::Min(600, $cfg.distance + 8); $form.Invalidate(); $e.Handled = $true }
    'Down'     { $cfg.distance = [Math]::Max(24, $cfg.distance - 8); $form.Invalidate(); $e.Handled = $true }
    'OemPlus'  { $cfg.zoom = [Math]::Min(24, $cfg.zoom + 1); $form.Invalidate(); $e.Handled = $true }
    'OemMinus' { $cfg.zoom = [Math]::Max(2, $cfg.zoom - 1); $form.Invalidate(); $e.Handled = $true }
  }
})

$form.Add_Shown({
  $p = [System.Windows.Forms.Cursor]::Position
  $script:mx = $p.X - $vs.X
  $script:my = $p.Y - $vs.Y
  $form.Activate()
})

if ($env:MAG_SELFTEST) {
  $tm = New-Object System.Windows.Forms.Timer
  $tm.Interval = [Math]::Max(500, [int]$env:MAG_SELFTEST)
  $tm.Add_Tick({ $form.Close() })
  $tm.Start()
}

[System.Windows.Forms.Application]::Run($form)
$form.Dispose()
$script:timeoutTimer.Stop()
foreach ($h in $script:hidden) { [DpiHelper]::ShowWindow($h, 5) | Out-Null }
if ($script:hidden.Count -gt 0) { Start-Sleep -Milliseconds 120 }
# 取色完成后：把恢复出来的「抠头像」窗口提到最前
for ($i = 0; $i -lt $script:hidden.Count; $i++) {
  if ($script:hiddenTitles[$i] -match '抠头像|头像工坊') {
    [DpiHelper]::ShowWindow($script:hidden[$i], 9) | Out-Null
    [DpiHelper]::BringWindowToTop($script:hidden[$i]) | Out-Null
    [DpiHelper]::SetForegroundWindow($script:hidden[$i]) | Out-Null
  }
}
$shot.Dispose()
$bg.Dispose()
Save-Cfg $cfg
if ($script:picked) {
  Write-Output ('picked H{0:X2}{1:X2}{2:X2}' -f $script:picked.B, $script:picked.G, $script:picked.R)
}
