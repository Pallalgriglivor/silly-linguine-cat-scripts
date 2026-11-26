// Detection des ecrans du mode Ranked : bouton FIND MATCH et bouton Continue de fin de match.
// Compile avec FishBot.cs (reutilise la capture et les clics).
using System;
using System.Collections.Generic;

namespace FishBot
{
    public static class Ranked
    {
        // FIND MATCH : orange/marron (158,108,25)
        public static bool IsFindMatch(int r, int g, int b) { return r > 135 && r < 190 && g > 85 && g < 135 && b < 55 && r - g > 35; }
        // Continue : bleu ardoise (66,81,122)
        public static bool IsContinue(int r, int g, int b) { return r > 48 && r < 92 && g > 62 && g < 102 && b > 102 && b < 148 && b - r > 38; }

        public static State Detect(Frame f)
        {
            int r, g, b;
            List<int> cx = new List<int>(), cy = new List<int>(), fx = new List<int>(), fy = new List<int>();
            for (int y = f.OY; y < f.OY + f.H; y += 3)
                for (int x = f.OX; x < f.OX + f.W; x += 3)
                {
                    f.Get(x, y, out r, out g, out b);
                    if (IsContinue(r, g, b)) { cx.Add(x); cy.Add(y); }
                    else if (IsFindMatch(r, g, b)) { fx.Add(x); fy.Add(y); }
                }
            double area = (double)f.W * f.H / 9.0;

            if (cx.Count >= area * 0.002)
            {
                cx.Sort(); cy.Sort();
                int mx = cx[cx.Count / 2], my = cy[cy.Count / 2];
                // le bouton Continue est dans une fenetre bleu nuit : on verifie au-dessus
                int navy = 0, tot = 0;
                for (int dy = f.H / 14; dy <= f.H / 8; dy += 4)
                    for (int dx = -f.W / 20; dx <= f.W / 20; dx += 6)
                    {
                        f.Get(mx + dx, my - dy, out r, out g, out b); tot++;
                        if (Bot.IsNavy(r, g, b)) navy++;
                    }
                if (tot > 0 && navy >= tot * 0.4)
                {
                    State s = new State(); s.Name = "continue"; s.X = mx; s.Y = my;
                    return s;
                }
            }
            if (fx.Count >= area * 0.01)
            {
                fx.Sort(); fy.Sort();
                State s = new State(); s.Name = "findmatch"; s.X = fx[fx.Count / 2]; s.Y = fy[fy.Count / 2];
                return s;
            }
            return new State();
        }
    }
}
