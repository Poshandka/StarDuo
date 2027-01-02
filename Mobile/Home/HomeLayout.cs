// Geometry is in safe-area points. Keep it independent of UIKit so every
// home state can be exercised in the ordinary checkpoint regression tests.
internal readonly record struct HomeBox(double X, double Y, double Width, double Height)
{
    internal double Right => X + Width;
    internal double Bottom => Y + Height;
}

internal readonly struct HomeLayout
{
    internal readonly HomeBox Logo, Sign, Card, Title, Dock, Receipt, Help;
    internal readonly HomeBox Credit, Github, RedBook, Setup, Network;
    internal readonly bool Pendants, Stacked, VerticalDock;
    internal HomeLayout(double width, double height, bool checkpoint, bool prepare = false)
    {
        bool shortView = height < 480;
        bool broad = width >= 520 && width > height * 1.04;
        bool tablet = width >= 650 && !shortView;
        bool portrait = height >= width;
        Pendants = !broad;
        Stacked = portrait && !tablet && height >= 510;
        bool tight = Pendants && shortView;
        VerticalDock = !shortView && (!broad || width < 760);
        HomeBox Mid(double y, double w, double h) => new((width - w) / 2, y, w, h);

        double inset = Math.Clamp(width * .035, 10, 38);
        double utility = Math.Clamp(height * .067, 44, 58);
        double dockH = VerticalDock ? Math.Clamp(height * .092, 59, 82) : utility;
        double bottom = height - (shortView ? 4 : tablet ? 15 : 8);
        double dockW = Math.Min(width - 2 * inset, broad
            ? Math.Min(width - 2 * (inset + utility + 8), Math.Clamp(width * .48, 368, 635))
            : 570);
        Dock = Mid(bottom - dockH, dockW, dockH);
        double sideY = prepare ? bottom - utility : broad ? bottom - utility : Dock.Y - utility - 9;
        Help = new(width - inset - utility, sideY, utility, utility);
        double receiptW = broad && Dock.X - inset >= utility * 2.7 + 8 ? utility * 2.7 : utility;
        Receipt = new(inset, sideY, receiptW, utility);
        double ceiling = 0;
        if (Pendants)
        {
            double size = Math.Clamp(height * .057, 44, 62);
            double x = width - inset - size * 2 - 8;
            Github = new(x, 4, size, size);
            RedBook = new(x + size + 8, 4, size, size);
            Credit = new(x - 7, Github.Bottom + 1, 2 * size + 22, 21);
            ceiling = Credit.Bottom + 6;
        }

        // Reserve a separate patch of grass left of the path for the post.
        // In short landscape views, the post and card sit side by side.
        double plank = Math.Clamp(width * .146, 110, 190);
        double plankH = Math.Clamp(plank * .235, 44, 52);
        double room = width - 2 * (plank + inset + 10);
        double cardW = broad ? Math.Min(Math.Clamp(width * .468, 370, 620), room)
                             : Math.Min(width - 2 * inset, tablet ? 526 : 376);
        double menuH = Math.Clamp(height * .093, 44, tablet ? 86 : 64);
        double menuW = Math.Min(cardW, Math.Clamp(width * (broad ? .28 : .62), 220, 360));
        double gap = Math.Clamp(height * .027, 7, 26);
        double lower = (broad ? Dock.Y : sideY) - (shortView ? 6 : 12);
        double blockStart;
        if (prepare)
        {
            double maxBoard = Math.Min(broad ? room : width - 2 * inset, tablet ? 520 : 392);
            double boardH = Math.Clamp(height * (shortView ? .58 : .41), 182, 363);
            double networkH = Math.Clamp(height * .055, 44, 55);
            double limit = (broad || tight ? bottom : sideY) - gap - networkH;
            blockStart = Math.Min(limit - boardH, height * (broad ? .325 : .431));
            Setup = Mid(blockStart, maxBoard, boardH);
            Network = Mid(Setup.Bottom + gap, Math.Min(200, Math.Max(148, maxBoard * .36)), networkH);
        }
        else
        {
            double cardH = Stacked ? Math.Clamp(height * .246, 148, 206)
                                   : Math.Clamp(height * .205, 78, 166);
            double group = menuH + (checkpoint ? cardH + gap : 0);
            blockStart = Math.Min(lower - group, height * (broad ? (shortView ? .55 : .578) : .533) - group / 2);
            if (checkpoint) Card = Mid(blockStart, cardW, cardH);
            Title = Mid(blockStart + (checkpoint ? cardH + gap : 0), menuW, menuH);
        }
        if (!Pendants)
        {
            double postBottom = Math.Min((prepare ? bottom : Dock.Y) - (shortView ? 8 : 40), height * .84);
            double x = prepare || shortView ? inset : Math.Min(width * .167, (width - menuW) / 2 - plank - 18);
            if (!prepare && checkpoint && postBottom - 2 * plankH - 34 < Card.Bottom + 4)
                x = Math.Min(x, Card.X - plank - 8);
            Credit = new(x, postBottom - 2 * plankH - 34, plank, 34);
            Github = new(x, Credit.Bottom, plank, plankH);
            RedBook = new(x, Github.Bottom, plank, plankH);
        }

        // A very short split window needs the logo beside the hanging
        // badges, with Help alongside the network control on first run.
        double start = tight ? 4 : Math.Max(ceiling, height * (shortView ? .015 : broad ? .05 : .116));
        double anchor = tight ? Credit.X / 2 : width / 2;
        double span = Math.Max(0, blockStart - start - (shortView ? 4 : 13));
        double logo = Math.Min(Math.Min(width * (broad ? .37 : .84), 500), span / .44);
        if (tight) logo = Math.Min(logo, Credit.X - 24);
        double sign = logo * .153;
        double logoY = start + Math.Max(0, span - logo * .44) * (broad ? .15 : .36);
        Logo = new(anchor - logo / 2, logoY, logo, logo / 3);
        Sign = new(anchor - sign * 1.85, logoY + .287 * logo, sign * 3.7, sign);
    }

    internal HomeBox Tool(int index, int count)
    {
        double w = Dock.Width / count;
        return new(Dock.X + w * index, Dock.Y, w, Dock.Height);
    }
}
