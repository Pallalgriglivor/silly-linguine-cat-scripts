# Bot de peche pour Silly Linguine Cat Simulator Deluxe Online
#
#   Cast! -> barre de timing -> attente -> Catch! -> mini-jeu (rythme / barres / cercle)
#   -> popup du poisson : Keep si Legendaire, sinon Sell -> on recommence
#
# Le jeu doit rester AU PREMIER PLAN (le bot envoie des touches). Si tu cliques
# ailleurs, le bot attend tout seul que tu reviennes sur le jeu.
#
#   F8 = pause / reprise      F9 = quitter
#
# Options :
#   -Latency 0.03          anticipation en secondes (augmente si le bot clique trop tard)
#   -BeatDelay 0           rythme : attente en ms avant d'appuyer (augmente si les notes sont jouees trop tot)
#   -KeepWords legend,myth mots qui declenchent "Keep" (lus par OCR sur la rarete)
#   -DebugShots            sauvegarde des captures dans .\debug pour regler le bot
#   -TestOcr <image.png>   teste juste la lecture de texte sur une image

param(
    [double]$Latency = 0.03,
    [int]$BeatDelay = 0,
    [string[]]$KeepWords = @('legend'),
    [switch]$DebugShots,
    [string]$TestOcr = ''
)

$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$processName = 'Silly Linguine Cat Simulator Deluxe Online'

Add-Type -AssemblyName System.Drawing
if (-not ('FishBot.Bot' -as [type])) {
    Add-Type -Path (Join-Path $here 'FishBot.cs') -ReferencedAssemblies System.Drawing
}

# ------------------------------------------------------------------ OCR Windows
$script:ocr = $null
try {
    Add-Type -AssemblyName System.Runtime.WindowsRuntime
    $null = [Windows.Media.Ocr.OcrEngine, Windows.Foundation, ContentType = WindowsRuntime]
    $null = [Windows.Graphics.Imaging.BitmapDecoder, Windows.Graphics, ContentType = WindowsRuntime]
    $null = [Windows.Graphics.Imaging.SoftwareBitmap, Windows.Graphics, ContentType = WindowsRuntime]
    $script:asTask = ([System.WindowsRuntimeSystemExtensions].GetMethods() | Where-Object {
        $_.Name -eq 'AsTask' -and $_.GetParameters().Count -eq 1 -and
        $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncOperation`1' })[0]
    $script:ocr = [Windows.Media.Ocr.OcrEngine]::TryCreateFromUserProfileLanguages()
} catch {
    $script:ocr = $null
}

function Wait-WinRT($op, [Type]$type) {
    $t = $script:asTask.MakeGenericMethod($type).Invoke($null, @($op))
    $t.Wait(-1) | Out-Null
    $t.Result
}

function Read-ImageText([System.Drawing.Bitmap]$bmp) {
    if (-not $script:ocr) { return $null }
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $ms.Position = 0
    $ras = [System.IO.WindowsRuntimeStreamExtensions]::AsRandomAccessStream($ms)
    $dec = Wait-WinRT ([Windows.Graphics.Imaging.BitmapDecoder]::CreateAsync($ras)) ([Windows.Graphics.Imaging.BitmapDecoder])
    $sb  = Wait-WinRT ($dec.GetSoftwareBitmapAsync()) ([Windows.Graphics.Imaging.SoftwareBitmap])
    $res = Wait-WinRT ($script:ocr.RecognizeAsync($sb)) ([Windows.Media.Ocr.OcrResult])
    $ms.Dispose()
    return $res.Text
}

if ($TestOcr) {
    # Teste la lecture d'une capture complete du popup (detection + decoupage en lignes + OCR)
    $img = [System.Drawing.Bitmap]::FromFile((Resolve-Path $TestOcr))
    $b32 = New-Object System.Drawing.Bitmap $img.Width, $img.Height, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($b32); $g.DrawImage($img, 0, 0, $img.Width, $img.Height); $g.Dispose()
    $f = [FishBot.Frame]::FromBitmap($b32, 0, 0)
    $p = [FishBot.Bot]::LocatePopup($f)
    if (-not $p) { "Popup non detecte"; return }
    $parts = foreach ($line in [FishBot.Bot]::RarityLines($f, $p)) { Read-ImageText $line }
    "OCR : " + ((@($parts) | Where-Object { $_ }) -join ' | ')
    return
}

# ------------------------------------------------------------------ Demarrage
[FishBot.Bot]::Latency = $Latency
[FishBot.Bot]::BeatDelay = $BeatDelay / 1000.0
[FishBot.Bot]::Debug = [bool]$DebugShots
[FishBot.Bot]::DebugDir = Join-Path $here 'debug'
[FishBot.Bot]::LettersFile = Join-Path $here 'letters.txt'
[void][FishBot.Bot]::LoadLetters()

if (-not [FishBot.Bot]::FindGame($processName)) {
    Write-Host "Jeu introuvable : lance '$processName' (pas reduit) puis relance le bot." -ForegroundColor Red
    return
}
if (-not $script:ocr) {
    Write-Host "OCR Windows indisponible : tous les poissons seront GARDES par securite." -ForegroundColor Yellow
}

Write-Host "Bot de peche pret. Fenetre du jeu : $([FishBot.Bot]::Client)" -ForegroundColor Green
Write-Host "Garde le jeu au premier plan. F8 = pause/reprise, F9 = quitter." -ForegroundColor Yellow
Write-Host "Poissons gardes si la rarete contient : $($KeepWords -join ', ')" -ForegroundColor Cyan
Write-Host "Lettres connues : $([FishBot.Bot]::KnownLetters())/26 (une lettre inconnue = bip, tape-la et elle est apprise)" -ForegroundColor Cyan

[void][FishBot.Win]::KeyHit(0x77); [void][FishBot.Win]::KeyHit(0x78)

$paused = $false
$waitingFocus = $false
$lastState = ''
$lastActive = [DateTime]::Now
$idleSaved = $false
$lastPopupAction = [DateTime]::MinValue
$stats = @{ Caught = 0; Kept = 0; Sold = 0 }

while (-not [FishBot.Bot]::StopRequested) {
    if ([FishBot.Bot]::CheckStop()) { break }
    if ([FishBot.Win]::KeyHit(0x77)) {
        $paused = -not $paused
        if ($paused) { Write-Host "Pause (F8 pour reprendre)" -ForegroundColor Magenta }
        else { Write-Host "Reprise" -ForegroundColor Green; $lastActive = [DateTime]::Now }
    }
    if ($paused) { Start-Sleep -Milliseconds 100; continue }

    if (-not [FishBot.Bot]::IsForeground() -or -not [FishBot.Bot]::UpdateRect()) {
        if (-not $waitingFocus) { Write-Host "En attente : clique sur la fenetre du jeu pour continuer..." -ForegroundColor DarkYellow }
        $waitingFocus = $true
        $lastActive = [DateTime]::Now
        Start-Sleep -Milliseconds 300
        continue
    }
    if ($waitingFocus) { Write-Host "Jeu au premier plan, on reprend." -ForegroundColor Green; $waitingFocus = $false }

    $frame = [FishBot.Bot]::CaptureClient()
    $s = [FishBot.Bot]::Detect($frame)

    if ($s.Name -ne 'none') { $lastActive = [DateTime]::Now; $idleSaved = $false }
    if ($s.Name -ne $lastState -and $DebugShots -and $s.Name -ne 'none') { [FishBot.Bot]::SaveDebug("state_" + $s.Name) }
    $lastState = $s.Name

    switch ($s.Name) {
        'button' {
            [FishBot.Bot]::Log("Clic sur Cast!/Catch!")
            [FishBot.Bot]::ClickClient($s.X, $s.Y)
            Start-Sleep -Milliseconds 700
        }
        'bar'    { [FishBot.Bot]::PlayBar($s.Y) }
        'circle' { [FishBot.Bot]::PlayCircle($s) }
        'beats'  { [FishBot.Bot]::PlayBeats($s) }
        'letter' { [FishBot.Bot]::PlayLetters() }
        'popup' {
            # Boutons trouves par leur couleur (ils remontent quand "Backpack full!" s'affiche).
            # Keep introuvable = bouton grise = sac plein.
            $sx = 0; $sy = 0; $kx = 0; $ky = 0
            [FishBot.Bot]::FindPopupButtons($frame, $s, [ref]$sx, [ref]$sy, [ref]$kx, [ref]$ky)

            # Ni Sell ni Keep visibles : popup en train d'apparaitre/disparaitre, ou autre fenetre
            # (menu Events...). On ne touche a rien et on attend.
            if ($sx -lt 0 -and $kx -lt 0) { Start-Sleep -Milliseconds 300; continue }

            if (([DateTime]::Now - $lastPopupAction).TotalSeconds -lt 3) {
                # Le popup est toujours la apres notre choix : on reessaie.
                $script:popupTries++
                $lastPopupAction = [DateTime]::Now
                if ($script:lastChoiceKeep -and ($kx -lt 0 -or $script:popupTries -ge 2)) {
                    [FishBot.Bot]::Log("Keep impossible (sac plein) -> SELL")
                    [FishBot.Bot]::SaveDebug("keep_refuse")
                    $stats.Kept--; $stats.Sold++
                    $script:lastChoiceKeep = $false
                }
                if ($script:lastChoiceKeep) {
                    if ($kx -ge 0) { [FishBot.Bot]::ClickClient($kx, $ky) } else { [FishBot.Bot]::Key(0x32) }
                } else {
                    if ($sx -ge 0) { [FishBot.Bot]::ClickClient($sx, $sy) } else { [FishBot.Bot]::Key(0x31) }
                }
                Start-Sleep -Milliseconds 1200
                continue
            }
            $script:popupTries = 0
            $text = $null
            try {
                $parts = foreach ($line in [FishBot.Bot]::RarityLines($frame, $s)) { Read-ImageText $line; $line.Dispose() }
                $text = (@($parts) | Where-Object { $_ }) -join ' | '
            } catch { $text = $null }
            # Par securite : si aucune rarete connue n'est lue, on GARDE le poisson.
            $keep = $true
            $rarityRead = $text -and ($text -match '(common|rare|epic|mythic|legend|exotic|divine|secret|special)')
            if ($rarityRead) {
                $keep = $false
                foreach ($k in $KeepWords) { if ($text -match [regex]::Escape($k)) { $keep = $true } }
            }
            $stats.Caught++
            $label = if ($text) { $text } else { '(texte illisible)' }
            if (-not $rarityRead) { $label += ' (rarete non lue, garde par securite)' }
            if ($keep -and $kx -lt 0 -and $sx -ge 0) {
                $keep = $false
                $label += ' (sac plein)'
            }
            if ($keep) {
                $stats.Kept++
                [FishBot.Bot]::Log("Poisson : $label -> KEEP")
                [FishBot.Bot]::SaveDebug("keep")
                if ($kx -ge 0) { [FishBot.Bot]::ClickClient($kx, $ky) } else { [FishBot.Bot]::Key(0x32) }
            } else {
                $stats.Sold++
                [FishBot.Bot]::Log("Poisson : $label -> SELL")
                if ($sx -ge 0) { [FishBot.Bot]::ClickClient($sx, $sy) } else { [FishBot.Bot]::Key(0x31) }
            }
            $script:lastChoiceKeep = $keep
            $lastPopupAction = [DateTime]::Now
            Write-Host ("   total : {0} peches, {1} gardes, {2} vendus" -f $stats.Caught, $stats.Kept, $stats.Sold) -ForegroundColor DarkGray
            Start-Sleep -Milliseconds 1200
        }
        default {
            # attente du poisson, animations... Si rien ne se passe pendant longtemps, on previent.
            if (([DateTime]::Now - $lastActive).TotalSeconds -gt 45 -and -not $idleSaved) {
                $dir = Join-Path $here 'debug'
                New-Item -ItemType Directory -Force $dir | Out-Null
                $p = Join-Path $dir ("inconnu_" + (Get-Date -Format 'HHmmss') + ".png")
                [FishBot.Bot]::SaveScreenshot($p)
                Write-Host "Rien de reconnu depuis 45 s. Capture enregistree : $p" -ForegroundColor Red
                [console]::Beep(800, 300)
                $idleSaved = $true
            }
            Start-Sleep -Milliseconds 60
        }
    }
}

Write-Host ("Arret. {0} peches, {1} gardes, {2} vendus." -f $stats.Caught, $stats.Kept, $stats.Sold) -ForegroundColor Red
