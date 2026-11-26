# Autoclicker simple
# - Place la souris sur le bouton à cliquer pendant le compte à rebours
# - Puis clic automatique toutes les $Interval secondes
# - F6 = -1 s, F7 = +1 s, F8 = pause / reprise, F9 = quitter (ou Ctrl+C)

param(
    [double]$Interval = 0,   # secondes entre deux clics (0 = demander au lancement)
    [int]$Countdown = 5      # secondes pour placer la souris
)

if ($Interval -le 0) {
    $answer = Read-Host "Intervalle entre deux clics en secondes (Entree = 5)"
    $answer = $answer.Trim().Replace(',', '.')
    $parsed = 0.0
    if ($answer -ne '' -and [double]::TryParse($answer, [Globalization.NumberStyles]::Float, [Globalization.CultureInfo]::InvariantCulture, [ref]$parsed) -and $parsed -gt 0) {
        $Interval = $parsed
    } else {
        if ($answer -ne '') { Write-Host "Valeur invalide, 5 s par defaut." -ForegroundColor Red }
        $Interval = 5
    }
}

Add-Type @"
using System;
using System.Runtime.InteropServices;
public static class Mouse {
    [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X; public int Y; }
    [DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern void mouse_event(uint f, uint dx, uint dy, uint d, UIntPtr e);
    [DllImport("user32.dll")] public static extern short GetAsyncKeyState(int vKey);
    public static void Click() {
        mouse_event(0x0002, 0, 0, 0, UIntPtr.Zero); // bouton gauche enfoncé
        System.Threading.Thread.Sleep(40);
        mouse_event(0x0004, 0, 0, 0, UIntPtr.Zero); // bouton gauche relâché
    }
    public static bool Pressed(int vKey) { return (GetAsyncKeyState(vKey) & 0x0001) != 0; }
}
"@

$VK_F6 = 0x75
$VK_F7 = 0x76
$VK_F8 = 0x77
$VK_F9 = 0x78

Write-Host "Place ta souris sur le bouton a cliquer..." -ForegroundColor Cyan
for ($i = $Countdown; $i -gt 0; $i--) {
    Write-Host "  $i..."
    Start-Sleep -Seconds 1
}

$target = New-Object Mouse+POINT
[Mouse]::GetCursorPos([ref]$target) | Out-Null
Write-Host "Cible enregistree : X=$($target.X) Y=$($target.Y)" -ForegroundColor Green
Write-Host "Clic toutes les $Interval s. F6 = -1 s, F7 = +1 s, F8 = pause/reprise, F9 = quitter." -ForegroundColor Yellow

# Vide les appuis de touches éventuels avant de démarrer
[Mouse]::Pressed($VK_F6) | Out-Null
[Mouse]::Pressed($VK_F7) | Out-Null
[Mouse]::Pressed($VK_F8) | Out-Null
[Mouse]::Pressed($VK_F9) | Out-Null

$paused = $false
$count = 0
$next = [DateTime]::Now
$last = [DateTime]::Now

while ($true) {
    if ([Mouse]::Pressed($VK_F9)) { Write-Host "Arret." -ForegroundColor Red; break }
    if ([Mouse]::Pressed($VK_F6)) {
        $Interval = [Math]::Max(1, $Interval - 1)
        $next = $last.AddSeconds($Interval)
        Write-Host "Intervalle : $Interval s" -ForegroundColor Cyan
    }
    if ([Mouse]::Pressed($VK_F7)) {
        $Interval = $Interval + 1
        $next = $last.AddSeconds($Interval)
        Write-Host "Intervalle : $Interval s" -ForegroundColor Cyan
    }
    if ([Mouse]::Pressed($VK_F8)) {
        $paused = -not $paused
        if ($paused) { Write-Host "Pause (F8 pour reprendre)" -ForegroundColor Magenta }
        else { Write-Host "Reprise" -ForegroundColor Green; $next = [DateTime]::Now }
    }

    if (-not $paused -and [DateTime]::Now -ge $next) {
        # Sauvegarde la position actuelle, clique sur la cible, puis remet la souris
        $current = New-Object Mouse+POINT
        [Mouse]::GetCursorPos([ref]$current) | Out-Null
        [Mouse]::SetCursorPos($target.X, $target.Y) | Out-Null
        Start-Sleep -Milliseconds 30
        [Mouse]::Click()
        [Mouse]::SetCursorPos($current.X, $current.Y) | Out-Null

        $count++
        Write-Host ("[{0:HH:mm:ss}] Clic #{1}" -f [DateTime]::Now, $count)
        $last = [DateTime]::Now
        $next = $last.AddSeconds($Interval)
    }

    Start-Sleep -Milliseconds 50
}
