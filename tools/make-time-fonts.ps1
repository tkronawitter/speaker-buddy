# Generates the time fonts of the display (firmware/main/fonts/digits_*.c) from Montserrat Medium
# with tabular figures (#15): every digit equally wide, with a tabular 1 whose ink fills far more of
# its cell than the default 1, so the fixed digit cells of ui.c look evenly spaced. tools/tnum-font.py maps the digits to the font's tabular
# glyphs, lv_font_conv renders the sizes.
# Sizes: 147 px for the time below 100:00 ("88:88" 445 px on the 448 px screen; 150 px would be
# 454 px), 120 px from 100:00 ("100:00" 447 px), 76 px from 1000:00 and for the deviation line.
# Needs: Python 3 with fontTools, Node.js (npx fetches lv_font_conv), and the LVGL managed
# component (run an idf.py build once). Usage: pwsh tools/make-time-fonts.ps1
$ErrorActionPreference = 'Stop'

$firmware = Join-Path $PSScriptRoot '..\firmware'
$source = 'managed_components/lvgl__lvgl/examples/xml_project/fonts/Montserrat-Medium.ttf'
# Relative paths from firmware/, so the Opts line in each generated file holds no local path
$tabular = 'build/Montserrat-Medium-tnum.ttf'
$converter = 'lv_font_conv@1.5.3'
$fonts = @(
    @{ Name = 'digits_147'; Size = 147 },
    @{ Name = 'digits_120'; Size = 120 },
    @{ Name = 'digits_76'; Size = 76 }
)

Push-Location $firmware
try {
    if (-not (Test-Path $source)) { throw "$source not found: run an idf.py build first" }
    New-Item -ItemType Directory -Force build | Out-Null
    python (Join-Path $PSScriptRoot 'tnum-font.py') $source $tabular
    if ($LASTEXITCODE -ne 0) { throw 'tnum-font.py failed' }
    foreach ($font in $fonts) {
        $options = @('--font', $tabular, '--size', $font.Size, '--bpp', 4, '--format', 'lvgl', '--range', '0x2B,0x2D,0x30-0x3A',
            '--no-compress', '--lv-font-name', $font.Name, '-o', "main/fonts/$($font.Name).c")
        npx --yes $converter @options
        if ($LASTEXITCODE -ne 0) { throw "lv_font_conv failed for $($font.Name)" }
    }
} finally {
    Pop-Location
}
