# Relance automatique des matchs Ranked
#
#   FIND MATCH -> (match) -> Continue -> FIND MATCH -> ...
#
# Le bot regarde l'ecran du jeu toutes les secondes et clique sur le bon bouton.
# La fenetre du jeu doit etre visible (pas cachee par une autre fenetre).
#
#   F8 = pause / reprise      F9 = quitter
#
# Options :
#   -DebugShots            sauvegarde une capture a chaque clic dans .\debug
#   -Test <image.png>      teste juste la detection sur une capture

param(
    [switch]$DebugShots,
    [string]$Test = ''
)

$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$processName = 'Silly Linguine Cat Simulator Deluxe Online'

Add-Type -AssemblyName System.Drawing
if (-not ('FishBot.Ranked' -as [type])) {
    Add-Type -Path (Join-Path $here 'FishBot.cs'), (Join-Path $here 'Ranked.cs') -ReferencedAssemblies System.Drawing
}

if ($Test) {
    $img = [System.Drawing.Bitmap]::FromFile((Resolve-Path $Test))
    $b32 = New-Object System.Drawing.Bitmap $img.Width, $img.Height, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($b32); $g.DrawImage($img, 0, 0, $img.Width, $img.Height); $g.Dispose()
    "Detection : " + [FishBot.Ranked]::Detect([FishBot.Frame]::FromBitmap($b32, 0, 0))
    return
}

[FishBot.Bot]::Debug = [bool]$DebugShots
[FishBot.Bot]::DebugDir = Join-Path $here 'debug'

if (-not [FishBot.Bot]::FindGame($processName)) {
    Write-Host "Jeu introuvable : lance '$processName' (pas reduit) puis relance le script." -ForegroundColor Red
    return
}

Write-Host "Relance Ranked prete. F8 = pause/reprise, F9 = quitter." -ForegroundColor Green
[void][FishBot.Win]::KeyHit(0x77); [void][FishBot.Win]::KeyHit(0x78)

$paused = $false
$launched = 0
$wins = 0
$lastAction = [DateTime]::Now
$warned = $false

while ($true) {
    if ([FishBot.Win]::KeyHit(0x78)) { break }
    if ([FishBot.Win]::KeyHit(0x77)) {
        $paused = -not $paused
        if ($paused) { Write-Host "Pause (F8 pour reprendre)" -ForegroundColor Magenta }
        else { Write-Host "Reprise" -ForegroundColor Green; $lastAction = [DateTime]::Now }
    }
    if ($paused -or -not [FishBot.Bot]::UpdateRect()) { Start-Sleep -Milliseconds 200; continue }

    $s = [FishBot.Ranked]::Detect([FishBot.Bot]::CaptureClient())
    switch ($s.Name) {
        'continue' {
            $wins++
            [FishBot.Bot]::Log("Fin de match -> Continue ($wins termines)")
            [FishBot.Bot]::SaveDebug("continue")
            [FishBot.Bot]::ClickClient($s.X, $s.Y)
            $lastAction = [DateTime]::Now; $warned = $false
            Start-Sleep -Seconds 2
        }
        'findmatch' {
            $launched++
            [FishBot.Bot]::Log("FIND MATCH (match #$launched)")
            [FishBot.Bot]::SaveDebug("findmatch")
            [FishBot.Bot]::ClickClient($s.X, $s.Y)
            $lastAction = [DateTime]::Now; $warned = $false
            Start-Sleep -Seconds 3
        }
        default {
            # match en cours (ou ecran inconnu) : on attend
            if (([DateTime]::Now - $lastAction).TotalMinutes -gt 10 -and -not $warned) {
                $dir = Join-Path $here 'debug'
                New-Item -ItemType Directory -Force $dir | Out-Null
                $p = Join-Path $dir ("ranked_inconnu_" + (Get-Date -Format 'HHmmss') + ".png")
                [FishBot.Bot]::SaveScreenshot($p)
                Write-Host "Aucun bouton reconnu depuis 10 min. Capture : $p" -ForegroundColor Red
                [console]::Beep(800, 300)
                $warned = $true
            }
            Start-Sleep -Seconds 1
        }
    }
}

Write-Host "Arret. $launched matchs lances, $wins termines." -ForegroundColor Red

