// Moteur du bot de peche : capture d'ecran, detection des mini-jeux, envoi des touches.
// Compile a la volee par fishbot.ps1 (C# 5, compatible Windows PowerShell 5.1).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace FishBot
{
    // ------------------------------------------------------------------ Image
    public class Frame
    {
        public int OX, OY, W, H, Stride;   // OX/OY = position de la capture dans la fenetre du jeu
        public byte[] Px;

        public static Frame FromBitmap(Bitmap bmp, int ox, int oy)
        {
            Frame f = new Frame();
            f.OX = ox; f.OY = oy; f.W = bmp.Width; f.H = bmp.Height;
            BitmapData d = bmp.LockBits(new Rectangle(0, 0, f.W, f.H), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            f.Stride = d.Stride;
            f.Px = new byte[d.Stride * f.H];
            Marshal.Copy(d.Scan0, f.Px, 0, f.Px.Length);
            bmp.UnlockBits(d);
            return f;
        }

        // Coordonnees exprimees dans la fenetre du jeu. Hors capture : gris neutre.
        public void Get(int x, int y, out int r, out int g, out int b)
        {
            x -= OX; y -= OY;
            if (x < 0 || y < 0 || x >= W || y >= H) { r = g = b = 128; return; }
            int i = y * Stride + x * 4;
            b = Px[i]; g = Px[i + 1]; r = Px[i + 2];
        }
    }

    public class State
    {
        public string Name = "none";
        public int X, Y, R;               // centre / rayon (cercle, bouton, cibles)
        public int L, T, Rt, B;           // cadre (popup)
        public int[] Lanes;               // colonnes du jeu de rythme
        public override string ToString()
        {
            string s = Name + " X=" + X + " Y=" + Y + " R=" + R;
            if (Name == "popup") s += " L=" + L + " T=" + T + " R=" + Rt + " B=" + B;
            if (Lanes != null) s += " lanes=" + Lanes[0] + "," + Lanes[1] + "," + Lanes[2];
            return s;
        }
    }

    // --------------------------------------------------------------- Windows
    public static class Win
    {
        [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
        [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] public static extern bool GetClientRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] public static extern bool ClientToScreen(IntPtr h, ref POINT p);
        [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT p);
        [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
        [DllImport("user32.dll")] public static extern void mouse_event(uint f, uint dx, uint dy, uint d, UIntPtr e);
        [DllImport("user32.dll")] public static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr e);
        [DllImport("user32.dll")] public static extern uint MapVirtualKey(uint code, uint type);
        [DllImport("user32.dll")] public static extern short GetAsyncKeyState(int vk);

        public static bool KeyHit(int vk) { return (GetAsyncKeyState(vk) & 0x0001) != 0; }
        public static bool KeyDown(int vk) { return (GetAsyncKeyState(vk) & 0x8000) != 0; }
    }

    // ------------------------------------------------------------------- Bot
    public static class Bot
    {
        public const int VK_SPACE = 0x20, VK_F8 = 0x77, VK_F9 = 0x78;

        public static IntPtr Hwnd = IntPtr.Zero;
        public static Rectangle Client;          // zone cliente du jeu, en coordonnees ecran
        public static double Latency = 0.03;     // anticipation (s) pour les mini-jeux de timing
        public static bool Debug = false;
        public static string DebugDir = "";
        public static bool StopRequested = false;
        public static Bitmap LastBmp;            // derniere capture (pour OCR / debug)

        static Stopwatch clock = Stopwatch.StartNew();
        static Dictionary<long, Bitmap> bmpCache = new Dictionary<long, Bitmap>();

        public static double Now() { return clock.Elapsed.TotalSeconds; }

        public static void Log(string msg)
        {
            Console.WriteLine("[" + DateTime.Now.ToString("HH:mm:ss") + "] " + msg);
        }

        // ---- fenetre
        public static bool FindGame(string processName)
        {
            Win.SetProcessDPIAware();
            foreach (Process p in Process.GetProcessesByName(processName))
            {
                if (p.MainWindowHandle != IntPtr.Zero) { Hwnd = p.MainWindowHandle; return UpdateRect(); }
            }
            return false;
        }

        public static bool UpdateRect()
        {
            if (Hwnd == IntPtr.Zero || Win.IsIconic(Hwnd)) return false;
            Win.RECT rc; Win.POINT p = new Win.POINT();
            if (!Win.GetClientRect(Hwnd, out rc)) return false;
            Win.ClientToScreen(Hwnd, ref p);
            Client = new Rectangle(p.X, p.Y, rc.Right - rc.Left, rc.Bottom - rc.Top);
            return Client.Width > 100 && Client.Height > 100;
        }

        public static bool IsForeground() { return Win.GetForegroundWindow() == Hwnd; }

        public static bool CheckStop()
        {
            if (Win.KeyHit(VK_F9) || Win.KeyDown(VK_F9)) StopRequested = true;
            return StopRequested;
        }

        // ---- capture (coordonnees dans la fenetre du jeu)
        public static Frame Capture(int x, int y, int w, int h)
        {
            if (x < 0) { w += x; x = 0; }
            if (y < 0) { h += y; y = 0; }
            if (x + w > Client.Width) w = Client.Width - x;
            if (y + h > Client.Height) h = Client.Height - y;
            if (w < 1) w = 1;
            if (h < 1) h = 1;
            long key = ((long)w << 32) | (uint)h;
            Bitmap bmp;
            if (!bmpCache.TryGetValue(key, out bmp))
            {
                bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
                bmpCache[key] = bmp;
            }
            using (Graphics g = Graphics.FromImage(bmp))
                g.CopyFromScreen(Client.X + x, Client.Y + y, 0, 0, new Size(w, h), CopyPixelOperation.SourceCopy);
            LastBmp = bmp;
            return Frame.FromBitmap(bmp, x, y);
        }

        public static Frame CaptureClient() { return Capture(0, 0, Client.Width, Client.Height); }

        public static void SaveDebug(string tag)
        {
            if (!Debug || LastBmp == null) return;
            try
            {
                Directory.CreateDirectory(DebugDir);
                string path = Path.Combine(DebugDir, DateTime.Now.ToString("HHmmss_fff") + "_" + tag + ".png");
                LastBmp.Save(path, ImageFormat.Png);
            }
            catch { }
        }

        public static void SaveScreenshot(string path)
        {
            CaptureClient();
            LastBmp.Save(path, ImageFormat.Png);
        }

        // ---- entrees
        public static void Key(int vk)
        {
            byte scan = (byte)Win.MapVirtualKey((uint)vk, 0);
            Win.keybd_event((byte)vk, scan, 0, UIntPtr.Zero);
            Thread.Sleep(20);
            Win.keybd_event((byte)vk, scan, 2, UIntPtr.Zero);
        }

        public static void ClickClient(int x, int y)
        {
            Win.POINT old;
            Win.GetCursorPos(out old);
            Win.SetCursorPos(Client.X + x, Client.Y + y);
            Thread.Sleep(30);
            Win.mouse_event(0x0002, 0, 0, 0, UIntPtr.Zero);
            Thread.Sleep(40);
            Win.mouse_event(0x0004, 0, 0, 0, UIntPtr.Zero);
            Thread.Sleep(20);
            Win.SetCursorPos(old.X, old.Y);
        }

        // ---- classes de couleur (mesurees sur les captures du jeu)
        static int Max3(int a, int b, int c) { return Math.Max(a, Math.Max(b, c)); }
        static int Min3(int a, int b, int c) { return Math.Min(a, Math.Min(b, c)); }
        public static bool IsPink(int r, int g, int b) { return r > 195 && g > 90 && g < 175 && b > 90 && b < 175 && r - g > 60; }
        public static bool IsGreen(int r, int g, int b) { return g > 120 && r < 100 && b < 100 && g - r > 60; }
        public static bool IsYellow(int r, int g, int b) { return r > 170 && g > 170 && b < 120 && Math.Abs(r - g) < 60; }
        public static bool IsDark(int r, int g, int b) { return r + g + b < 80; }
        public static bool IsCyan(int r, int g, int b) { return b > 150 && g > 120 && r < 110 && b - r > 80; }
        public static bool IsRed(int r, int g, int b) { return r > 140 && g < 110 && b < 110 && r - g > 70 && r - b > 70; }
        public static bool IsSat(int r, int g, int b) { int mx = Max3(r, g, b); return mx > 120 && mx - Min3(r, g, b) > 90; }
        public static bool IsButton(int r, int g, int b) { return r > 165 && g > 230 && b > 230 && b - r >= 6 && b - r <= 90; }
        public static bool IsNavy(int r, int g, int b) { return r < 60 && g < 60 && b < 80 && Max3(r, g, b) - Min3(r, g, b) < 30; }
        public static bool IsBorderRed(int r, int g, int b) { return r > 200 && g < 100 && b < 100; }

        // ================================================================ Detection globale
        public static State Detect(Frame f)
        {
            State s;
            if ((s = LocatePopup(f)) != null) return s;
            int by = LocateBar(f);
            if (by >= 0) { s = new State(); s.Name = "bar"; s.Y = by; return s; }
            if ((s = LocateBeats(f)) != null) return s;
            if ((s = LocateLetter(f)) != null) return s;
            if ((s = LocateCircle(f)) != null) return s;
            if ((s = LocateButton(f)) != null) return s;
            return new State();
        }

        // ---- popup "You caught a fish"
        public static State LocatePopup(Frame f)
        {
            int r, g, b, navy = 0, tot = 0;
            for (int y = f.OY + f.H * 3 / 10; y < f.OY + f.H * 7 / 10; y += 6)
                for (int x = f.OX + f.W * 3 / 10; x < f.OX + f.W * 7 / 10; x += 6)
                {
                    f.Get(x, y, out r, out g, out b); tot++;
                    if (IsNavy(r, g, b)) navy++;
                }
            if (tot == 0 || navy < tot * 0.35) return null;

            // La couleur de la bordure depend de la rarete (rouge, violet...) : on cherche, depuis
            // l'exterieur, un trait colore immediatement suivi du fond bleu nuit du popup.
            int cy = f.OY + f.H / 2, cx = f.OX + f.W / 2;
            int L = FindBorder(f, f.OX, cy, 1, 0, cx - f.OX);
            int R = FindBorder(f, f.OX + f.W - 1, cy, -1, 0, f.OX + f.W - 1 - cx);
            if (L < 0 || R < 0 || R - L < f.W / 4) return null;
            int mx = (L + R) / 2;
            int T = FindBorder(f, mx, f.OY, 0, 1, cy - f.OY);
            int B = FindBorder(f, mx, f.OY + f.H - 1, 0, -1, f.OY + f.H - 1 - cy);
            if (T < 0) T = f.OY;
            if (B < 0 || B - T < (R - L) / 2) B = Math.Min(f.OY + f.H - 1, T + (int)((R - L) * 0.88));
            State s = new State(); s.Name = "popup"; s.L = L; s.Rt = R; s.T = T; s.B = B;
            s.X = mx; s.Y = (T + B) / 2;
            return s;
        }

        // Boutons Sell (vert 62,237,140) et Keep (bleu 89,208,248 ; gris quand le sac est plein)
        // cherches par couleur dans le bas du popup : leur position change ("Backpack full!" les remonte).
        public static bool IsSellButton(int r, int g, int b) { return g > 205 && r < 110 && b > 105 && b < 180 && g - b > 60; }
        public static bool IsKeepButton(int r, int g, int b) { return b > 215 && g > 170 && g < 235 && r < 140 && b - r > 100; }

        public static void FindPopupButtons(Frame f, State p, out int sellX, out int sellY, out int keepX, out int keepY)
        {
            int r, g, b, h = p.B - p.T;
            List<int> sx = new List<int>(), sy = new List<int>(), kx = new List<int>(), ky = new List<int>();
            for (int y = p.T + h * 55 / 100; y < p.B; y += 2)
                for (int x = p.L; x < p.Rt; x += 2)
                {
                    f.Get(x, y, out r, out g, out b);
                    if (IsSellButton(r, g, b)) { sx.Add(x); sy.Add(y); }
                    else if (IsKeepButton(r, g, b)) { kx.Add(x); ky.Add(y); }
                }
            int min = Math.Max(20, (p.Rt - p.L) * h / 4000);
            sellX = sellY = keepX = keepY = -1;
            if (sx.Count >= min) { sx.Sort(); sy.Sort(); sellX = sx[sx.Count / 2]; sellY = sy[sy.Count / 2]; }
            if (kx.Count >= min) { kx.Sort(); ky.Sort(); keepX = kx[kx.Count / 2]; keepY = ky[ky.Count / 2]; }
        }

        // Decoupe la zone nom/rarete en lignes de texte (une image par ligne, avec marge blanche) :
        // l'OCR Windows saute parfois un mot seul ("Rare") quand il lit tout le bloc d'un coup.
        public static List<Bitmap> RarityLines(Frame f, State p)
        {
            List<Bitmap> lines = new List<Bitmap>();
            Bitmap crop = RarityCrop(f, p);
            int w = crop.Width, h = crop.Height;
            bool[] ink = new bool[h];
            for (int y = 0; y < h; y++)
            {
                int c = 0;
                for (int x = 0; x < w; x += 2) if (crop.GetPixel(x, y).R < 128) c++;
                ink[y] = c >= 2;
            }
            // bouche les petits trous (point du i, accents) pour ne pas couper une ligne en deux
            int lastInk = -100;
            for (int y = 0; y < h; y++)
            {
                if (!ink[y]) continue;
                if (y - lastInk > 1 && y - lastInk <= 8) for (int k = lastInk + 1; k < y; k++) ink[k] = true;
                lastInk = y;
            }
            int pad = 30, y0 = -1;
            for (int y = 0; y <= h; y++)
            {
                bool on = y < h && ink[y];
                if (on && y0 < 0) y0 = y;
                if (!on && y0 >= 0)
                {
                    int lh = y - y0;
                    if (lh >= 12)
                    {
                        Bitmap line = new Bitmap(w + 2 * pad, lh + 2 * pad, PixelFormat.Format24bppRgb);
                        using (Graphics g = Graphics.FromImage(line))
                        {
                            g.Clear(Color.White);
                            g.DrawImage(crop, new Rectangle(pad, pad, w, lh), new Rectangle(0, y0, w, lh), GraphicsUnit.Pixel);
                        }
                        lines.Add(line);
                    }
                    y0 = -1;
                }
            }
            crop.Dispose();
            return lines;
        }

        // Parcourt depuis (x,y) dans la direction (dx,dy) : renvoie la position du premier trait
        // colore (2 a 20 px) suivi d'au moins 10 px de fond bleu nuit. -1 si rien.
        static int FindBorder(Frame f, int x, int y, int dx, int dy, int steps)
        {
            int r, g, b, satStart = -1, satLen = 0;
            for (int k = 0; k < steps; k++)
            {
                int px = x + dx * k, py = y + dy * k;
                f.Get(px, py, out r, out g, out b);
                bool sat = Max3(r, g, b) > 150 && Max3(r, g, b) - Min3(r, g, b) > 80;
                if (sat)
                {
                    if (satLen == 0) satStart = k;
                    satLen++;
                    continue;
                }
                if (satLen >= 2 && satLen <= 20)
                {
                    // trait colore termine : le fond du popup doit suivre (quelques px d'anti-crenelage toleres)
                    int navy = 0;
                    for (int j = k; j < Math.Min(steps, k + 16); j++)
                    {
                        f.Get(x + dx * j, y + dy * j, out r, out g, out b);
                        if (IsNavy(r, g, b)) navy++;
                    }
                    if (navy >= 10) return dx != 0 ? x + dx * satStart : y + dy * satStart;
                }
                satLen = 0;
            }
            return -1;
        }

        // Zone nom + rarete du poisson, en noir sur blanc et agrandie x2 pour l'OCR.
        public static Bitmap RarityCrop(Frame f, State p)
        {
            int w = p.Rt - p.L, h = p.B - p.T;
            int x0 = p.L + (int)(w * 0.03), x1 = p.L + (int)(w * 0.42);
            int y0 = p.T + (int)(h * 0.36), y1 = p.T + (int)(h * 0.66);
            int cw = Math.Max(1, x1 - x0), ch = Math.Max(1, y1 - y0);
            Bitmap outBmp = new Bitmap(cw * 2, ch * 2, PixelFormat.Format24bppRgb);
            int r, g, b;
            for (int y = 0; y < ch; y++)
                for (int x = 0; x < cw; x++)
                {
                    f.Get(x0 + x, y0 + y, out r, out g, out b);
                    Color c = Max3(r, g, b) > 110 ? Color.Black : Color.White;
                    outBmp.SetPixel(2 * x, 2 * y, c); outBmp.SetPixel(2 * x + 1, 2 * y, c);
                    outBmp.SetPixel(2 * x, 2 * y + 1, c); outBmp.SetPixel(2 * x + 1, 2 * y + 1, c);
                }
            return outBmp;
        }

        // ---- barre de timing (rose / jaune / vert + curseur noir)
        public static int LocateBar(Frame f)
        {
            int r, g, b, best = 0, bestY = -1;
            int[] counts = new int[f.H];
            for (int y = f.OY + f.H / 10; y < f.OY + f.H * 9 / 10; y += 3)
            {
                int c = 0, gr = 0, ye = 0;
                for (int x = f.OX; x < f.OX + f.W; x += 2)
                {
                    f.Get(x, y, out r, out g, out b);
                    if (IsPink(r, g, b)) c++;
                    else if (g > 90 && r < 100 && g - r > 55 && g - b > 45) gr++;   // vert, meme sombre
                    else if (IsYellow(r, g, b)) ye++;
                }
                // une vraie barre a toujours sa zone verte (minuscule aux hautes difficultes) et jaune
                if (gr < 1 || ye < 3) c = 0;
                counts[y - f.OY] = c;
                if (c > best) { best = c; bestY = y; }
            }
            if (best * 2 < f.W * 0.10) return -1;
            int y0 = bestY, y1 = bestY;
            for (int y = bestY; y >= f.OY + f.H / 10; y -= 3) { if (counts[y - f.OY] >= best * 0.6) y0 = y; else break; }
            for (int y = bestY; y < f.OY + f.H * 9 / 10; y += 3) { if (counts[y - f.OY] >= best * 0.6) y1 = y; else break; }
            return (y0 + y1) / 2;
        }

        public static bool AnalyzeBar(Frame f, int y, out int x0, out int x1, out int g0, out int g1, out int cursor)
        {
            x0 = -1; x1 = -1; g0 = -1; g1 = -1; cursor = -1;
            int r, g, b, pink = 0;
            int xs = f.OX, xe = f.OX + f.W;
            for (int x = xs; x < xe; x++)
            {
                f.Get(x, y, out r, out g, out b);
                bool col = IsPink(r, g, b) || IsYellow(r, g, b) || IsGreen(r, g, b);
                if (col) { if (x0 < 0) x0 = x; x1 = x; }
                if (IsPink(r, g, b)) pink++;
            }
            if (pink < 40 || x1 - x0 < f.W / 8) return false;

            // plus longue zone verte (trous jusqu'a 16 px toleres : le curseur noir la coupe en deux)
            int runS = -1, last = -100;
            for (int x = x0; x <= x1; x++)
            {
                f.Get(x, y, out r, out g, out b);
                if (IsGreen(r, g, b))
                {
                    if (x - last > 16) runS = x;
                    last = x;
                    if (g0 < 0 || last - runS > g1 - g0) { g0 = runS; g1 = last; }
                }
            }
            // curseur : trait noir a l'interieur de la barre
            int best = -1, bestLen = 0, cs = -1;
            for (int x = x0 + 1; x < x1; x++)
            {
                f.Get(x, y, out r, out g, out b);
                if (IsDark(r, g, b)) { if (cs < 0) cs = x; }
                else if (cs >= 0)
                {
                    int len = x - cs;
                    if (len >= 1 && len <= 20 && len > bestLen) { bestLen = len; best = cs + len / 2; }
                    cs = -1;
                }
            }
            cursor = best;
            return true;
        }

        // Verifie (au plus toutes les 0,3 s) si le popup du poisson est apparu : fin du mini-jeu.
        public static bool PopupShown(ref double lastCheck)
        {
            if (Now() - lastCheck < 0.3) return false;
            lastCheck = Now();
            return LocatePopup(CaptureClient()) != null;
        }

        public static void PlayBar(int barY)
        {
            double lastSeen = Now(), prevT = -1, prevRel = 0, vrel = 0, popT = Now(), lastPress = Now();
            int presses = 0;
            Log("Mini-jeu : barre de timing");
            SaveDebug("bar_start");
            while (!CheckStop())
            {
                if (!IsForeground()) { Thread.Sleep(100); lastPress = Now(); continue; }
                if (PopupShown(ref popT)) break;

                // Filet de securite : si la barre n'est pas validee au bout de 10 s (zone trop
                // etroite, curseur trop rapide...), on appuie quand meme pour que la partie continue.
                if (Now() - lastPress > 10)
                {
                    Key(VK_SPACE);
                    Log("  barre non validee depuis 10 s : appui au hasard pour continuer");
                    SaveDebug("bar_timeout");
                    Thread.Sleep(350);
                    lastPress = Now(); prevT = -1; vrel = 0;
                    continue;
                }

                Frame f = Capture(0, barY - 2, Client.Width, 5);
                int x0, x1, g0, g1, cx;
                bool ok = AnalyzeBar(f, barY, out x0, out x1, out g0, out g1, out cx);
                double t = Now();
                if (!ok)
                {
                    if (t - lastSeen > 1.5) break;
                    int ny = LocateBar(CaptureClient());
                    if (ny >= 0) barY = ny;
                    prevT = -1;
                    Thread.Sleep(15);
                    continue;
                }
                lastSeen = t;
                if (g0 < 0 || cx < 0) { prevT = -1; continue; }

                double rel = cx - (g0 + g1) / 2.0;
                if (prevT > 0)
                {
                    double dt = t - prevT;
                    if (dt > 0.001)
                    {
                        double vi = (rel - prevRel) / dt;
                        vrel = (vrel == 0 || Math.Sign(vi) != Math.Sign(vrel)) ? vi : 0.5 * vrel + 0.5 * vi;
                    }
                }
                prevT = t; prevRel = rel;

                double half = (g1 - g0) / 2.0;
                double margin = Math.Max(2.0, half * 0.3);
                double relp = rel + vrel * Latency;
                if (Math.Abs(relp) <= half - margin && Math.Abs(rel) <= half)
                {
                    Key(VK_SPACE);
                    presses++;
                    Log("  barre validee (#" + presses + ")");
                    SaveDebug("bar_press");
                    Thread.Sleep(350);
                    prevT = -1; vrel = 0; lastPress = Now();
                }
            }
        }

        // ---- cercle (anneaux vert / jaune, cercle noir qui retrecit)
        public static State LocateCircle(Frame f)
        {
            int r, g, b;
            List<int> xs = new List<int>(), ys = new List<int>();
            for (int y = f.OY + f.H / 12; y < f.OY + f.H * 95 / 100; y += 3)
                for (int x = f.OX; x < f.OX + f.W; x += 3)
                {
                    f.Get(x, y, out r, out g, out b);
                    if (IsYellow(r, g, b)) { xs.Add(x); ys.Add(y); }
                }
            if (xs.Count * 9 < f.W * f.H * 0.003) return null;
            List<int> sx = new List<int>(xs), sy = new List<int>(ys);
            sx.Sort(); sy.Sort();
            int cx = sx[sx.Count / 2], cy = sy[sy.Count / 2];
            List<double> d = new List<double>();
            for (int i = 0; i < xs.Count; i++) d.Add(Math.Sqrt((xs[i] - cx) * (xs[i] - cx) + (ys[i] - cy) * (ys[i] - cy)));
            d.Sort();
            int yr = (int)d[(int)(d.Count * 0.75)];
            if (yr < 15) return null;
            // affinage : bords exterieurs de l'anneau jaune sur la ligne et la colonne du centre
            for (int it = 0; it < 3; it++)
            {
                int lo, hi;
                if (!YellowExtent(f, cx, cy, 1, 0, (int)(yr * 1.6), out lo, out hi)) break;
                cx = (lo + hi) / 2;
                int rx = (hi - lo) / 2;
                if (!YellowExtent(f, cx, cy, 0, 1, (int)(yr * 1.6), out lo, out hi)) break;
                cy = (lo + hi) / 2;
                yr = Math.Max(rx, (hi - lo) / 2);
            }
            // un anneau : peu de jaune pres du centre, et du vert juste a l'exterieur
            int inner = 0;
            foreach (double v in d) if (v < yr * 0.45) inner++;
            if (inner > d.Count * 0.15) return null;
            int greenDirs = 0;
            for (int k = 0; k < 16; k++)
            {
                double a = k * Math.PI / 8;
                for (double rr = yr * 1.0; rr < yr * 1.6; rr += 2)
                {
                    f.Get(cx + (int)(Math.Cos(a) * rr), cy + (int)(Math.Sin(a) * rr), out r, out g, out b);
                    if (IsGreen(r, g, b)) { greenDirs++; break; }
                }
            }
            if (greenDirs < 4) return null;
            State s = new State(); s.Name = "circle"; s.X = cx; s.Y = cy; s.R = yr;
            return s;
        }

        // Premier / dernier pixel jaune le long d'un axe passant par (cx,cy), dans un rayon donne.
        static bool YellowExtent(Frame f, int cx, int cy, int dx, int dy, int reach, out int lo, out int hi)
        {
            lo = int.MaxValue; hi = int.MinValue;
            int r, g, b;
            for (int k = -reach; k <= reach; k++)
            {
                f.Get(cx + dx * k, cy + dy * k, out r, out g, out b);
                if (IsYellow(r, g, b))
                {
                    int p = dx != 0 ? cx + k : cy + k;
                    if (p < lo) lo = p;
                    if (p > hi) hi = p;
                }
            }
            return hi - lo > 20;
        }

        public static void AnalyzeCircle(Frame f, int cx, int cy, int yr, out int greenCount, out int darkBetween, out int yellowDirs)
        {
            greenCount = 0; darkBetween = 0; yellowDirs = 0;
            int r, g, b;
            int rmin = (int)(yr * 0.98), rmax = (int)(yr * 2.0);
            int n = rmax - rmin + 1;
            char[] cls = new char[n];
            for (int k = 0; k < 24; k++)
            {
                double a = k * Math.PI / 12, ca = Math.Cos(a), sa = Math.Sin(a);
                for (int rr = (int)(yr * 0.7); rr < yr; rr += 2)
                {
                    f.Get(cx + (int)(ca * rr), cy + (int)(sa * rr), out r, out g, out b);
                    if (IsYellow(r, g, b)) { yellowDirs++; break; }
                }
                int firstG = -1, lastG = -1;
                for (int i = 0; i < n; i++)
                {
                    int rr = rmin + i;
                    f.Get(cx + (int)(ca * rr), cy + (int)(sa * rr), out r, out g, out b);
                    cls[i] = IsGreen(r, g, b) ? 'G' : (IsDark(r, g, b) ? 'D' : 'o');
                    if (cls[i] == 'G') { greenCount++; if (firstG < 0) firstG = i; lastG = i; }
                }
                if (firstG >= 0)
                {
                    int run = 0;
                    for (int i = firstG; i <= lastG; i++)
                    {
                        if (cls[i] == 'D') { run++; if (run >= 2) { darkBetween++; break; } }
                        else run = 0;
                    }
                }
            }
        }

        public static void PlayCircle(State s)
        {
            int cx = s.X, cy = s.Y, yr = s.R, maxGreen = 0, frames = 0, presses = 0;
            double lastSeen = Now(), popT = Now();
            Log("Mini-jeu : cercle");
            SaveDebug("circle_start");
            while (!CheckStop())
            {
                if (!IsForeground()) { Thread.Sleep(100); continue; }
                if (PopupShown(ref popT)) break;
                int half = (int)(yr * 2.1) + 4;
                Frame f = Capture(cx - half, cy - half, 2 * half, 2 * half);
                int gc, db, yd;
                AnalyzeCircle(f, cx, cy, yr, out gc, out db, out yd);
                double t = Now();
                if (yd < 6)
                {
                    if (t - lastSeen > 1.2) break;
                    State ns = LocateCircle(CaptureClient());
                    if (ns != null) { cx = ns.X; cy = ns.Y; yr = ns.R; maxGreen = 0; frames = 0; }
                    Thread.Sleep(15);
                    continue;
                }
                lastSeen = t;
                frames++;
                if (gc > maxGreen) maxGreen = gc;
                if (frames >= 4 && maxGreen >= 30 && (gc < maxGreen * 0.45 || db >= 5))
                {
                    Key(VK_SPACE);
                    presses++;
                    Log("  cercle valide (vert " + gc + "/" + maxGreen + ", rayons " + db + ")");
                    SaveDebug("circle_press");
                    Thread.Sleep(700);
                    maxGreen = 0; frames = 0;
                    State ns = LocateCircle(CaptureClient());
                    if (ns != null) { cx = ns.X; cy = ns.Y; yr = ns.R; }
                }
            }
        }

        // ---- jeu de rythme (touches 1 / 2 / 3)
        static int Median(List<int> v) { if (v.Count == 0) return -1; v.Sort(); return v[v.Count / 2]; }

        public static State LocateBeats(Frame f)
        {
            int r, g, b;
            int yStart = f.OY + f.H * 40 / 100, yEnd = f.OY + f.H;
            // 1) cible du milieu (cyan) : bloc de lignes le plus bas contenant du cyan
            int[] rowCount = new int[f.H];
            for (int y = yStart; y < yEnd; y += 2)
            {
                int c = 0;
                for (int x = f.OX; x < f.OX + f.W; x += 2) { f.Get(x, y, out r, out g, out b); if (IsCyan(r, g, b)) c++; }
                rowCount[y - f.OY] = c;
            }
            int minRow = Math.Max(3, f.H / 200);
            int bottom = -1, top = -1;
            for (int y = yEnd - 1; y >= yStart; y--)
            {
                if ((y - yStart) % 2 != 0) continue;
                bool on = rowCount[y - f.OY] >= minRow;
                if (bottom < 0) { if (on) bottom = top = y; }
                else if (on) top = y;
                else if (top - y > 6) break;
            }
            if (bottom < 0 || bottom - top < f.H / 25) return null;
            List<int> cxs = new List<int>();
            int cMin = int.MaxValue, cMax = int.MinValue;
            for (int y = top; y <= bottom; y += 2)
                for (int x = f.OX; x < f.OX + f.W; x += 2)
                {
                    f.Get(x, y, out r, out g, out b);
                    if (IsCyan(r, g, b)) { cxs.Add(x); }
                }
            int ccx = Median(cxs);
            cxs.Sort();
            cMin = cxs[(int)(cxs.Count * 0.02)]; cMax = cxs[(int)(cxs.Count * 0.98)];
            int rT = (cMax - cMin) / 2;
            if (rT < f.H / 50) return null;
            int yc = bottom - rT;
            if (bottom - top < rT) yc = (top + bottom) / 2;

            // 2) cibles verte (1) a gauche et rouge (3) a droite, sur la meme hauteur
            List<int> gx = new List<int>(), rx = new List<int>();
            for (int y = yc - rT / 2; y <= yc + rT / 2; y += 2)
                for (int x = ccx - 4 * rT; x <= ccx + 4 * rT; x += 2)
                {
                    f.Get(x, y, out r, out g, out b);
                    if (x < ccx - rT && IsGreen(r, g, b)) gx.Add(x);
                    if (x > ccx + rT && IsRed(r, g, b)) rx.Add(x);
                }
            if (gx.Count < rT || rx.Count < rT) return null;
            int lx = Median(gx), rxm = Median(rx);
            int d1 = ccx - lx, d2 = rxm - ccx;
            if (d1 < rT || d2 < rT || Math.Abs(d1 - d2) > 0.35 * Math.Max(d1, d2)) return null;

            State s = new State(); s.Name = "beats";
            s.Y = yc; s.R = rT; s.X = ccx;
            s.Lanes = new int[] { lx, ccx, rxm };
            return s;
        }

        // Notes (pixels satures) dans une colonne : liste de [haut, bas, largeur au milieu].
        public static List<int[]> NoteRuns(Frame f, int x, int yStart, int yEnd)
        {
            List<int[]> runs = new List<int[]>();
            int r, g, b, rs = -1, last = -10;
            for (int y = yStart; y <= yEnd; y++)
            {
                bool sat = false;
                for (int dx = -2; dx <= 2 && !sat; dx += 2)
                {
                    f.Get(x + dx, y, out r, out g, out b);
                    if (IsSat(r, g, b)) sat = true;
                }
                if (sat)
                {
                    if (y - last > 4) { if (rs >= 0) runs.Add(new int[] { rs, last, 0 }); rs = y; }
                    last = y;
                }
            }
            if (rs >= 0) runs.Add(new int[] { rs, last, 0 });
            // largeur saturee contigue au milieu de chaque segment (une note est ronde, une lettre est fine)
            foreach (int[] run in runs)
            {
                int ym = (run[0] + run[1]) / 2, xl = x, xr = x;
                for (int k = 0; k < 200; k++) { f.Get(xl - 1, ym, out r, out g, out b); if (!IsSat(r, g, b)) break; xl--; }
                for (int k = 0; k < 200; k++) { f.Get(xr + 1, ym, out r, out g, out b); if (!IsSat(r, g, b)) break; xr++; }
                run[2] = xr - xl + 1;
            }
            return runs;
        }

        // Ligne surveillee sous le centre de chaque cible (en fraction du rayon) et delai avant d'appuyer.
        public static double BeatOffset = 0.55;
        public static double BeatDelay = 0.0;

        // Approche reactive : on memorise les pixels gris du chiffre (1/2/3) de chaque cible,
        // et on appuie des qu'une note coloree les recouvre.
        public static void PlayBeats(State s)
        {
            int[] lanes = s.Lanes;
            int yc = s.Y, rT = s.R;
            int hw = Math.Max(4, (int)(rT * 0.35));
            int yA = yc + (int)(rT * (BeatOffset - 0.06)), yB = yc + (int)(rT * (BeatOffset + 0.06));
            if (yB <= yA) yB = yA + 1;
            int cols = 2 * hw + 1, rowsN = yB - yA + 1, n = cols * rowsN;
            const int CALIB = 4;

            int[][] nonSat = new int[3][];
            bool[][] digit = new bool[3][];
            int[] digitCount = new int[3];
            bool[] armed = { true, true, true };
            double[] pend = { -1, -1, -1 }, lastPress = { 0, 0, 0 };
            for (int i = 0; i < 3; i++) { nonSat[i] = new int[n]; digit[i] = new bool[n]; }
            int calib = 0, presses = 0;
            double lastSeen = Now(), popT = Now();
            Log("Mini-jeu : rythme (1/2/3)");
            SaveDebug("beats_start");

            int x0 = lanes[0] - rT - 6, x1 = lanes[2] + rT + 6;
            int y0 = yc - rT - 6, y1 = yc + rT + 6;

            while (!CheckStop())
            {
                if (!IsForeground()) { Thread.Sleep(100); continue; }
                if (PopupShown(ref popT)) break;

                double now = Now();
                for (int i = 0; i < 3; i++)
                {
                    if (pend[i] > 0 && now >= pend[i])
                    {
                        Key(0x31 + i);
                        presses++;
                        pend[i] = -1;
                        lastPress[i] = Now();
                    }
                }

                Frame f = Capture(x0, y0, x1 - x0, y1 - y0);
                double t = Now();
                int r, g, b, cyan = 0, red = 0;
                for (int x = lanes[1] - rT; x <= lanes[1] + rT; x += 2) { f.Get(x, yc, out r, out g, out b); if (IsCyan(r, g, b)) cyan++; }
                for (int x = lanes[2] - rT; x <= lanes[2] + rT; x += 2) { f.Get(x, yc, out r, out g, out b); if (IsRed(r, g, b)) red++; }
                if (cyan < rT * 0.15 || red < rT * 0.1)
                {
                    if (t - lastSeen > 1.2) break;
                    Thread.Sleep(5);
                    continue;
                }
                lastSeen = t;

                if (calib < CALIB)
                {
                    for (int i = 0; i < 3; i++)
                        for (int yy = 0; yy < rowsN; yy++)
                            for (int xx = 0; xx < cols; xx++)
                            {
                                f.Get(lanes[i] - hw + xx, yA + yy, out r, out g, out b);
                                if (!IsSat(r, g, b)) nonSat[i][yy * cols + xx]++;
                            }
                    calib++;
                    if (calib == CALIB)
                    {
                        for (int i = 0; i < 3; i++)
                        {
                            for (int k = 0; k < n; k++) { digit[i][k] = nonSat[i][k] >= CALIB - 1; if (digit[i][k]) digitCount[i]++; }
                        }
                        Log("  cibles calibrees (pixels du chiffre : " + digitCount[0] + " / " + digitCount[1] + " / " + digitCount[2] + ")");
                    }
                    continue;
                }

                for (int i = 0; i < 3; i++)
                {
                    if (digitCount[i] < 4) continue;
                    int covered = 0;
                    for (int yy = 0; yy < rowsN; yy++)
                        for (int xx = 0; xx < cols; xx++)
                        {
                            int k = yy * cols + xx;
                            if (!digit[i][k]) continue;
                            f.Get(lanes[i] - hw + xx, yA + yy, out r, out g, out b);
                            if (IsSat(r, g, b)) covered++;
                        }
                    double frac = (double)covered / digitCount[i];
                    if (armed[i] && frac >= 0.6 && pend[i] < 0 && t - lastPress[i] > 0.08)
                    {
                        armed[i] = false;
                        if (BeatDelay <= 0)
                        {
                            Key(0x31 + i);
                            presses++;
                            lastPress[i] = Now();
                        }
                        else pend[i] = t + BeatDelay;
                        if (Debug && presses <= 4) SaveDebug("beats_press" + (i + 1));
                    }
                    else if (!armed[i] && frac <= 0.3) armed[i] = true;
                }
            }
            Log("  rythme termine (" + presses + " notes jouees)");
        }

        // ---- Quick Letter Type (disque jaune avec une lettre bleu clair a taper)
        public const int GLYPH = 28;
        public static string LettersFile = "";
        static List<KeyValuePair<char, bool[]>> templates = new List<KeyValuePair<char, bool[]>>();

        // Lettre bleu clair (170,246,255). Les reflets blanc-vert du disque vert sont exclus (b < g).
        public static bool IsLetterFill(int r, int g, int b) { return b > 200 && g > 200 && r > 100 && r < 215 && b >= g - 8 && b - r > 40; }
        // Disque vert pastel (110,223,116) : la lettre vient d'apparaitre, c'est le meilleur moment pour la taper.
        public static bool IsDiskGreen(int r, int g, int b) { return g > 150 && r > 40 && g - r > 70 && g - b > 60; }

        // Le disque est vert au debut (meilleur score), puis jaune ("alright").
        public static State LocateLetter(Frame f)
        {
            State s = LocateDisk(f, IsDiskGreen, false);
            if (s == null) s = LocateDisk(f, IsDiskYellow, true);
            return s;
        }

        // Jaune du disque, reflets clairs compris (255,254,134)
        public static bool IsDiskYellow(int r, int g, int b) { return r > 170 && g > 170 && b < 175 && Math.Abs(r - g) < 60 && r - b > 80; }

        public static string LastDiskFail = "";
        static State LocateDisk(Frame f, Func<int, int, int, bool> disk, bool yellow)
        {
            int r, g, b;
            // 1) zone la plus dense en couleur du disque (grille grossiere) : evite d'etre attire
            //    par des pixels isoles ailleurs (feuillage, HUD...)
            int cell = Math.Max(8, f.H / 24);
            int gw = f.W / cell + 1, gh = f.H / cell + 1;
            int[] cnt = new int[gw * gh];
            for (int y = f.OY + f.H / 12; y < f.OY + f.H * 95 / 100; y += 3)
                for (int x = f.OX; x < f.OX + f.W; x += 3)
                {
                    f.Get(x, y, out r, out g, out b);
                    if (disk(r, g, b)) cnt[((y - f.OY) / cell) * gw + (x - f.OX) / cell]++;
                }
            int best = 0, bx = 0, by = 0;
            for (int j = 1; j < gh - 1; j++)
                for (int i = 1; i < gw - 1; i++)
                {
                    int sum = 0;
                    for (int dj = -1; dj <= 1; dj++) for (int di = -1; di <= 1; di++) sum += cnt[(j + dj) * gw + i + di];
                    if (sum > best) { best = sum; bx = i; by = j; }
                }
            if (best * 9 < f.W * f.H * 0.0015) { LastDiskFail = "1"; return null; }

            // 2) centre = mediane des pixels du disque autour de cette zone, puis bords exterieurs
            int pcx = f.OX + bx * cell + cell / 2, pcy = f.OY + by * cell + cell / 2, reach0 = cell * 4;
            List<int> xs = new List<int>(), ys = new List<int>();
            for (int y = pcy - reach0; y <= pcy + reach0; y += 2)
                for (int x = pcx - reach0; x <= pcx + reach0; x += 2)
                {
                    f.Get(x, y, out r, out g, out b);
                    if (disk(r, g, b)) { xs.Add(x); ys.Add(y); }
                }
            if (xs.Count < 20) { LastDiskFail = "2"; return null; }
            List<int> sxs = new List<int>(xs), sys = new List<int>(ys);
            sxs.Sort(); sys.Sort();
            int cx = sxs[sxs.Count / 2], cy = sys[sys.Count / 2];
            List<double> dist = new List<double>();
            for (int i = 0; i < xs.Count; i++) dist.Add(Math.Sqrt((xs[i] - cx) * (xs[i] - cx) + (ys[i] - cy) * (ys[i] - cy)));
            dist.Sort();
            int rad = Math.Max((int)Math.Sqrt(xs.Count * 4 / Math.PI), (int)dist[(int)(dist.Count * 0.9)]) + 6;
            for (int it = 0; it < 3; it++)
            {
                int lo, hi;
                if (!DiskExtent(f, cx, cy, 1, 0, (int)(rad * 1.5), disk, out lo, out hi)) { LastDiskFail = "3"; return null; }
                cx = (lo + hi) / 2; int rx = (hi - lo) / 2;
                if (!DiskExtent(f, cx, cy, 0, 1, (int)(rad * 1.5), disk, out lo, out hi)) { LastDiskFail = "4"; return null; }
                cy = (lo + hi) / 2;
                rad = Math.Max(rx, (hi - lo) / 2);
            }
            if (rad < 15) { LastDiskFail = "5"; return null; }

            // 3) c'est bien un disque plein : couleur du disque sur le bord, pas au-dela
            int inside = 0, outside = 0;
            for (int k = 0; k < 16; k++)
            {
                double a = k * Math.PI / 8, ca = Math.Cos(a), sa = Math.Sin(a);
                bool hit = false;
                foreach (double fr in new double[] { 0.8, 0.88, 0.95 })
                {
                    f.Get(cx + (int)(ca * rad * fr), cy + (int)(sa * rad * fr), out r, out g, out b);
                    if (disk(r, g, b)) hit = true;
                }
                if (hit) inside++;
                f.Get(cx + (int)(ca * rad * 1.3), cy + (int)(sa * rad * 1.3), out r, out g, out b);
                if (disk(r, g, b)) outside++;
            }
            if (inside < 9 || outside > 5) { LastDiskFail = "6"; return null; }

            // 4) une lettre bleu clair au centre
            int fill = 0, tot = 0;
            for (int y = cy - rad * 6 / 10; y <= cy + rad * 6 / 10; y += 2)
                for (int x = cx - rad * 6 / 10; x <= cx + rad * 6 / 10; x += 2)
                {
                    f.Get(x, y, out r, out g, out b); tot++;
                    if (IsLetterFill(r, g, b)) fill++;
                }
            if (fill < tot * 0.03) { LastDiskFail = "7"; return null; }

            // 5) disque jaune entoure d'un anneau vert = mini-jeu du cercle, pas des lettres
            if (yellow)
            {
                int greenDirs = 0;
                for (int k = 0; k < 16; k++)
                {
                    double a = k * Math.PI / 8;
                    for (double rr = rad * 1.0; rr < rad * 1.5; rr += 2)
                    {
                        f.Get(cx + (int)(Math.Cos(a) * rr), cy + (int)(Math.Sin(a) * rr), out r, out g, out b);
                        if (IsGreen(r, g, b)) { greenDirs++; break; }
                    }
                }
                if (greenDirs >= 4) { LastDiskFail = "8"; return null; }
            }
            State s = new State(); s.Name = "letter"; s.X = cx; s.Y = cy; s.R = rad;
            return s;
        }

        static bool DiskExtent(Frame f, int cx, int cy, int dx, int dy, int reach, Func<int, int, int, bool> disk, out int lo, out int hi)
        {
            lo = int.MaxValue; hi = int.MinValue;
            int r, g, b;
            for (int k = -reach; k <= reach; k++)
            {
                f.Get(cx + dx * k, cy + dy * k, out r, out g, out b);
                if (disk(r, g, b))
                {
                    int p = dx != 0 ? cx + k : cy + k;
                    if (p < lo) lo = p;
                    if (p > hi) hi = p;
                }
            }
            return hi - lo > 20;
        }

        // Forme de la lettre (pixels bleu clair), recadree et mise a l'echelle dans une grille 28x28
        // en gardant les proportions (un I reste fin).
        public static bool[] ExtractGlyph(Frame f, State s)
        {
            int r, g, b, lim = (int)(s.R * 0.78);
            int minX = int.MaxValue, maxX = int.MinValue, minY = int.MaxValue, maxY = int.MinValue, count = 0;
            for (int y = s.Y - lim; y <= s.Y + lim; y++)
                for (int x = s.X - lim; x <= s.X + lim; x++)
                {
                    if ((x - s.X) * (x - s.X) + (y - s.Y) * (y - s.Y) > lim * lim) continue;
                    f.Get(x, y, out r, out g, out b);
                    if (!IsLetterFill(r, g, b)) continue;
                    count++;
                    if (x < minX) minX = x;
                    if (x > maxX) maxX = x;
                    if (y < minY) minY = y;
                    if (y > maxY) maxY = y;
                }
            if (count < 20) return null;
            int bw = maxX - minX + 1, bh = maxY - minY + 1;
            double scale = (GLYPH - 1) / (double)Math.Max(bw, bh);
            int gw = Math.Max(1, (int)Math.Round(bw * scale)), gh = Math.Max(1, (int)Math.Round(bh * scale));
            int ox = (GLYPH - gw) / 2, oy = (GLYPH - gh) / 2;
            bool[] grid = new bool[GLYPH * GLYPH];
            for (int gy = 0; gy < gh; gy++)
                for (int gx = 0; gx < gw; gx++)
                {
                    int px = minX + (int)((gx + 0.5) / scale), py = minY + (int)((gy + 0.5) / scale);
                    f.Get(px, py, out r, out g, out b);
                    grid[(oy + gy) * GLYPH + ox + gx] = IsLetterFill(r, g, b);
                }
            return grid;
        }

        public static double GlyphSimilarity(bool[] a, bool[] b)
        {
            int inter = 0, uni = 0;
            for (int i = 0; i < a.Length; i++) { if (a[i] && b[i]) inter++; if (a[i] || b[i]) uni++; }
            return uni == 0 ? 0 : (double)inter / uni;
        }

        public static string GlyphToHex(bool[] g)
        {
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            for (int i = 0; i < g.Length; i += 4)
            {
                int v = 0;
                for (int k = 0; k < 4; k++) if (i + k < g.Length && g[i + k]) v |= 8 >> k;
                sb.Append(v.ToString("x"));
            }
            return sb.ToString();
        }

        static bool[] HexToGlyph(string hex)
        {
            bool[] g = new bool[GLYPH * GLYPH];
            for (int i = 0; i < hex.Length && i * 4 < g.Length; i++)
            {
                int v = Convert.ToInt32(hex[i].ToString(), 16);
                for (int k = 0; k < 4; k++) if (i * 4 + k < g.Length) g[i * 4 + k] = (v & (8 >> k)) != 0;
            }
            return g;
        }

        // Fichier texte : une ligne "A 28 <hex>" par modele (plusieurs modeles par lettre possibles).
        public static int LoadLetters()
        {
            templates.Clear();
            if (LettersFile == "" || !File.Exists(LettersFile)) return 0;
            foreach (string line in File.ReadAllLines(LettersFile))
            {
                string[] p = line.Trim().Split(' ');
                if (p.Length != 3 || p[0].Length != 1 || p[1] != GLYPH.ToString()) continue;
                templates.Add(new KeyValuePair<char, bool[]>(char.ToUpper(p[0][0]), HexToGlyph(p[2])));
            }
            return templates.Count;
        }

        public static void LearnLetter(char c, bool[] glyph)
        {
            templates.Add(new KeyValuePair<char, bool[]>(c, glyph));
            if (LettersFile != "")
                File.AppendAllText(LettersFile, c + " " + GLYPH + " " + GlyphToHex(glyph) + Environment.NewLine);
        }

        public static char MatchLetter(bool[] glyph, out double score)
        {
            score = 0;
            char best = '\0';
            foreach (KeyValuePair<char, bool[]> t in templates)
            {
                double sc = GlyphSimilarity(glyph, t.Value);
                if (sc > score) { score = sc; best = t.Key; }
            }
            return score >= 0.72 ? best : '\0';
        }

        public static int KnownLetters()
        {
            HashSet<char> set = new HashSet<char>();
            foreach (KeyValuePair<char, bool[]> t in templates) set.Add(t.Key);
            return set.Count;
        }

        // Attend que l'utilisateur tape une lettre (A-Z). Renvoie '\0' si rien avant la fin du delai.
        static char WaitUserLetter(double timeout)
        {
            for (int vk = 0x41; vk <= 0x5A; vk++) Win.KeyHit(vk);
            double end = Now() + timeout;
            while (Now() < end && !CheckStop())
            {
                for (int vk = 0x41; vk <= 0x5A; vk++)
                    if (Win.KeyHit(vk) || Win.KeyDown(vk)) return (char)vk;
                Thread.Sleep(5);
            }
            return '\0';
        }

        public static void PlayLetters()
        {
            double lastSeen = Now(), popT = Now(), lastPressT = -10;
            bool[] lastGlyph = null;
            int lastX = 0, lastY = 0, typed = 0;
            bool goneSincePress = true;
            Log("Mini-jeu : lettres (" + KnownLetters() + "/26 lettres connues)");
            SaveDebug("letter_start");
            while (!CheckStop())
            {
                if (!IsForeground()) { Thread.Sleep(100); continue; }
                if (PopupShown(ref popT)) break;
                Frame f = CaptureClient();
                State s = LocateLetter(f);
                double t = Now();
                if (s == null)
                {
                    goneSincePress = true;
                    if (t - lastSeen > 1.5) break;
                    Thread.Sleep(15);
                    continue;
                }
                lastSeen = t;
                bool[] glyph = ExtractGlyph(f, s);
                if (glyph == null) { Thread.Sleep(10); continue; }

                // meme lettre au meme endroit que celle qu'on vient de taper : on attend la suivante
                bool moved = Math.Abs(s.X - lastX) > s.R / 2 || Math.Abs(s.Y - lastY) > s.R / 2;
                if (lastGlyph != null && !goneSincePress && !moved && GlyphSimilarity(glyph, lastGlyph) > 0.8 && t - lastPressT < 3.5)
                {
                    Thread.Sleep(15);
                    continue;
                }

                double score;
                char c = MatchLetter(glyph, out score);
                if (c != '\0')
                {
                    Key(c);
                    typed++;
                    Log("  lettre " + c + " (ressemblance " + (int)(score * 100) + " %)");
                }
                else
                {
                    Log("  Lettre inconnue : tape-la au clavier, je l'apprends !");
                    SaveDebug("letter_unknown");
                    try { Console.Beep(1000, 150); } catch { }
                    c = WaitUserLetter(3.5);
                    if (c == '\0') { Log("  pas de touche tapee, lettre non apprise"); lastGlyph = glyph; lastPressT = Now(); lastX = s.X; lastY = s.Y; goneSincePress = false; continue; }
                    LearnLetter(c, glyph);
                    Log("  lettre " + c + " apprise (" + KnownLetters() + "/26 connues)");
                }
                lastGlyph = glyph; lastPressT = Now(); lastX = s.X; lastY = s.Y; goneSincePress = false;
            }
            Log("  lettres terminees (" + typed + " tapees automatiquement)");
        }

        // ---- boutons Cast! / Catch!
        public static State LocateButton(Frame f)
        {
            int r, g, b;
            List<int> xs = new List<int>(), ys = new List<int>();
            for (int y = f.OY + f.H * 45 / 100; y < f.OY + f.H * 95 / 100; y += 4)
                for (int x = f.OX + f.W * 15 / 100; x < f.OX + f.W * 85 / 100; x += 4)
                {
                    f.Get(x, y, out r, out g, out b);
                    if (IsButton(r, g, b)) { xs.Add(x); ys.Add(y); }
                }
            if (xs.Count * 16 < f.W * f.H * 0.002) return null;
            xs.Sort(); ys.Sort();
            State s = new State(); s.Name = "button";
            s.X = xs[xs.Count / 2]; s.Y = ys[ys.Count / 2];
            return s;
        }
    }
}
