Add-Type -AssemblyName System.Drawing

# Build a multi-size, classic BMP-format .ico from a square PNG source.
# csc's Win32 resource compiler rejects PNG-compressed entries, so every
# entry is stored as a 32bpp BGRA DIB + AND mask.

$srcPath = Join-Path $PSScriptRoot 'app-256.png'
$outPath = Join-Path $PSScriptRoot 'app.ico'

$sizes = 16, 32, 48, 64, 128, 256
$entries = @()

foreach ($size in $sizes) {
    $src = [System.Drawing.Bitmap]::FromFile($srcPath)
    $bmp = New-Object System.Drawing.Bitmap($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $g.DrawImage($src, 0, 0, $size, $size)
    $g.Dispose()
    $src.Dispose()

    $rect = New-Object System.Drawing.Rectangle(0, 0, $size, $size)
    $data = $bmp.LockBits($rect, [System.Drawing.Imaging.ImageLockMode]::ReadOnly, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $stride = $data.Stride
    $bytes = New-Object byte[] ($size * 4)
    $xor = New-Object byte[] ($size * $size * 4)
    for ($y = 0; $y -lt $size; $y++) {
        [System.Runtime.InteropServices.Marshal]::Copy($data.Scan0, $bytes, 0, $bytes.Length) | Out-Null
        # next row scan0 advance
        $rowPtr = [IntPtr]::Add($data.Scan0, $y * $stride)
        $row = New-Object byte[] ($size * 4)
        [System.Runtime.InteropServices.Marshal]::Copy($rowPtr, $row, 0, $row.Length)
        # BGRA bottom-up (source is already BGRA little-endian on Windows)
        $dstY = $size - 1 - $y
        [Array]::Copy($row, 0, $xor, $dstY * $size * 4, $size * 4)
    }
    $bmp.UnlockBits($data)

    # AND mask: 1bpp, each row padded to 4-byte boundary, all opaque (alpha in XOR)
    $maskRowLen = [Math]::Ceiling($size / 32.0) * 4
    $and = New-Object byte[] ($maskRowLen * $size)

    # BITMAPINFOHEADER (40 bytes)
    $hdr = New-Object byte[] 40
    [Array]::Copy([BitConverter]::GetBytes([uint32]40), 0, $hdr, 0, 4)              # biSize
    [Array]::Copy([BitConverter]::GetBytes([int32]$size), 0, $hdr, 4, 4)            # biWidth
    [Array]::Copy([BitConverter]::GetBytes([int32]($size * 2)), 0, $hdr, 8, 4)      # biHeight (XOR + AND)
    [Array]::Copy([BitConverter]::GetBytes([uint16]1), 0, $hdr, 12, 2)              # biPlanes
    [Array]::Copy([BitConverter]::GetBytes([uint16]32), 0, $hdr, 14, 2)             # biBitCount
    # rest zeros

    $entry = New-Object byte[] (40 + $xor.Length + $and.Length)
    [Array]::Copy($hdr, 0, $entry, 0, 40)
    [Array]::Copy($xor, 0, $entry, 40, $xor.Length)
    [Array]::Copy($and, 0, $entry, 40 + $xor.Length, $and.Length)
    $bmp.Dispose()
    $entries += , $entry
}

# ICONDIR
$ms = New-Object System.IO.MemoryStream
$w = New-Object System.IO.BinaryWriter($ms)
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)

$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $s = $sizes[$i]
    $sizeByte = if ($s -ge 256) { 0 } else { $s }
    $w.Write([byte]$sizeByte)                          # width
    $w.Write([byte]$sizeByte)                          # height
    $w.Write([byte]0)                                  # colors
    $w.Write([byte]0)                                  # reserved
    $w.Write([uint16]1)                                # planes
    $w.Write([uint16]32)                               # bitcount
    $w.Write([uint32]$entries[$i].Length)              # data size
    $w.Write([uint32]$offset)                          # data offset
    $offset += $entries[$i].Length
}
foreach ($e in $entries) { $w.Write($e) }
$w.Flush()
[System.IO.File]::WriteAllBytes($outPath, $ms.ToArray())
$w.Dispose()
Write-Output "ico written: $((Get-Item $outPath).Length) bytes"
