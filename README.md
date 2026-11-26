# Scripts pour Silly Linguine Cat Simulator Deluxe Online

Pêche automatique, relance des matchs Ranked et autoclicker. Rien à installer à part Git : les scripts tournent avec le PowerShell de Windows.

## Installation (une seule fois)

1. Installe Git : https://git-scm.com/download/win (options par défaut).
2. Ouvre **PowerShell** et colle :
   ```powershell
   git clone https://github.com/Pallalgriglivor/silly-linguine-cat-scripts.git "$env:USERPROFILE\Documents\fishbot"
   ```
3. Mets le jeu en **fenêtré** ou **plein écran fenêtré** (pas plein écran exclusif).

## Mettre à jour

```powershell
git -C "$env:USERPROFILE\Documents\fishbot" pull
```

## Utilisation

Dans tous les scripts : **F8** = pause / reprise, **F9** = arrêter.

### Pêche auto

```powershell
powershell -ExecutionPolicy Bypass -File "$env:USERPROFILE\Documents\fishbot\fishbot.ps1"
```

Fait tout seul : Cast, barre de timing, Catch, mini-jeux (rythme 1/2/3, barres, cercle). Garde les **Légendaires** (Keep), vend le reste (Sell). Si le sac est plein, il vend quand même. Si la rareté n'est pas lisible, il garde le poisson par sécurité.

Le jeu doit rester **au premier plan** (le script envoie des touches). Si tu cliques ailleurs, il attend que tu reviennes sur le jeu.

Réglages :

| Option | Effet |
|---|---|
| `-Latency 0.05` | La barre est validée trop tard : augmenter |
| `-BeatDelay 30` | Le rythme joue trop tôt : attendre 30 ms de plus |
| `-KeepWords legend,myth` | Garder aussi d'autres raretés |
| `-DebugShots` | Enregistre des captures dans `debug\` pour signaler un bug |

### Ranked auto

```powershell
powershell -ExecutionPolicy Bypass -File "$env:USERPROFILE\Documents\fishbot\ranked.ps1"
```

Clique FIND MATCH, attend la fin du match, clique Continue, recommence. Le jeu doit rester **visible** (pas caché par une autre fenêtre).

### Autoclicker (Plinko…)

```powershell
powershell -ExecutionPolicy Bypass -File "$env:USERPROFILE\Documents\fishbot\autoclick.ps1"
```

Demande l'intervalle (Entrée = 5 s), puis laisse 5 s pour placer la souris sur le bouton. Clique ensuite à cet endroit en boucle. **F6 / F7** = -1 s / +1 s. Ne bouge pas la fenêtre du jeu.

## Fichiers

| Fichier | Rôle |
|---|---|
| `fishbot.ps1` | Bot de pêche (boucle principale, OCR de la rareté) |
| `FishBot.cs` | Capture d'écran, détection des mini-jeux, envoi des touches |
| `ranked.ps1` / `Ranked.cs` | Relance des matchs Ranked |
| `autoclick.ps1` | Autoclicker simple |
